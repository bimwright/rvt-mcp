using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Newtonsoft.Json;
using RvtMcp.Plugin.Reports.Model;

namespace RvtMcp.Plugin.Reports.Storage
{
    public enum AttachmentFileState
    {
        Available,
        Pruned,
        Expired,
        Missing
    }

    public sealed class ResolvedAttachmentFile
    {
        public ResolvedAttachmentFile(string path, AttachmentFileState state)
        {
            Path = path;
            State = state;
        }

        public string Path { get; }
        public AttachmentFileState State { get; }

        public void Deconstruct(out string path, out AttachmentFileState state)
        {
            path = Path;
            state = State;
        }
    }

    public sealed class StagedAttachment
    {
        public ReportAttachment Metadata { get; set; }
        public string StagedFilePath { get; set; }
        public string StagedThumbPath { get; set; }
    }

    public sealed class RejectedAttachment
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("source_path", NullValueHandling = NullValueHandling.Ignore)]
        public string SourcePath { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; }

        [JsonProperty("detail", NullValueHandling = NullValueHandling.Ignore)]
        public string Detail { get; set; }
    }

    public enum ReportAttachmentUpdateMode
    {
        Preserve,
        Clear,
        Replace
    }

    public sealed class StagedMediaBatch
    {
        public string OperationId { get; set; }
        public string StagingDirectory { get; set; }
        public ReportAttachmentUpdateMode UpdateMode { get; set; } = ReportAttachmentUpdateMode.Replace;
        public List<StagedAttachment> Staged { get; } = new List<StagedAttachment>();
        public List<RejectedAttachment> Rejected { get; } = new List<RejectedAttachment>();
    }

    public sealed class CommitMediaResult
    {
        public List<ReportAttachment> Attachments { get; } = new List<ReportAttachment>();
        public List<string> OldFilesToDelete { get; } = new List<string>();
        public List<string> NewlyMovedFiles { get; } = new List<string>();
    }

    /// <summary>
    /// Host-free sidecar media storage for Agent Reports (BW-REPORT-002 RV-STO-01, RV-SEC-02, RV-PRF-03).
    /// Layout under &lt;dataRoot&gt;:
    ///   report-media\&lt;report_id&gt;\           active content-addressed full images + mandatory thumbnails
    ///   report-media\temp\&lt;report_id&gt;\      temporary thumbnails (7-day TTL / 50 MiB FIFO)
    ///   report-media\staging\&lt;op_id&gt;\       worker-thread staging before ExternalEvent commit
    ///   report-plans\&lt;report_id&gt;.json       sidecar plan file (cleaned on report delete/retention)
    /// </summary>
    public sealed class ReportMediaStore
    {
        public string DataRoot { get; }
        public string MediaRoot => Path.Combine(DataRoot, "report-media");
        public string TempMediaRoot => Path.Combine(MediaRoot, "temp");
        public string StagingRoot => Path.Combine(MediaRoot, "staging");
        public string PlansRoot => Path.Combine(DataRoot, "report-plans");

        public static string DefaultDataRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bimwright", "rvt-mcp");

        public ReportMediaStore(string dataRoot = null)
        {
            DataRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(dataRoot) ? DefaultDataRoot : dataRoot);
        }

        public static string DataRootFromReportsDirectory(string reportsDirectory)
        {
            if (string.IsNullOrWhiteSpace(reportsDirectory))
                return DefaultDataRoot;

            var full = Path.GetFullPath(reportsDirectory).TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(full);
            return string.IsNullOrEmpty(parent) ? DefaultDataRoot : parent;
        }

        public string ReportMediaDirectory(string reportId)
        {
            return Path.Combine(MediaRoot, RequireReportId(reportId));
        }

        public string ReportTempMediaDirectory(string reportId)
        {
            return Path.Combine(TempMediaRoot, RequireReportId(reportId));
        }

        public string StagingDirectory(string operationId)
        {
            return Path.Combine(StagingRoot, RequireOperationId(operationId));
        }

        public string PlanFilePath(string reportId)
        {
            return Path.Combine(PlansRoot, RequireReportId(reportId) + ".json");
        }

        /// <summary>
        /// Validates, TOCTOU-checks, hashes, generates mandatory JPEG thumbnails, and stages
        /// attachments from <paramref name="capturesDir"/> into <c>report-media\staging\&lt;operationId&gt;\</c>.
        /// Runs off the Revit UI thread; individual invalid items are recorded in <see cref="StagedMediaBatch.Rejected"/>.
        /// </summary>
        public StagedMediaBatch StageFromCaptures(
            string operationId,
            IReadOnlyList<ReportAttachmentInput> inputs,
            string capturesDir,
            Func<byte[], ThumbnailEncoded> encodeThumbnail)
        {
            var opId = NormalizeOrGenerateOperationId(operationId);
            var stagingDir = StagingDirectory(opId);
            var batch = new StagedMediaBatch
            {
                OperationId = opId,
                StagingDirectory = stagingDir,
                UpdateMode = inputs == null
                    ? ReportAttachmentUpdateMode.Preserve
                    : inputs.Count == 0
                        ? ReportAttachmentUpdateMode.Clear
                        : ReportAttachmentUpdateMode.Replace
            };

            if (inputs == null || inputs.Count == 0)
                return batch;

            if (string.IsNullOrWhiteSpace(capturesDir))
                throw new ArgumentException("Captures directory is required.", nameof(capturesDir));

            var canonicalCaptures = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(capturesDir));
            long totalBytes = 0;
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var createdStagingDir = false;

            try
            {
                for (var i = 0; i < inputs.Count; i++)
                {
                    var input = inputs[i];
                    if (input == null)
                        continue;

                    if (batch.Staged.Count >= ReportAttachmentLimits.MaxAttachments)
                    {
                        batch.Rejected.Add(Reject(input, "too_large", $"Maximum {ReportAttachmentLimits.MaxAttachments} attachments per report."));
                        continue;
                    }

                    if (!ReportAttachmentLimits.IsValidAttachmentId(input.Id))
                    {
                        batch.Rejected.Add(Reject(input, "invalid_format", "Invalid attachment id."));
                        continue;
                    }

                    if (!seenIds.Add(input.Id))
                    {
                        batch.Rejected.Add(Reject(input, "invalid_format", "Duplicate attachment id."));
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(input.SourcePath))
                    {
                        batch.Rejected.Add(Reject(input, "outside_captures", "source_path is required."));
                        continue;
                    }

                    if (input.SourcePath.StartsWith(@"\\", StringComparison.Ordinal)
                        || input.SourcePath.StartsWith("//", StringComparison.Ordinal)
                        || !Path.IsPathRooted(input.SourcePath))
                    {
                        batch.Rejected.Add(Reject(input, "outside_captures", "source_path must be a local path under captures."));
                        continue;
                    }

                    var adsOrReparseError = ExportPathPolicy.ValidateNoAdsOrReparsePoint(input.SourcePath, "source_path");
                    if (adsOrReparseError != null)
                    {
                        var isReparse = adsOrReparseError.IndexOf("reparse", StringComparison.OrdinalIgnoreCase) >= 0
                            || adsOrReparseError.IndexOf("symbolic link", StringComparison.OrdinalIgnoreCase) >= 0
                            || adsOrReparseError.IndexOf("junction", StringComparison.OrdinalIgnoreCase) >= 0;
                        batch.Rejected.Add(Reject(input, isReparse ? "reparse_point" : "outside_captures", adsOrReparseError));
                        continue;
                    }

                    string canonicalSource;
                    try
                    {
                        canonicalSource = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(input.SourcePath));
                    }
                    catch (Exception ex)
                    {
                        batch.Rejected.Add(Reject(input, "outside_captures", ex.Message));
                        continue;
                    }

                    if (!PathAllowlist.IsUnderRoot(canonicalSource, canonicalCaptures))
                    {
                        batch.Rejected.Add(Reject(input, "outside_captures", "source_path is outside the captures directory."));
                        continue;
                    }

                    byte[] bytes;
                    var readRejection = TryReadCaptureBounded(canonicalSource, canonicalCaptures, out bytes, out var readDetail);
                    if (readRejection != null)
                    {
                        batch.Rejected.Add(Reject(input, readRejection, readDetail));
                        continue;
                    }

                    if (bytes == null || bytes.Length == 0)
                    {
                        batch.Rejected.Add(Reject(input, "invalid_format", "Image file is empty."));
                        continue;
                    }

                    if (totalBytes + bytes.Length > ReportAttachmentLimits.MaxTotalBytes)
                    {
                        batch.Rejected.Add(Reject(input, "too_large", $"Total attachment bytes would exceed {ReportAttachmentLimits.MaxTotalBytes} bytes."));
                        continue;
                    }

                    if (!ReportAttachmentLimits.TryInspectImageHeader(bytes, out var ext, out var mimeType, out var width, out var height, out var headerError))
                    {
                        batch.Rejected.Add(Reject(input, headerError ?? "invalid_format",
                            headerError == "dimensions_exceeded"
                                ? $"Image exceeds {ReportAttachmentLimits.MaxEdgePixels}px edge or {ReportAttachmentLimits.MaxTotalPixels} total pixels."
                                : "Only valid PNG and JPEG images are supported."));
                        continue;
                    }

                    var actualSha = ComputeSha256Hex(bytes);
                    if (!string.IsNullOrWhiteSpace(input.ExpectedSha256)
                        && !string.Equals(actualSha, input.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        batch.Rejected.Add(Reject(input, "sha256_mismatch", "File SHA-256 did not match expected_sha256."));
                        continue;
                    }

                    ThumbnailEncoded thumb;
                    try
                    {
                        thumb = encodeThumbnail?.Invoke(bytes);
                    }
                    catch (Exception ex)
                    {
                        batch.Rejected.Add(Reject(input, "thumbnail_failed", ex.Message));
                        continue;
                    }

                    if (thumb == null || thumb.Bytes == null || thumb.Bytes.Length == 0
                        || thumb.Bytes.Length > ReportAttachmentLimits.MaxThumbBytes
                        || thumb.Width <= 0 || thumb.Height <= 0
                        || Math.Max(thumb.Width, thumb.Height) > ReportAttachmentLimits.MaxThumbEdgePixels
                        || thumb.Bytes.Length < 3 || thumb.Bytes[0] != 0xFF || thumb.Bytes[1] != 0xD8 || thumb.Bytes[2] != 0xFF)
                    {
                        batch.Rejected.Add(Reject(input, "thumbnail_failed", "Thumbnail encoder did not produce a valid <= 320px / <= 32 KiB JPEG."));
                        continue;
                    }

                    var thumbSha = !string.IsNullOrWhiteSpace(thumb.Sha256)
                        && ReportAttachmentLimits.IsValidSha256(thumb.Sha256.Trim())
                        ? thumb.Sha256.Trim().ToLowerInvariant()
                        : ComputeSha256Hex(thumb.Bytes);

                    if (!createdStagingDir)
                    {
                        EnsureSafeDirectoryHierarchy(stagingDir);
                        createdStagingDir = true;
                    }

                    var sha8 = actualSha.Substring(0, 8);
                    var thumbSha8 = thumbSha.Substring(0, 8);
                    var fileName = input.Id + "-" + sha8 + "." + ext;
                    var thumbFileName = input.Id + "-" + thumbSha8 + ".thumb.jpg";
                    var stagedFilePath = Path.Combine(stagingDir, fileName);
                    var stagedThumbPath = Path.Combine(stagingDir, thumbFileName);

                    if (!IsSafeDirectoryChain(stagingDir, DataRoot))
                        throw new IOException("Refusing to write staged attachment through an unsafe directory chain: " + stagingDir);
                    WriteNewFileFlushed(stagedFilePath, bytes);
                    WriteNewFileFlushed(stagedThumbPath, thumb.Bytes);

                    totalBytes += bytes.Length;

                    var kind = ReportAttachmentLimits.IsValidKind(input.Kind) ? input.Kind : "other";
                    var metadata = new ReportAttachment
                    {
                        Id = input.Id,
                        File = fileName,
                        ThumbFile = thumbFileName,
                        ThumbSha256 = thumbSha,
                        ThumbByteSize = thumb.Bytes.Length,
                        ThumbWidth = thumb.Width,
                        ThumbHeight = thumb.Height,
                        Storage = ReportAttachmentStorage.Active,
                        Kind = kind,
                        Caption = input.Caption == null ? null : SecretMasker.Mask(input.Caption),
                        MimeType = mimeType,
                        Sha256 = actualSha,
                        ByteSize = bytes.Length,
                        Width = width,
                        Height = height,
                        ViewName = input.ViewName == null ? null : SecretMasker.Mask(input.ViewName),
                        OptionId = input.OptionId,
                        ExpiresUtc = null
                    };

                    batch.Staged.Add(new StagedAttachment
                    {
                        Metadata = metadata,
                        StagedFilePath = stagedFilePath,
                        StagedThumbPath = stagedThumbPath
                    });
                }

                return batch;
            }
            catch
            {
                CleanupStaged(opId);
                throw;
            }
        }

        /// <summary>
        /// Moves staged files into <c>report-media\&lt;reportId&gt;\</c> without ever overwriting an
        /// existing file in place and without hashing files on Revit's UI thread. Returns old
        /// unreferenced filenames to delete ONLY AFTER <see cref="ReportStore.Save"/> completes atomically.
        /// </summary>
        public CommitMediaResult CommitStaged(
            string operationId,
            string reportId,
            StagedMediaBatch staged,
            IReadOnlyList<ReportAttachment> existingAttachments,
            IReadOnlyList<ReportAttachment> preservedAttachments = null)
        {
            var normalizedReportId = RequireReportId(reportId);
            var result = new CommitMediaResult();
            var keptFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var attestedPrior = BuildAttestedPriorFileMap(existingAttachments);

            if (preservedAttachments != null)
            {
                for (var i = 0; i < preservedAttachments.Count; i++)
                {
                    var preserved = preservedAttachments[i];
                    if (preserved == null)
                        continue;
                    if (!string.Equals(preserved.Storage ?? ReportAttachmentStorage.Active, ReportAttachmentStorage.Active, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (IsSafeMediaFileName(preserved.File))
                        keptFiles.Add(preserved.File);
                    if (IsSafeMediaFileName(preserved.ThumbFile))
                        keptFiles.Add(preserved.ThumbFile);
                }
            }

            try
            {
                if (staged != null && staged.Staged.Count > 0)
                {
                    var destDir = ReportMediaDirectory(normalizedReportId);
                    EnsureSafeDirectoryHierarchy(destDir);

                    for (var i = 0; i < staged.Staged.Count; i++)
                    {
                        var item = staged.Staged[i];
                        if (item?.Metadata == null)
                            continue;

                        var fileExt = Path.GetExtension(item.Metadata.File ?? string.Empty);
                        var disambiguatedFile = BuildDisambiguatedFileName(item.Metadata.Id, item.Metadata.Sha256, fileExt);
                        var disambiguatedThumb = BuildDisambiguatedFileName(item.Metadata.Id, item.Metadata.ThumbSha256, ".thumb.jpg");

                        item.Metadata.File = MoveStagedFileNoOverwrite(
                            item.StagedFilePath, destDir, item.Metadata.File, item.Metadata.Sha256, item.Metadata.ByteSize,
                            disambiguatedFile, attestedPrior, result.NewlyMovedFiles);
                        item.Metadata.ThumbFile = MoveStagedFileNoOverwrite(
                            item.StagedThumbPath, destDir, item.Metadata.ThumbFile, item.Metadata.ThumbSha256, item.Metadata.ThumbByteSize,
                            disambiguatedThumb, attestedPrior, result.NewlyMovedFiles);

                        keptFiles.Add(item.Metadata.File);
                        keptFiles.Add(item.Metadata.ThumbFile);
                        result.Attachments.Add(item.Metadata);
                    }
                }

                if (existingAttachments != null)
                {
                    var oldSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (var i = 0; i < existingAttachments.Count; i++)
                    {
                        var prev = existingAttachments[i];
                        if (prev == null)
                            continue;
                        if (!string.Equals(prev.Storage ?? ReportAttachmentStorage.Active, ReportAttachmentStorage.Active, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (IsSafeMediaFileName(prev.File) && !keptFiles.Contains(prev.File) && oldSet.Add(prev.File))
                            result.OldFilesToDelete.Add(prev.File);
                        if (IsSafeMediaFileName(prev.ThumbFile) && !keptFiles.Contains(prev.ThumbFile) && oldSet.Add(prev.ThumbFile))
                            result.OldFilesToDelete.Add(prev.ThumbFile);
                    }
                }

                return result;
            }
            catch
            {
                if (result.NewlyMovedFiles.Count > 0)
                    DeleteFilesBestEffort(normalizedReportId, result.NewlyMovedFiles);
                throw;
            }
            finally
            {
                var opToClean = !string.IsNullOrWhiteSpace(operationId) ? operationId : staged?.OperationId;
                if (!string.IsNullOrWhiteSpace(opToClean))
                    CleanupStaged(opToClean);
            }
        }

        public void DeleteFilesBestEffort(string reportId, IEnumerable<string> fileNames)
        {
            if (fileNames == null || !IsValidReportId(reportId))
                return;

            var dir = ReportMediaDirectory(reportId);
            if (!Directory.Exists(dir) || !IsSafeDirectoryChain(dir, DataRoot))
                return;

            foreach (var name in fileNames)
            {
                if (!IsSafeMediaFileName(name))
                    continue;
                var full = Path.Combine(dir, name);
                if (!PathAllowlist.IsUnderRoot(full, dir))
                    continue;
                try
                {
                    if (File.Exists(full))
                        File.Delete(full);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                }
            }

            TryDeleteDirectoryIfEmpty(dir);
        }

        public void CleanupStaged(string operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
                return;

            if (!IsSafeDirectoryChain(StagingRoot, DataRoot))
                return;

            string dir;
            try
            {
                dir = StagingDirectory(operationId);
            }
            catch (ArgumentException)
            {
                return;
            }

            TryDeleteDirectorySafe(dir, log: null);
        }

        /// <summary>Deletes active media, temporary thumbnails, and sidecar plan for a report.</summary>
        public void DeleteReportArtifacts(string reportId)
        {
            if (!IsValidReportId(reportId))
                return;

            var normalized = reportId.ToLowerInvariant();
            if (IsSafeDirectoryChain(MediaRoot, DataRoot))
                TryDeleteDirectorySafe(ReportMediaDirectory(normalized), log: null);
            if (IsSafeDirectoryChain(TempMediaRoot, DataRoot))
                TryDeleteDirectorySafe(ReportTempMediaDirectory(normalized), log: null);

            if (IsSafeDirectoryChain(PlansRoot, DataRoot))
            {
                var planPath = PlanFilePath(normalized);
                try
                {
                    if (File.Exists(planPath) && !IsReparsePoint(planPath))
                        File.Delete(planPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                }
            }
        }

        /// <summary>
        /// Verifies that <paramref name="targetPath"/> is equal to or under <paramref name="rootPath"/>
        /// and that neither <paramref name="rootPath"/> nor any ancestor or segment down to
        /// <paramref name="targetPath"/> contains alternate data stream syntax or traverses a
        /// symbolic link, directory junction, or unsupported reparse point.
        /// </summary>
        public static bool IsSafeDirectoryChain(string targetPath, string rootPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath) || string.IsNullOrWhiteSpace(rootPath))
                return false;

            string fullRoot;
            string fullTarget;
            try
            {
                fullRoot = Path.GetFullPath(rootPath);
                fullTarget = Path.GetFullPath(targetPath);
            }
            catch
            {
                return false;
            }

            var trimmedRoot = TrimTrailingSeparators(fullRoot);
            var trimmedTarget = TrimTrailingSeparators(fullTarget);
            if (!string.Equals(trimmedTarget, trimmedRoot, StringComparison.OrdinalIgnoreCase)
                && !PathAllowlist.IsUnderRoot(fullTarget, fullRoot))
            {
                return false;
            }

            if (ExportPathPolicy.ValidateNoAdsOrReparsePoint(fullRoot, "root") != null)
                return false;
            if (ExportPathPolicy.ValidateNoAdsOrReparsePoint(fullTarget, "path") != null)
                return false;

            // Walk every segment from target up to root to catch any file-at-directory or reparse point.
            var current = trimmedTarget;
            while (!string.IsNullOrEmpty(current))
            {
                if (IsReparsePoint(current) || File.Exists(current))
                    return false;
                if (string.Equals(current, trimmedRoot, StringComparison.OrdinalIgnoreCase))
                    break;
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    return false;
                current = TrimTrailingSeparators(parent);
            }

            try
            {
                var canonicalRoot = TrimTrailingSeparators(ExportPathPolicy.ResolveCanonicalPathBestEffort(fullRoot));
                var canonicalTarget = TrimTrailingSeparators(ExportPathPolicy.ResolveCanonicalPathBestEffort(fullTarget));
                if (!string.Equals(canonicalTarget, canonicalRoot, StringComparison.OrdinalIgnoreCase)
                    && !PathAllowlist.IsUnderRoot(canonicalTarget, canonicalRoot))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Ensures every directory from <see cref="DataRoot"/> down to <paramref name="dirPath"/>
        /// exists and traverses zero symbolic links, junctions, or ADS paths. Fails closed with
        /// <see cref="IOException"/> if any ancestor or target segment is unsafe.
        /// </summary>
        public void EnsureSafeDirectoryHierarchy(string dirPath)
        {
            if (!IsSafeDirectoryChain(dirPath, DataRoot))
                throw new IOException("Refusing to create or access report media directory through an unsafe path or reparse point: " + dirPath);

            var fullRoot = TrimTrailingSeparators(Path.GetFullPath(DataRoot));
            var fullTarget = TrimTrailingSeparators(Path.GetFullPath(dirPath));

            var segments = new Stack<string>();
            var current = fullTarget;
            while (!string.IsNullOrEmpty(current))
            {
                segments.Push(current);
                if (string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase))
                    break;
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Report media directory escaped data root: " + dirPath);
                current = TrimTrailingSeparators(parent);
            }

            while (segments.Count > 0)
            {
                var segment = segments.Pop();
                if (!IsSafeDirectoryChain(segment, DataRoot))
                    throw new IOException("Refusing to create report media directory through an unsafe path or reparse point: " + segment);
                if (!Directory.Exists(segment))
                    Directory.CreateDirectory(segment);
            }

            if (!IsSafeDirectoryChain(fullTarget, DataRoot))
                throw new IOException("Report media directory became unsafe after creation: " + dirPath);
        }

        /// <summary>
        /// Resolves the validated path and live storage state for one attachment (full or thumbnail).
        /// </summary>
        public ResolvedAttachmentFile ResolveAttachmentFile(
            string reportId,
            ReportAttachment att,
            bool thumbnail,
            DateTime? utcNow = null)
        {
            if (!IsValidReportId(reportId) || att == null)
                return new ResolvedAttachmentFile(null, AttachmentFileState.Missing);

            var normalizedReportId = reportId.ToLowerInvariant();
            var storage = string.IsNullOrWhiteSpace(att.Storage) ? ReportAttachmentStorage.Active : att.Storage;
            var isTemp = string.Equals(storage, ReportAttachmentStorage.Temp, StringComparison.OrdinalIgnoreCase);

            var fileName = thumbnail ? att.ThumbFile : att.File;
            if (!IsSafeMediaFileName(fileName))
                return new ResolvedAttachmentFile(null, isTemp ? AttachmentFileState.Expired : AttachmentFileState.Missing);

            if (isTemp && !string.IsNullOrWhiteSpace(att.ExpiresUtc))
            {
                if (DateTimeOffset.TryParse(
                        att.ExpiresUtc,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var expires)
                    && new DateTimeOffset((utcNow ?? DateTime.UtcNow).ToUniversalTime(), TimeSpan.Zero) >= expires)
                {
                    return new ResolvedAttachmentFile(null, AttachmentFileState.Expired);
                }
            }

            var dir = isTemp ? ReportTempMediaDirectory(normalizedReportId) : ReportMediaDirectory(normalizedReportId);
            var fullPath = Path.GetFullPath(Path.Combine(dir, fileName));
            if (!PathAllowlist.IsUnderRoot(fullPath, dir))
                return new ResolvedAttachmentFile(null, AttachmentFileState.Missing);

            if (ExportPathPolicy.ValidateNoAdsOrReparsePoint(fullPath, "attachment") != null)
                return new ResolvedAttachmentFile(null, AttachmentFileState.Missing);

            if (File.Exists(fullPath))
                return new ResolvedAttachmentFile(fullPath, AttachmentFileState.Available);

            if (isTemp)
                return new ResolvedAttachmentFile(null, AttachmentFileState.Expired);

            return Directory.Exists(dir)
                ? new ResolvedAttachmentFile(null, AttachmentFileState.Missing)
                : new ResolvedAttachmentFile(null, AttachmentFileState.Pruned);
        }

        /// <summary>
        /// Safely reads up to <paramref name="maxBytes"/> from <paramref name="path"/> under
        /// <paramref name="expectedRoot"/> with non-locking share flags, ADS/reparse checks, and
        /// post-open SafeFileHandle TOCTOU verification. Closes the OS handle before returning.
        /// </summary>
        public static bool TryReadBoundedBytes(
            string path,
            string expectedRoot,
            long maxBytes,
            out byte[] bytes,
            out string error)
        {
            bytes = null;
            error = null;

            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(expectedRoot) || maxBytes <= 0)
            {
                error = "invalid_arguments";
                return false;
            }

            var adsOrReparseError = ExportPathPolicy.ValidateNoAdsOrReparsePoint(path, "path");
            if (adsOrReparseError != null)
            {
                error = adsOrReparseError.IndexOf("reparse", StringComparison.OrdinalIgnoreCase) >= 0
                    || adsOrReparseError.IndexOf("symbolic link", StringComparison.OrdinalIgnoreCase) >= 0
                    || adsOrReparseError.IndexOf("junction", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "reparse_point"
                    : "outside_root";
                return false;
            }

            string canonicalRoot;
            string canonicalPath;
            try
            {
                canonicalRoot = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(expectedRoot));
                canonicalPath = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(path));
            }
            catch
            {
                error = "outside_root";
                return false;
            }

            if (!PathAllowlist.IsUnderRoot(canonicalPath, canonicalRoot))
            {
                error = "outside_root";
                return false;
            }

            try
            {
                using (var stream = new FileStream(canonicalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var finalPath = ExportPathPolicy.TryGetFinalPathName(stream.SafeFileHandle);
                    if (!string.IsNullOrEmpty(finalPath))
                    {
                        if (!PathAllowlist.IsUnderRoot(finalPath, canonicalRoot))
                        {
                            error = "outside_root";
                            return false;
                        }
                    }
                    else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        error = "outside_root";
                        return false;
                    }

                    if (stream.CanSeek && stream.Length > maxBytes)
                    {
                        error = "too_large";
                        return false;
                    }

                    if (!TryReadStreamBounded(stream, maxBytes, out bytes))
                    {
                        error = "too_large";
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                error = "read_failed";
                return false;
            }
        }

        /// <summary>
        /// Validates an attachment path before handing it to an external OS viewer (ShellExecute):
        /// rejects UNC/relative paths before touching the filesystem, blocks ADS/reparse points,
        /// confines the canonical and post-open handle target strictly under <see cref="MediaRoot"/>
        /// and outside <see cref="StagingRoot"/>, enforces PNG/JPEG extension, and verifies PNG/JPEG magic bytes.
        /// </summary>
        public bool TryValidateExternalImagePath(string path, out string canonicalPath, out string error)
        {
            canonicalPath = null;
            error = null;

            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Attachment path is required.";
                return false;
            }

            if (char.IsWhiteSpace(path[0]) || char.IsWhiteSpace(path[path.Length - 1]))
            {
                error = "Attachment path must not have leading or trailing whitespace.";
                return false;
            }

            // Reject UNC and non-drive-rooted paths BEFORE ExportPathPolicy.ValidateNoAdsOrReparsePoint
            // so Windows FindFirstFileW cannot trigger an outbound SMB probe.
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            {
                error = "UNC and network paths are not allowed.";
                return false;
            }

            if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
            {
                error = "Attachment path must be an absolute local drive path.";
                return false;
            }

            if (path[path.Length - 1] == '.' || path[path.Length - 1] == '\\' || path[path.Length - 1] == '/')
            {
                error = "Attachment path must reference an image file.";
                return false;
            }

            var adsOrReparseError = ExportPathPolicy.ValidateNoAdsOrReparsePoint(path, "attachment");
            if (adsOrReparseError != null)
            {
                error = adsOrReparseError;
                return false;
            }

            string canonicalMediaRoot;
            string canonicalStagingRoot;
            string resolvedPath;
            try
            {
                canonicalMediaRoot = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(MediaRoot));
                canonicalStagingRoot = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(StagingRoot));
                resolvedPath = ExportPathPolicy.ResolveCanonicalPathBestEffort(Path.GetFullPath(path));
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            if (!IsStrictlyUnderActiveOrTempMedia(resolvedPath, canonicalMediaRoot, canonicalStagingRoot))
            {
                error = "Attachment path must be inside report-media and outside staging.";
                return false;
            }

            if (!HasAllowedImageExtension(resolvedPath))
            {
                error = "Only PNG and JPEG attachments can be opened.";
                return false;
            }

            try
            {
                using (var stream = new FileStream(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var finalPath = ExportPathPolicy.TryGetFinalPathName(stream.SafeFileHandle);
                    if (!string.IsNullOrEmpty(finalPath))
                    {
                        if (!IsStrictlyUnderActiveOrTempMedia(finalPath, canonicalMediaRoot, canonicalStagingRoot))
                        {
                            error = "Opened attachment handle resolved outside report-media or inside staging.";
                            return false;
                        }
                        if (!HasAllowedImageExtension(finalPath))
                        {
                            error = "Opened attachment target must have a PNG or JPEG extension.";
                            return false;
                        }
                    }
                    else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        error = "Could not verify final attachment path.";
                        return false;
                    }

                    var header = new byte[12];
                    var totalRead = 0;
                    while (totalRead < header.Length)
                    {
                        var read = stream.Read(header, totalRead, header.Length - totalRead);
                        if (read <= 0)
                            break;
                        totalRead += read;
                    }

                    var isPng = totalRead >= 8
                        && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
                        && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A;
                    var isJpeg = totalRead >= 3
                        && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;

                    if (!isPng && !isJpeg)
                    {
                        error = "Attachment file does not have valid PNG or JPEG magic bytes.";
                        return false;
                    }

                    canonicalPath = !string.IsNullOrEmpty(finalPath) ? finalPath : resolvedPath;
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is ArgumentException || ex is NotSupportedException)
            {
                error = ex.Message;
                return false;
            }
        }

        public static string ComputeSha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes ?? new byte[0]);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }

        internal static bool IsValidReportId(string reportId)
        {
            return reportId != null && reportId.Length == 32 && Guid.TryParseExact(reportId, "N", out _);
        }

        private static readonly HashSet<string> ReservedDeviceNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            };

        private static bool HasAllowedImageExtension(string fileNameOrPath)
        {
            if (string.IsNullOrWhiteSpace(fileNameOrPath))
                return false;
            var ext = Path.GetExtension(fileNameOrPath);
            return string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsStrictlyUnderActiveOrTempMedia(string candidate, string canonicalMediaRoot, string canonicalStagingRoot)
        {
            if (!PathAllowlist.IsUnderRoot(candidate, canonicalMediaRoot))
                return false;
            if (PathAllowlist.IsUnderRoot(candidate, canonicalStagingRoot))
                return false;
            if (string.Equals(candidate.TrimEnd('\\', '/'), canonicalStagingRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        internal static bool IsSafeMediaFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || fileName.Length > 128)
                return false;
            if (char.IsWhiteSpace(fileName[0]) || char.IsWhiteSpace(fileName[fileName.Length - 1]))
                return false;
            if (fileName[fileName.Length - 1] == '.')
                return false;
            if (fileName.IndexOf("..", StringComparison.Ordinal) >= 0)
                return false;

            for (var i = 0; i < fileName.Length; i++)
            {
                var c = fileName[i];
                if (c < 0x20
                    || c == '*' || c == '?' || c == '"' || c == '<' || c == '>'
                    || c == '|' || c == '/' || c == '\\' || c == ':')
                {
                    return false;
                }
            }

            if (!HasAllowedImageExtension(fileName))
                return false;

            var firstDot = fileName.IndexOf('.');
            if (firstDot <= 0)
                return false;
            var stem = fileName.Substring(0, firstDot).Trim();
            if (stem.Length == 0 || ReservedDeviceNames.Contains(stem))
                return false;

            return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
        }

        internal static bool IsReparsePoint(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException
                || ex is IOException || ex is UnauthorizedAccessException
                || ex is ArgumentException || ex is NotSupportedException)
            {
                return false;
            }
        }

        internal sealed class MediaDirectoryInspection
        {
            public MediaDirectoryInspection(string path, string name, DateTime effectiveWriteUtc, long totalBytes, bool isReparsePoint)
            {
                Path = path;
                Name = name;
                EffectiveWriteUtc = effectiveWriteUtc;
                TotalBytes = totalBytes;
                IsReparsePoint = isReparsePoint;
            }

            public string Path { get; }
            public string Name { get; }
            public DateTime EffectiveWriteUtc { get; }
            public long TotalBytes { get; }
            public bool IsReparsePoint { get; }
        }

        /// <summary>
        /// Iteratively inspects a media directory without descending into reparse points (junctions or symlinks).
        /// Uses Max(dirWriteUtc, maxFileWriteUtc) so newly created directories or freshly updated files remain
        /// protected by the orphan grace window.
        /// </summary>
        internal static MediaDirectoryInspection InspectDirectorySafe(string dir)
        {
            var name = Path.GetFileName(dir);
            DateTime dirWriteUtc;
            try
            {
                dirWriteUtc = Directory.GetLastWriteTimeUtc(dir);
            }
            catch
            {
                dirWriteUtc = DateTime.UtcNow;
            }

            FileAttributes rootAttrs;
            try
            {
                rootAttrs = File.GetAttributes(dir);
            }
            catch
            {
                return new MediaDirectoryInspection(dir, name, DateTime.UtcNow, 0, isReparsePoint: false);
            }

            if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
                return new MediaDirectoryInspection(dir, name, dirWriteUtc, 0, isReparsePoint: true);

            long totalBytes = 0;
            var maxWriteUtc = dirWriteUtc;
            var stack = new Stack<string>();
            stack.Push(dir);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                try
                {
                    var currentWriteUtc = Directory.GetLastWriteTimeUtc(current);
                    if (currentWriteUtc > maxWriteUtc)
                        maxWriteUtc = currentWriteUtc;
                }
                catch
                {
                }

                try
                {
                    var files = Directory.GetFiles(current);
                    for (var i = 0; i < files.Length; i++)
                    {
                        try
                        {
                            var fileAttrs = File.GetAttributes(files[i]);
                            if ((fileAttrs & FileAttributes.ReparsePoint) != 0)
                                continue;
                            var fi = new FileInfo(files[i]);
                            if (!fi.Exists) continue;
                            totalBytes += fi.Length;
                            if (fi.LastWriteTimeUtc > maxWriteUtc)
                                maxWriteUtc = fi.LastWriteTimeUtc;
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }

                try
                {
                    var subdirs = Directory.GetDirectories(current);
                    for (var i = 0; i < subdirs.Length; i++)
                    {
                        try
                        {
                            var subAttrs = File.GetAttributes(subdirs[i]);
                            if ((subAttrs & FileAttributes.ReparsePoint) != 0)
                                continue;
                            stack.Push(subdirs[i]);
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }

            return new MediaDirectoryInspection(dir, name, maxWriteUtc, totalBytes, isReparsePoint: false);
        }

        /// <summary>
        /// Safely deletes a directory tree on .NET Framework 4.8 and .NET 8/10 without ever traversing
        /// NTFS junctions or symbolic links. Reparse points are unlinked with <c>Directory.Delete(path, false)</c>.
        /// </summary>
        internal static bool TryDeleteDirectorySafe(string dir, Action<string> log = null)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return false;

            FileAttributes rootAttrs;
            try
            {
                rootAttrs = File.GetAttributes(dir);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                log?.Invoke("Cannot inspect report media directory " + dir + ": " + ex.Message);
                return false;
            }

            if ((rootAttrs & FileAttributes.Directory) == 0)
                return false;

            if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
            {
                try
                {
                    Directory.Delete(dir, recursive: false);
                    return true;
                }
                catch (DirectoryNotFoundException)
                {
                    return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    log?.Invoke("Cannot remove report media reparse point " + dir + ": " + ex.Message);
                    return false;
                }
            }

            var allDeleted = true;
            var toVisit = new Stack<string>();
            var dirsBottomUp = new Stack<string>();
            toVisit.Push(dir);

            while (toVisit.Count > 0)
            {
                var current = toVisit.Pop();
                dirsBottomUp.Push(current);

                string[] files;
                try
                {
                    files = Directory.GetFiles(current);
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    log?.Invoke("Cannot enumerate report media files in " + current + ": " + ex.Message);
                    allDeleted = false;
                    continue;
                }

                for (var i = 0; i < files.Length; i++)
                {
                    try
                    {
                        var fileAttrs = File.GetAttributes(files[i]);
                        if ((fileAttrs & FileAttributes.ReadOnly) != 0 && (fileAttrs & FileAttributes.ReparsePoint) == 0)
                            File.SetAttributes(files[i], fileAttrs & ~FileAttributes.ReadOnly);
                        File.Delete(files[i]);
                    }
                    catch (FileNotFoundException)
                    {
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        log?.Invoke("Cannot clean report media file " + files[i] + ": " + ex.Message);
                        allDeleted = false;
                    }
                }

                string[] subdirs;
                try
                {
                    subdirs = Directory.GetDirectories(current);
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    log?.Invoke("Cannot enumerate report media subdirectories in " + current + ": " + ex.Message);
                    allDeleted = false;
                    continue;
                }

                for (var i = 0; i < subdirs.Length; i++)
                {
                    var sub = subdirs[i];
                    FileAttributes subAttrs;
                    try
                    {
                        subAttrs = File.GetAttributes(sub);
                    }
                    catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
                    {
                        continue;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        log?.Invoke("Cannot inspect report media subdirectory " + sub + ": " + ex.Message);
                        allDeleted = false;
                        continue;
                    }

                    if ((subAttrs & FileAttributes.ReparsePoint) != 0)
                    {
                        try
                        {
                            Directory.Delete(sub, recursive: false);
                        }
                        catch (DirectoryNotFoundException)
                        {
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                        {
                            log?.Invoke("Cannot remove report media reparse point " + sub + ": " + ex.Message);
                            allDeleted = false;
                        }
                    }
                    else
                    {
                        toVisit.Push(sub);
                    }
                }
            }

            while (dirsBottomUp.Count > 0)
            {
                var current = dirsBottomUp.Pop();
                try
                {
                    if (Directory.Exists(current))
                        Directory.Delete(current, recursive: false);
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    log?.Invoke("Cannot clean report media directory " + current + ": " + ex.Message);
                    allDeleted = false;
                }
            }

            return allDeleted;
        }

        private static string RequireReportId(string reportId)
        {
            if (!IsValidReportId(reportId))
                throw new ArgumentException("Invalid report_id.", nameof(reportId));
            return reportId.ToLowerInvariant();
        }

        private static string RequireOperationId(string operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId) || operationId.Length > 64)
                throw new ArgumentException("Invalid operation_id.", nameof(operationId));
            for (var i = 0; i < operationId.Length; i++)
            {
                var c = operationId[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                    throw new ArgumentException("Invalid operation_id.", nameof(operationId));
            }
            return operationId;
        }

        private static string NormalizeOrGenerateOperationId(string operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
                return Guid.NewGuid().ToString("N");
            return RequireOperationId(operationId.Trim());
        }

        private static string TryReadCaptureBounded(string canonicalSource, string canonicalCaptures, out byte[] bytes, out string detail)
        {
            bytes = null;
            detail = null;
            try
            {
                using (var stream = new FileStream(canonicalSource, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var finalPath = ExportPathPolicy.TryGetFinalPathName(stream.SafeFileHandle);
                    if (!string.IsNullOrEmpty(finalPath))
                    {
                        if (!PathAllowlist.IsUnderRoot(finalPath, canonicalCaptures))
                        {
                            detail = "Opened file handle resolved outside the captures directory.";
                            return "outside_captures";
                        }
                    }
                    else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        detail = "Could not verify opened file handle path.";
                        return "outside_captures";
                    }

                    if (stream.CanSeek)
                    {
                        if (stream.Length <= 0)
                        {
                            detail = "Image file is empty.";
                            return "invalid_format";
                        }
                        if (stream.Length > ReportAttachmentLimits.MaxBytesPerFile)
                        {
                            detail = $"File exceeds {ReportAttachmentLimits.MaxBytesPerFile} bytes.";
                            return "too_large";
                        }
                    }

                    if (!TryReadStreamBounded(stream, ReportAttachmentLimits.MaxBytesPerFile, out bytes))
                    {
                        detail = $"File exceeds {ReportAttachmentLimits.MaxBytesPerFile} bytes.";
                        return "too_large";
                    }
                }
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is ArgumentException || ex is NotSupportedException)
            {
                detail = ex.Message;
                return "read_failed";
            }
        }

        private static bool TryReadStreamBounded(Stream stream, long maxBytes, out byte[] bytes)
        {
            bytes = null;
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[16384];
                long total = 0;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                        return false;
                    ms.Write(buffer, 0, read);
                }
                bytes = ms.ToArray();
                return true;
            }
        }

        private static void WriteNewFileFlushed(string path, byte[] bytes)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static string BuildDisambiguatedFileName(string attachmentId, string fullSha256, string suffix)
        {
            if (!ReportAttachmentLimits.IsValidAttachmentId(attachmentId)
                || !ReportAttachmentLimits.IsValidSha256(fullSha256)
                || string.IsNullOrEmpty(suffix))
            {
                return null;
            }
            return attachmentId + "-" + fullSha256.Substring(0, 16).ToLowerInvariant() + suffix;
        }

        private struct AttestedPriorFile
        {
            public AttestedPriorFile(string sha256, long byteSize)
            {
                Sha256 = sha256;
                ByteSize = byteSize;
            }

            public readonly string Sha256;
            public readonly long ByteSize;
        }

        private static Dictionary<string, AttestedPriorFile> BuildAttestedPriorFileMap(IReadOnlyList<ReportAttachment> existingAttachments)
        {
            if (existingAttachments == null || existingAttachments.Count == 0)
                return null;

            var map = new Dictionary<string, AttestedPriorFile>(StringComparer.OrdinalIgnoreCase);
            var conflicted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddEntry(string fileName, string sha256, long byteSize)
            {
                if (!IsSafeMediaFileName(fileName) || !ReportAttachmentLimits.IsValidSha256(sha256) || byteSize <= 0)
                    return;
                if (conflicted.Contains(fileName))
                    return;
                if (map.TryGetValue(fileName, out var existing))
                {
                    if (!string.Equals(existing.Sha256, sha256, StringComparison.OrdinalIgnoreCase) || existing.ByteSize != byteSize)
                    {
                        map.Remove(fileName);
                        conflicted.Add(fileName);
                    }
                    return;
                }
                map[fileName] = new AttestedPriorFile(sha256, byteSize);
            }

            for (var i = 0; i < existingAttachments.Count; i++)
            {
                var prev = existingAttachments[i];
                if (prev == null)
                    continue;
                if (!string.Equals(prev.Storage ?? ReportAttachmentStorage.Active, ReportAttachmentStorage.Active, StringComparison.OrdinalIgnoreCase))
                    continue;
                AddEntry(prev.File, prev.Sha256, prev.ByteSize);
                AddEntry(prev.ThumbFile, prev.ThumbSha256, prev.ThumbByteSize);
            }

            return map;
        }

        private string MoveStagedFileNoOverwrite(
            string stagedPath,
            string destDir,
            string fileName,
            string expectedSha256,
            long expectedByteSize,
            string disambiguatedFileName,
            Dictionary<string, AttestedPriorFile> attestedPriorFiles,
            List<string> newlyMovedFiles)
        {
            if (string.IsNullOrEmpty(stagedPath) || !IsSafeMediaFileName(fileName))
                throw new IOException("Invalid staged attachment filename.");
            if (!ReportAttachmentLimits.IsValidSha256(expectedSha256))
                throw new IOException("Invalid expected attachment SHA-256.");
            if (!IsSafeDirectoryChain(destDir, DataRoot))
                throw new IOException("Refusing to commit attachment into unsafe directory chain: " + destDir);
            if (IsReparsePoint(stagedPath))
                throw new IOException("Refusing to commit staged attachment reparse point.");

            var candidates = !string.IsNullOrEmpty(disambiguatedFileName)
                && !string.Equals(disambiguatedFileName, fileName, StringComparison.OrdinalIgnoreCase)
                ? new[] { fileName, disambiguatedFileName }
                : new[] { fileName };

            for (var c = 0; c < candidates.Length; c++)
            {
                var candidate = candidates[c];
                if (!IsSafeMediaFileName(candidate))
                    throw new IOException("Invalid destination attachment filename.");

                var destPath = Path.Combine(destDir, candidate);
                if (!PathAllowlist.IsUnderRoot(destPath, destDir))
                    throw new IOException("Attachment destination escaped report media directory.");

                if (!File.Exists(destPath))
                {
                    try
                    {
                        File.Move(stagedPath, destPath);
                        newlyMovedFiles.Add(candidate);
                        return candidate;
                    }
                    catch (IOException) when (File.Exists(destPath))
                    {
                        // Concurrent file appeared; fall through to O(1) prior-attestation check or disambiguation.
                    }
                }

                // P1-03: O(1) reuse when attested by prior report metadata (matching full SHA-256 + byte size);
                // NEVER read or hash colliding files synchronously on Revit's UI thread.
                if (!IsReparsePoint(destPath)
                    && attestedPriorFiles != null
                    && attestedPriorFiles.TryGetValue(candidate, out var attested)
                    && string.Equals(attested.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase)
                    && attested.ByteSize == expectedByteSize
                    && TryGetFileLength(destPath, out var actualLength)
                    && actualLength == expectedByteSize)
                {
                    try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
                    return candidate;
                }
            }

            throw new IOException("Destination attachment file already exists and is not attested by prior report metadata: " + fileName);
        }

        private static bool TryGetFileLength(string path, out long length)
        {
            length = -1;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return false;
                length = fi.Length;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        private static string TrimTrailingSeparators(string fullPath)
        {
            var root = Path.GetPathRoot(fullPath) ?? string.Empty;
            var trimmed = fullPath.TrimEnd('\\', '/');
            if (trimmed.Length < root.Length)
                return root;
            return trimmed;
        }

        private static RejectedAttachment Reject(ReportAttachmentInput input, string reason, string detail)
        {
            return new RejectedAttachment
            {
                Id = input?.Id,
                SourcePath = input?.SourcePath,
                Reason = reason,
                Detail = detail
            };
        }

        private static void TryDeleteDirectoryIfEmpty(string dir)
        {
            try
            {
                if (Directory.Exists(dir) && !IsReparsePoint(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                    Directory.Delete(dir, recursive: false);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
            }
        }
    }
}
