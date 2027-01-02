using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RvtMcp.Plugin.Localization;
using RvtMcp.Plugin.Reports.Model;
using RvtMcp.Plugin.Reports.Presentation;
using RvtMcp.Plugin.Reports.Views;
using static H;

/// <summary>
/// WPF STA checks for BW-REPORT-002 PR 1 §7.1: thumbnail strip (Wide/Compact, Light/Dark),
/// inline attachment hyperlinks, Lightbox overlay, focus trap &amp; keyboard navigation, zero Windows file locks,
/// live replacement safety, load-by-ID outside top 500 + pinned refresh, 500-report 0-decode gate,
/// dual-bounded LRU (entries &amp; 12 MiB bytes) + epoch race &amp; hidden-window retention,
/// ShowReport in-flight refresh &amp; attachment_id opening Lightbox, Compact virtualized scroll recovery,
/// imported report zero-media gate, pruned/expired fallbacks, and pixel/edge caps.
/// </summary>
internal static class ReportMediaChecks
{
    public static void All()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "rvt-mcp-media-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            StripAndInlineHyperlinkAndThemes(tempRoot);
            ImportedReportHidesAttachmentsAndBlocksLightbox(tempRoot);
            LightboxNavigationFocusTrapZeroFileLocksAndExternal(tempRoot);
            LiveReplacementSafetyAndRemoval(tempRoot);
            LoadByIdOutsideTop500AndPinnedRefresh(tempRoot);
            ShowReportInFlightRefreshAndAttachmentIdLightbox(tempRoot);
            FiveHundredReportZeroDecodeGate(tempRoot);
            BitmapCacheByteCapAndEpoch(tempRoot);
            LruBudgetAndHideReleaseAndCompactHiddenSwitches(tempRoot);
            CompactVirtualizedScrollRestoresTiles(tempRoot);
            PrunedAndExpiredFallbacks(tempRoot);
            TallVerticalAndPixelCapAndOversizeEdgeRejection(tempRoot);
            ThumbnailEncoderRealGdiChecks();
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    /// <summary>1 &amp; 2. ReportImagesStrip in Wide &amp; Compact (Light &amp; Dark), scaling modes, 0 Image in FlowDocument, inline hyperlink opens exact Lightbox index.</summary>
    private static void StripAndInlineHyperlinkAndThemes(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "strip-themes");
        var reportId = "11111111111111111111111111111111";
        var att0 = CreateImageAttachment(mediaRoot, reportId, "plan_2d", "2d", "Level 1 floor plan", "Level 1", 640, 480, asJpeg: false, Colors.SteelBlue);
        var att1 = CreateImageAttachment(mediaRoot, reportId, "iso_3d", "3d", "3D isometric review", "{3D}", 800, 600, asJpeg: true, Colors.SeaGreen);

        var report = MakeMediaReport(reportId, "Visual report with inline attachments",
            "Inspect ![Level 1 floor plan](attachment:#0) and ![3D isometric review](attachment:#1).",
            new[] { att0, att1 });

        var activities = new List<ReportActivityEvent>();
        var runtime = new FakeReportsRuntime
        {
            Reports = new List<AgentReport> { report },
            ActiveDocument = DemoData.ActiveA,
            MediaRoot = mediaRoot
        };
        var nav = new FakeNavigation();
        var screen = new FakeScreen();
        using (var vm = new ReportsViewModel(runtime, nav, DisplayMode.Wide, activities.Add))
        {
            var window = new ReportsWindow(vm, new RvtMcp.Plugin.ReportsWindowState(RvtMcp.Plugin.ReportsWindowMode.Wide), _ => { }, screen, isDarkTheme: false);
            try
            {
                window.Show();
                Expect(WaitFor(() => !vm.IsLoading), "wide: initial load completed");
                var wide = window.View as ReportsWideView;
                Expect(wide != null && wide.Images.Visibility == Visibility.Visible, "wide: ReportImagesStrip is visible");
                Expect(wide.Images.Tiles.Count == 2, "wide: 2 tiles rendered");
                Expect(Near(wide.Images.Tiles[0].Width, ReportImagesStrip.WideTileWidth)
                    && Near(wide.Images.Tiles[0].Height, ReportImagesStrip.WideTileHeight), "wide: fixed 120x84 tile size");
                Expect(RenderOptions.GetBitmapScalingMode(wide.Images.TileImages[0]) == BitmapScalingMode.Linear,
                    "wide strip uses BitmapScalingMode.Linear");
                Expect(RenderOptions.GetBitmapScalingMode(window.LightboxOverlay.PreviewImage) == BitmapScalingMode.HighQuality,
                    "Lightbox uses BitmapScalingMode.HighQuality");
                Expect(WaitFor(() => !wide.Images.HasPendingDecodes && wide.Images.TileImages.All(img => img.Source != null)),
                    "wide: both thumbnails decoded asynchronously");
                Expect(runtime.ReadBytesCount >= 2, "decoder routed reads through IReportMediaRuntime.TryReadAttachmentBytes");

                // ZERO Image elements inside FlowDocument!
                var docImages = Elements(wide.Body.Document).OfType<InlineUIContainer>().Count(c => c.Child is Image)
                    + Elements(wide.Body.Document).OfType<BlockUIContainer>().Count(c => c.Child is Image);
                Expect(docImages == 0, "FlowDocument contains 0 Image elements");

                // Inline attachment hyperlinks open exact index in Lightbox
                var attLinks = ReportsChecks.BodyLinks(wide.Body).Where(l => Equals(l.Tag, "ReportAttachmentLink")).ToList();
                Expect(attLinks.Count == 2, "body contains 2 inline attachment hyperlinks, got " + attLinks.Count);
                Click(attLinks[1]);
                Expect(vm.IsLightboxOpen && vm.LightboxIndex == 1 && vm.LightboxAttachment?.Id == "iso_3d",
                    "clicking 2nd inline attachment link opens Lightbox at index 1");
                Expect(window.LightboxOverlay.Visibility == Visibility.Visible, "Lightbox overlay is visible");
                Expect(WaitFor(() => !window.LightboxOverlay.HasPendingDecode && window.LightboxOverlay.PreviewImage.Source != null),
                    "Lightbox decoded image 1");
                Expect(activities.Any(a => a.Action == "lightbox_opened" && a.ReportId == reportId && a.AttachmentId == "iso_3d"),
                    "lightbox_opened activity logged with attachment_id");

                // Light -> Dark theme switch keeps Lightbox & strip clean
                window.SetDarkTheme(true);
                Pump();
                Expect(window.IsDarkTheme && window.LightboxOverlay.Visibility == Visibility.Visible, "Dark theme preserves open Lightbox");
                vm.CloseLightbox("user");
                Pump();
                Expect(!vm.IsLightboxOpen && window.LightboxOverlay.PreviewImage.Source == null, "closing Lightbox clears Image.Source");

                // Switch to Compact (Dark & Light)
                vm.Mode = DisplayMode.Compact;
                Pump();
                var compact = window.View as ReportsCompactView;
                Expect(compact != null && compact.OpenBody != null, "compact: open card body present");
                var cStrip = compact.OpenBody.Images;
                Expect(cStrip.Visibility == Visibility.Visible && cStrip.Tiles.Count == 2, "compact: strip visible with 2 tiles");
                Expect(Near(cStrip.Tiles[0].Width, ReportImagesStrip.CompactTileWidth)
                    && Near(cStrip.Tiles[0].Height, ReportImagesStrip.CompactTileHeight), "compact: fixed 88x64 tile size");
                Expect(RenderOptions.GetBitmapScalingMode(cStrip.TileImages[0]) == BitmapScalingMode.Linear,
                    "compact strip uses BitmapScalingMode.Linear");
                Expect(WaitFor(() => !cStrip.HasPendingDecodes && cStrip.TileImages.All(img => img.Source != null)),
                    "compact: thumbnails served/decoded");

                window.SetDarkTheme(false);
                Pump();
                var compactLight = window.View as ReportsCompactView;
                Expect(!window.IsDarkTheme && compactLight != null && compactLight.OpenBody != null,
                    "compact light: open body restored after Dark -> Light switch");
                Expect(WaitFor(() => !compactLight.OpenBody.Images.HasPendingDecodes
                    && compactLight.OpenBody.Images.TileImages.All(img => img.Source != null)),
                    "compact light: thumbnails restored after Dark -> Light switch");
            }
            finally
            {
                window.CloseForShutdown();
                Pump();
            }
        }
    }

    /// <summary>Imported report (Share != null) with Attachments renders 0 tiles, 0 attachment hyperlinks, and cannot open Lightbox.</summary>
    private static void ImportedReportHidesAttachmentsAndBlocksLightbox(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "imported-no-media");
        var reportId = "12121212121212121212121212121212";
        var att = CreateImageAttachment(mediaRoot, reportId, "plan_imp", "2d", "Shared plan", "Level 1", 320, 240, asJpeg: false, Colors.CadetBlue);
        var imported = MakeMediaReport(reportId, "Imported report with attachments metadata",
            "See ![Shared plan](attachment:#0).", new[] { att });
        imported.Share = new ReportShare { SharedBy = "Alex", ImportedUtc = DemoData.Local(0, 14, 0) };

        using (var s = new Scenario(DisplayMode.Wide, reports: new List<AgentReport> { imported }))
        {
            s.Runtime.MediaRoot = mediaRoot;
            s.Show();
            Expect(s.ViewModel.SelectedDetail != null && s.ViewModel.SelectedDetail.IsImported, "selected report is imported");
            Expect(s.ViewModel.SelectedDetail.Attachments.Count == 0, "imported report exposes 0 attachment view models");
            Expect(s.Wide.Images.Visibility == Visibility.Collapsed && s.Wide.Images.Tiles.Count == 0,
                "imported report renders 0 tiles in ReportImagesStrip");
            var attLinks = ReportsChecks.BodyLinks(s.Wide.Body).Where(l => Equals(l.Tag, "ReportAttachmentLink")).ToList();
            Expect(attLinks.Count == 0, "imported report renders 0 attachment hyperlinks");

            s.ViewModel.OpenLightbox(0, "user");
            s.ViewModel.OpenLightboxById(att.Id, "user");
            s.ViewModel.ShowReport(reportId, att.Id, openLightbox: true);
            Pump();
            Expect(!s.ViewModel.IsLightboxOpen && s.Window.LightboxOverlay.Visibility == Visibility.Collapsed,
                "imported report cannot open Lightbox");
        }
    }

    /// <summary>3 &amp; 4. Closed-Lightbox non-stealing keys, focus trap &amp; restoration, backdrop &amp; Close button, Prev/Next/Esc, external viewer, ZERO file locks.</summary>
    private static void LightboxNavigationFocusTrapZeroFileLocksAndExternal(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "nav-locks");
        var reportId = "22222222222222222222222222222222";
        var att0 = CreateImageAttachment(mediaRoot, reportId, "shot_a", "before", "Before move", "Level 2", 400, 300, asJpeg: false, Colors.Coral);
        var att1 = CreateImageAttachment(mediaRoot, reportId, "shot_b", "after", "After move", "Level 2", 400, 300, asJpeg: false, Colors.MediumPurple);
        var report = MakeMediaReport(reportId, "Lock and nav check", "Body", new[] { att0, att1 });

        var activities = new List<ReportActivityEvent>();
        var runtime = new FakeReportsRuntime
        {
            Reports = new List<AgentReport> { report },
            ActiveDocument = DemoData.ActiveA,
            MediaRoot = mediaRoot
        };
        using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide, activities.Add))
        {
            var window = new ReportsWindow(vm, new RvtMcp.Plugin.ReportsWindowState(RvtMcp.Plugin.ReportsWindowMode.Wide), _ => { }, new FakeScreen());
            try
            {
                window.Show();
                window.Activate();
                Expect(WaitFor(() => !vm.IsLoading), "nav-locks: initial load completed");
                var wide = window.View as ReportsWideView;
                Expect(WaitFor(() => !wide.Images.HasPendingDecodes && wide.Images.TileImages.All(i => i.Source != null)),
                    "strip tiles decoded");

                // Closed Lightbox must NOT steal Esc / Left / Right keys (e.Handled == false)
                Expect(!RaisePreviewKey(window, Key.Escape), "closed Lightbox does not steal Escape");
                Expect(!RaisePreviewKey(window, Key.Left), "closed Lightbox does not steal Left");
                Expect(!RaisePreviewKey(window, Key.Right), "closed Lightbox does not steal Right");

                // Verify focus trap configuration on Lightbox card
                Expect(KeyboardNavigation.GetTabNavigation(window.LightboxOverlay.Card) == KeyboardNavigationMode.Cycle,
                    "Lightbox card traps Tab with KeyboardNavigationMode.Cycle");
                Expect(KeyboardNavigation.GetDirectionalNavigation(window.LightboxOverlay.Card) == KeyboardNavigationMode.Contained,
                    "Lightbox card contains directional navigation");

                // Focus tile 0 before opening -> Lightbox moves focus into overlay on open, restores to tile 0 on close!
                wide.Images.Tiles[0].Focus();
                Keyboard.Focus(wide.Images.Tiles[0]);
                Pump();
                Expect(ReferenceEquals(Keyboard.FocusedElement, wide.Images.Tiles[0]), "tile 0 holds keyboard focus before open");

                // Click tile 0 -> opens Lightbox at 0
                Click(wide.Images.Tiles[0]);
                Expect(vm.IsLightboxOpen && vm.LightboxIndex == 0 && !vm.CanLightboxPrev && vm.CanLightboxNext,
                    "tile 0 opens Lightbox at index 0 with Next enabled");
                Expect(WaitFor(() => window.LightboxOverlay.Card.IsKeyboardFocusWithin),
                    "opening Lightbox moves keyboard focus into Lightbox card");
                Expect(ReferenceEquals(Keyboard.FocusedElement, window.LightboxOverlay.CloseButton),
                    "Lightbox focuses Close button on open");
                Expect(WaitFor(() => !window.LightboxOverlay.HasPendingDecode && window.LightboxOverlay.PreviewImage.Source != null),
                    "Lightbox displaying shot_a");
                Expect(window.LightboxOverlay.CounterText.Text == L.T("reports.lightbox.counter", ("index", 1), ("total", 2)),
                    "counter reads 1 / 2");

                // Close button closes Lightbox and restores focus to tile 0
                Click(window.LightboxOverlay.CloseButton);
                Expect(!vm.IsLightboxOpen && window.LightboxOverlay.Visibility == Visibility.Collapsed
                    && window.LightboxOverlay.PreviewImage.Source == null,
                    "Close button closes Lightbox and nulls Image.Source");
                Expect(ReferenceEquals(Keyboard.FocusedElement, wide.Images.Tiles[0]),
                    "closing Lightbox restores focus to previously focused tile");

                // Re-open -> backdrop click closes with trigger == "backdrop" and restores focus
                Click(wide.Images.Tiles[0]);
                Expect(WaitFor(() => !window.LightboxOverlay.HasPendingDecode && window.LightboxOverlay.PreviewImage.Source != null),
                    "Lightbox re-opened on shot_a");
                window.LightboxOverlay.Backdrop.RaiseEvent(
                    new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.MouseLeftButtonDownEvent
                    });
                Pump();
                Expect(!vm.IsLightboxOpen && window.LightboxOverlay.Visibility == Visibility.Collapsed,
                    "backdrop click closes Lightbox");
                Expect(activities.Any(a => a.Action == "lightbox_closed" && a.Trigger == "backdrop"),
                    "backdrop click logs lightbox_closed with trigger == 'backdrop'");
                Expect(ReferenceEquals(Keyboard.FocusedElement, wide.Images.Tiles[0]),
                    "backdrop close restores focus to tile 0");

                // Re-open for file lock, Next/Prev/External, and Escape checks
                Click(wide.Images.Tiles[0]);
                Expect(WaitFor(() => !window.LightboxOverlay.HasPendingDecode && window.LightboxOverlay.PreviewImage.Source != null),
                    "Lightbox opened for zero-lock check");

                // ZERO WINDOWS FILE LOCKS: delete BOTH full and thumb files on disk while Strip AND Lightbox are displaying them!
                var fullPath0 = Path.Combine(mediaRoot, reportId, att0.File);
                var thumbPath0 = Path.Combine(mediaRoot, reportId, att0.ThumbFile);
                Expect(File.Exists(fullPath0) && File.Exists(thumbPath0), "files exist before delete test");
                File.Delete(fullPath0);
                File.Delete(thumbPath0);
                Expect(!File.Exists(fullPath0) && !File.Exists(thumbPath0), "zero file locks: File.Delete succeeded while displayed");

                // Next button -> index 1
                Click(window.LightboxOverlay.NextButton);
                Expect(vm.LightboxIndex == 1 && vm.CanLightboxPrev && !vm.CanLightboxNext, "Next moves to index 1");
                Expect(WaitFor(() => !window.LightboxOverlay.HasPendingDecode && window.LightboxOverlay.PreviewImage.Source != null),
                    "Lightbox displaying shot_b");

                // Open in default viewer button calls runtime
                Click(window.LightboxOverlay.OpenExternalButton);
                Expect(runtime.ExternalOpens.Count == 1
                    && runtime.ExternalOpens[0].EndsWith(att1.File, StringComparison.OrdinalIgnoreCase),
                    "Open in default viewer calls TryOpenAttachmentExternal with validated path");

                // Left arrow key -> back to index 0; Right arrow key -> back to index 1
                Expect(RaisePreviewKey(window, Key.Left), "open Lightbox handles Left key");
                Expect(vm.LightboxIndex == 0, "Left arrow navigates to previous image");
                Expect(RaisePreviewKey(window, Key.Right), "open Lightbox handles Right key");
                Expect(vm.LightboxIndex == 1, "Right arrow navigates to next image");

                // Escape closes Lightbox and sets Source == null
                Expect(RaisePreviewKey(window, Key.Escape), "open Lightbox handles Escape key");
                Expect(!vm.IsLightboxOpen && window.LightboxOverlay.Visibility == Visibility.Collapsed
                    && window.LightboxOverlay.PreviewImage.Source == null,
                    "Escape closes Lightbox and nulls Image.Source");
                Expect(activities.Any(a => a.Action == "lightbox_closed" && a.Trigger == "keyboard"),
                    "lightbox_closed logged with keyboard trigger");
            }
            finally
            {
                window.CloseForShutdown();
                Pump();
            }
        }
    }

    /// <summary>5. Live replacement safety: replacing file re-binds cleanly; removing all attachments closes Lightbox with trigger == "report_updated".</summary>
    private static void LiveReplacementSafetyAndRemoval(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "live-replace");
        var reportId = "33333333333333333333333333333333";
        var v1 = CreateImageAttachment(mediaRoot, reportId, "plan", "2d", "Plan v1", "Level 1", 320, 240, asJpeg: false, Colors.DodgerBlue, hashTag: "aaaaaaaa");
        var v2 = CreateImageAttachment(mediaRoot, reportId, "plan", "2d", "Plan v2", "Level 1", 480, 360, asJpeg: false, Colors.OrangeRed, hashTag: "bbbbbbbb");

        var reportV1 = MakeMediaReport(reportId, "Live replace report", "See ![Plan](attachment:#0)", new[] { v1 });
        var activities = new List<ReportActivityEvent>();
        var runtime = new FakeReportsRuntime
        {
            Reports = new List<AgentReport> { reportV1 },
            ActiveDocument = DemoData.ActiveA,
            MediaRoot = mediaRoot
        };
        using (var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide, activities.Add))
        {
            var window = new ReportsWindow(vm, new RvtMcp.Plugin.ReportsWindowState(RvtMcp.Plugin.ReportsWindowMode.Wide), _ => { }, new FakeScreen());
            try
            {
                window.Show();
                Expect(WaitFor(() => !vm.IsLoading), "live-replace: initial load completed");
                vm.OpenLightbox(0, "user");
                Pump();
                Expect(WaitFor(() => !window.LightboxOverlay.HasPendingDecode && window.LightboxOverlay.PreviewImage.Source != null),
                    "v1 decoded in Lightbox");
                var firstBmp = window.LightboxOverlay.PreviewImage.Source as BitmapSource;
                Expect(firstBmp != null && firstBmp.PixelWidth == 320, "v1 width is 320");

                // Replace report with v2 (same report_id, same attachment id, new content-addressed file & UpdatedUtc)
                var reportV2 = MakeMediaReport(reportId, "Live replace report", "See ![Plan](attachment:#0)", new[] { v2 });
                reportV2.UpdatedUtc = DemoData.Local(0, 14, 59);
                runtime.Reports = new List<AgentReport> { reportV2 };
                runtime.RaiseReportsChanged();
                Expect(WaitFor(() => vm.LightboxAttachment?.File == v2.File),
                    "Lightbox stays open and re-binds to new content-addressed file");
                Expect(WaitFor(() => !window.LightboxOverlay.HasPendingDecode
                    && (window.LightboxOverlay.PreviewImage.Source as BitmapSource)?.PixelWidth == 480),
                    "v2 replacement image (480px) rendered cleanly without error");

                // Replace report removing the open attachment completely -> Lightbox closes with trigger == "report_updated"
                var reportV3 = MakeMediaReport(reportId, "Live replace report (no attachments)", "No images left.", new ReportAttachment[0]);
                reportV3.UpdatedUtc = DemoData.Local(0, 15, 0);
                runtime.Reports = new List<AgentReport> { reportV3 };
                runtime.RaiseReportsChanged();
                Expect(WaitFor(() => !vm.IsLightboxOpen && window.LightboxOverlay.Visibility == Visibility.Collapsed
                    && window.LightboxOverlay.PreviewImage.Source == null),
                    "removing open attachment closes Lightbox and nulls Image.Source");
                Expect(activities.Any(a => a.Action == "lightbox_closed" && a.Trigger == "report_updated"),
                    "removing open attachment logs lightbox_closed with trigger == 'report_updated'");
            }
            finally
            {
                window.CloseForShutdown();
                Pump();
            }
        }
    }

    /// <summary>6. Load-by-ID outside top 500 + M4 refresh of pinned report on RefreshAsync (update and deletion).</summary>
    private static void LoadByIdOutsideTop500AndPinnedRefresh(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "load-by-id");
        var oldId = "44444444444444444444444444444444";
        var oldAtt = CreateImageAttachment(mediaRoot, oldId, "old_shot", "diff", "Old diff shot", "Level 3", 300, 200, asJpeg: false, Colors.Teal);
        var oldReport = MakeMediaReport(oldId, "Archived report outside top 500", "Diff: ![Old diff](attachment:#0)", new[] { oldAtt }, DemoData.DocB());

        var recent = new List<AgentReport>
        {
            DemoData.Report("r01", "completed", "Recent report", DemoData.Local(0, 14, 0), DemoData.DocA(), body: "Recent.")
        };

        using (var s = new Scenario(DisplayMode.Wide, reports: recent))
        {
            s.Runtime.MediaRoot = mediaRoot;
            s.Runtime.OlderReportsById[oldId] = oldReport;
            s.Show();
            Expect(s.ViewModel.SelectedReport?.ReportId == "r01", "starts on recent report");

            s.ViewModel.ShowReport(oldId, attachmentId: "old_shot", openLightbox: true);
            Expect(WaitFor(() => s.ViewModel.SelectedReport?.ReportId == oldId && s.ViewModel.IsLightboxOpen),
                "ShowReport loaded report outside top 500 via LoadReportById and opened Lightbox");
            Expect(s.Runtime.LoadByIdCount >= 1, "LoadReportById was called");
            Expect(s.ViewModel.Filter == ReportFilter.All, "filter switched to All for other-model old report");
            Expect(s.ViewModel.LightboxAttachment?.Id == "old_shot", "Lightbox opened exact attachment_id");
            Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode && s.Window.LightboxOverlay.PreviewImage.Source != null),
                "old report attachment decoded in Lightbox");
            s.ViewModel.CloseLightbox("user");

            // M4: updating the pinned report on disk refreshes it on RefreshAsync
            var updatedOld = MakeMediaReport(oldId, "Archived report updated on disk", "Updated body.", new[] { oldAtt }, DemoData.DocB());
            updatedOld.UpdatedUtc = DemoData.Local(0, 14, 58);
            s.Runtime.OlderReportsById[oldId] = updatedOld;
            s.WaitForRefresh();
            Expect(s.ViewModel.SelectedReport?.Summary == "Archived report updated on disk",
                "M4: RefreshAsync re-queries LoadReportById and updates pinned report");

            // M4: deleting the pinned report on disk removes it on RefreshAsync
            s.Runtime.OlderReportsById.Remove(oldId);
            s.WaitForRefresh();
            Expect(s.ViewModel.Reports.All(r => r.ReportId != oldId),
                "M4: RefreshAsync clears pinned report once deleted on disk");
        }
    }

    /// <summary>B2: ShowReport(id, "a2", true) during in-flight refresh waits for disk reload and opens Lightbox on "a2"; attachment_id alone also opens Lightbox.</summary>
    private static void ShowReportInFlightRefreshAndAttachmentIdLightbox(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "show-inflight");
        var reportId = "45454545454545454545454545454545";
        var a1 = CreateImageAttachment(mediaRoot, reportId, "a1", "2d", "First shot", "Level 1", 320, 240, asJpeg: false, Colors.SteelBlue, hashTag: "1111aaaa");
        var a2 = CreateImageAttachment(mediaRoot, reportId, "a2", "3d", "Second shot", "{3D}", 360, 270, asJpeg: false, Colors.ForestGreen, hashTag: "2222bbbb");

        var initial = MakeMediaReport(reportId, "Report v1", "Body ![First](attachment:#0)", new[] { a1 });
        var updated = MakeMediaReport(reportId, "Report v2", "Body ![First](attachment:#0) ![Second](attachment:#1)", new[] { a1, a2 });
        updated.UpdatedUtc = DemoData.Local(0, 14, 59);

        using (var gate = new ManualResetEventSlim(true))
        using (var entered = new ManualResetEventSlim(false))
        using (var s = new Scenario(DisplayMode.Wide, reports: new List<AgentReport> { initial }))
        {
            s.Runtime.MediaRoot = mediaRoot;
            s.Show();
            Expect(s.ViewModel.SelectedReport?.ReportId == reportId, "v1 loaded");

            // Pause an in-flight refresh while updating the backing store to v2 (which adds attachment "a2")
            gate.Reset();
            s.Runtime.BeforeLoad = () =>
            {
                entered.Set();
                gate.Wait(TimeSpan.FromSeconds(5));
            };
            s.Runtime.Reports = new List<AgentReport> { updated };
            var refreshTask = s.ViewModel.RefreshAsync();
            Expect(entered.Wait(TimeSpan.FromSeconds(3)), "refresh entered LoadReports");

            // Call ShowReport(id, "a2", true) WHILE refresh is in flight!
            s.ViewModel.ShowReport(reportId, attachmentId: "a2", openLightbox: true);
            gate.Set();
            s.Runtime.BeforeLoad = null;

            Expect(WaitFor(() => refreshTask.IsCompleted && s.ViewModel.IsLightboxOpen && s.ViewModel.LightboxAttachment?.Id == "a2"),
                "B2: ShowReport(id, 'a2', true) during in-flight refresh opens Lightbox on 'a2' once refresh finishes");
            Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode && s.Window.LightboxOverlay.PreviewImage.Source != null),
                "B2: 'a2' decoded in Lightbox");

            // Close and verify passing attachment_id alone (openLightbox: false) also opens Lightbox (docs/agent-reports.md)
            s.ViewModel.CloseLightbox("user");
            Pump();
            Expect(!s.ViewModel.IsLightboxOpen, "Lightbox closed before attachment_id-only ShowReport");
            s.ViewModel.ShowReport(reportId, attachmentId: "a1", openLightbox: false);
            Pump();
            Expect(WaitFor(() => s.ViewModel.IsLightboxOpen && s.ViewModel.LightboxAttachment?.Id == "a1"),
                "B2: ShowReport(id, attachmentId: 'a1', openLightbox: false) opens Lightbox on 'a1'");
        }
    }

    /// <summary>7. 500-report list = 0 decodes until a report is actually selected.</summary>
    private static void FiveHundredReportZeroDecodeGate(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "zero-decode-500");
        var sampleReportId = "55555555555555555555555555555555";
        var sharedAtts = Enumerable.Range(0, 4)
            .Select(i => CreateImageAttachment(mediaRoot, sampleReportId, "img_" + i, "2d", "Image " + i, "Level 1", 200, 150, asJpeg: false, Colors.SlateBlue))
            .ToArray();

        var fiveHundred = new List<AgentReport>(500);
        for (var i = 0; i < 500; i++)
        {
            var id = i == 0 ? sampleReportId : (i + 1).ToString("x32");
            fiveHundred.Add(MakeMediaReport(id, "Report #" + i, "Body " + i,
                i == 0 ? sharedAtts : new[] { new ReportAttachment { Id = "a0", File = "a0-12345678.png", ThumbFile = "a0-12345678.thumb.jpg", Storage = "active", Kind = "2d", Caption = "Shot" } }));
        }

        ReportImageDecoder.ResetDecodedCountForTests();
        // Compact mode starts with no report selected -> loading 500 reports must perform ZERO decodes!
        using (var s = new Scenario(DisplayMode.Compact, reports: fiveHundred))
        {
            s.Runtime.MediaRoot = mediaRoot;
            s.Show();
            Pump();
            Expect(s.ViewModel.Reports.Count == 500, "all 500 reports loaded into feed");
            Expect(s.ViewModel.SelectedReport == null, "compact feed starts with no selected report");
            Expect(ReportImageDecoder.DecodedCount == 0,
                "loading 500 reports with attachment metadata decoded 0 images (got " + ReportImageDecoder.DecodedCount + ")");

            // Selecting 1 report with 4 images decodes ONLY those 4 images!
            s.Select(sampleReportId);
            var strip = s.Compact.OpenBody.Images;
            Expect(WaitFor(() => !strip.HasPendingDecodes && strip.TileImages.All(img => img.Source != null)),
                "selected report decoded its 4 thumbnails");
            Expect(ReportImageDecoder.DecodedCount == 4,
                "only the selected report's 4 images were decoded (got " + ReportImageDecoder.DecodedCount + ")");
        }
    }

    /// <summary>Explicit 12 MiB byte-cap LRU eviction (10 x 1024x512 -> EntryCount == 6, DecodedBytes <= 12 MiB, single > 12 MiB rejected) + ClearEpoch race guard.</summary>
    private static void BitmapCacheByteCapAndEpoch(string tempRoot)
    {
        var cache = new ReportBitmapCache();
        // Each 1024x512 BGRA32 bitmap = 2,097,152 bytes (2 MiB). 12 MiB cap fits exactly 6.
        for (var i = 0; i < 10; i++)
        {
            var bmp = CreateFrozenBitmap(1024, 512, Colors.CornflowerBlue);
            cache.Put($@"C:\synthetic\tile_{i}.png", 1000 + i, 50000 + i, 280, bmp);
        }

        Expect(cache.EntryCount == 6, "12 MiB byte cap retains exactly 6 of 10 2-MiB bitmaps, got " + cache.EntryCount);
        Expect(cache.DecodedBytes <= ReportBitmapCache.MaxDecodedBytes && cache.DecodedBytes == 6L * 1024 * 512 * 4,
            "DecodedBytes <= 12 MiB (got " + cache.DecodedBytes + ")");
        Expect(!cache.TryGet(@"C:\synthetic\tile_0.png", 1000, 50000, 280, out _), "oldest entry tile_0 evicted");
        Expect(cache.TryGet(@"C:\synthetic\tile_9.png", 1009, 50009, 280, out _), "newest entry tile_9 retained");

        // Single bitmap > 12 MiB (2048x2048 BGRA32 = 16 MiB) must be rejected without evicting existing entries
        var oversize = CreateFrozenBitmap(2048, 2048, Colors.DarkRed);
        cache.Put(@"C:\synthetic\oversize.png", 9999, 99999, 280, oversize);
        Expect(cache.EntryCount == 6 && !cache.TryGet(@"C:\synthetic\oversize.png", 9999, 99999, 280, out _),
            "single > 12 MiB bitmap is rejected by ReportBitmapCache");

        // B1 epoch guard: PutIfEpoch with stale epoch after Clear() must NOT insert
        var epochBeforeClear = cache.ClearEpoch;
        cache.Clear();
        Expect(cache.ClearEpoch > epochBeforeClear && cache.EntryCount == 0 && cache.DecodedBytes == 0,
            "Clear increments ClearEpoch and empties cache");
        var smallBmp = CreateFrozenBitmap(64, 64, Colors.LimeGreen);
        cache.PutIfEpoch(epochBeforeClear, new ReportBitmapCacheKey(@"C:\synthetic\stale.png", 1, 100, 280), smallBmp);
        Expect(cache.EntryCount == 0 && cache.DecodedBytes == 0,
            "PutIfEpoch rejects stale worker decode after Clear()");
        cache.PutIfEpoch(cache.ClearEpoch, new ReportBitmapCacheKey(@"C:\synthetic\fresh.png", 1, 100, 280), smallBmp);
        Expect(cache.EntryCount == 1, "PutIfEpoch accepts decode matching current ClearEpoch");
    }

    /// <summary>8 &amp; B1. Dual-bounded LRU (&lt;= 32 entries, &lt;= 12 MiB), survives mode switch, clears on hide, and stays empty across Compact hide + theme/language switches.</summary>
    private static void LruBudgetAndHideReleaseAndCompactHiddenSwitches(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "lru-hide");
        var reports = new List<AgentReport>();
        // Create 4 reports x 10 attachments = 40 distinct thumbnails (> 32 LRU max entries)
        for (var r = 0; r < 4; r++)
        {
            var rid = ("6666666666666666666666666666660" + r);
            var atts = new ReportAttachment[10];
            for (var i = 0; i < 10; i++)
            {
                atts[i] = CreateImageAttachment(mediaRoot, rid, "t" + i, "2d", "Tile " + r + "-" + i, "Level 1",
                    280, 200, asJpeg: true, Color.FromRgb((byte)(40 + r * 40), (byte)(60 + i * 15), 140));
            }
            reports.Add(MakeMediaReport(rid, "Batch " + r, "Images batch " + r, atts));
        }

        try
        {
            using (var s = new Scenario(DisplayMode.Wide, reports: reports))
            {
                s.Runtime.MediaRoot = mediaRoot;
                s.Show();

                foreach (var rep in reports)
                {
                    s.Select(rep.ReportId);
                    Expect(WaitFor(() => !s.Wide.Images.HasPendingDecodes && s.Wide.Images.TileImages.All(img => img.Source != null)),
                        "decoded 10 thumbnails for " + rep.ReportId);
                    Expect(s.Window.BitmapCache.EntryCount <= ReportBitmapCache.MaxEntries,
                        "LRU entry count <= 32, got " + s.Window.BitmapCache.EntryCount);
                    Expect(s.Window.BitmapCache.DecodedBytes <= ReportBitmapCache.MaxDecodedBytes,
                        "LRU decoded bytes <= 12 MiB, got " + s.Window.BitmapCache.DecodedBytes);
                }

                Expect(s.Window.BitmapCache.EntryCount == ReportBitmapCache.MaxEntries,
                    "LRU filled to cap 32 after 40 thumbnails, got " + s.Window.BitmapCache.EntryCount);

                // Cache survives Wide -> Compact -> Wide mode rebuilds
                var cachedBeforeSwitch = s.Window.BitmapCache.EntryCount;
                Click(s.Window.CompactButton);
                Expect(s.Window.BitmapCache.EntryCount == cachedBeforeSwitch, "LRU survives mode switch to Compact");
                Click(s.Window.WideButton);
                Expect(s.Window.BitmapCache.EntryCount == cachedBeforeSwitch, "LRU survives mode switch back to Wide");

                // Open Lightbox, then hide window (Close hides without disposing) -> LRU empty AND Lightbox/Strip sources nulled!
                s.ViewModel.OpenLightbox(0, "user");
                Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode && s.Window.LightboxOverlay.PreviewImage.Source != null),
                    "Lightbox loaded before hide");

                s.Window.Close(); // hides window
                Pump();
                Expect(!s.Window.IsVisible && !s.ViewModel.IsWindowVisible, "window hidden");
                Expect(!s.ViewModel.IsLightboxOpen, "hiding window closed Lightbox");
                Expect(s.Window.LightboxOverlay.PreviewImage.Source == null, "hiding window nulled Lightbox Image.Source");
                Expect(s.Window.BitmapCache.EntryCount == 0 && s.Window.BitmapCache.DecodedBytes == 0,
                    "hiding window cleared LRU cache (entries=" + s.Window.BitmapCache.EntryCount + ", bytes=" + s.Window.BitmapCache.DecodedBytes + ")");
                Expect(s.Wide.Images.TileImages.All(img => img.Source == null),
                    "hiding window cleared all strip tile Image.Source references");

                // Showing window again reloads thumbnails cleanly
                s.Window.Show();
                s.WaitForRefresh();
                Expect(WaitFor(() => !s.Wide.Images.HasPendingDecodes && s.Wide.Images.TileImages.All(img => img.Source != null)),
                    "showing window again restored thumbnails");

                // B1 regression: hide in Compact mode + theme & language switches + pending ShowReport while hidden
                // must keep BitmapCache.EntryCount == 0 and Lightbox closed until shown!
                Click(s.Window.CompactButton);
                Expect(WaitFor(() => s.Compact?.OpenBody != null && !s.Compact.OpenBody.Images.HasPendingDecodes
                    && s.Compact.OpenBody.Images.TileImages.All(img => img.Source != null)),
                    "compact tiles decoded before hide");

                s.Window.Close(); // hide in Compact mode
                Pump();
                Expect(!s.Window.IsVisible && s.Window.BitmapCache.EntryCount == 0 && !s.ViewModel.IsLightboxOpen,
                    "B1: hide in Compact cleared cache and closed Lightbox");

                // Theme switch while hidden
                s.Window.SetDarkTheme(true);
                Pump();
                Thread.Sleep(40);
                Pump();
                Expect(s.Window.BitmapCache.EntryCount == 0 && !s.ViewModel.IsLightboxOpen,
                    "B1: theme switch while hidden in Compact keeps BitmapCache empty and Lightbox closed");

                // Language switch while hidden
                L.SetLanguage("fr");
                Pump();
                Thread.Sleep(40);
                Pump();
                Expect(s.Window.BitmapCache.EntryCount == 0 && !s.ViewModel.IsLightboxOpen,
                    "B1: language switch while hidden in Compact keeps BitmapCache empty and Lightbox closed");

                // Pending ShowReport with openLightbox while hidden stays deferred until Show()
                s.ViewModel.ShowReport(reports[0].ReportId, attachmentId: "t0", openLightbox: true);
                Pump();
                Expect(!s.ViewModel.IsLightboxOpen && s.Window.BitmapCache.EntryCount == 0,
                    "B1: ShowReport while hidden does not open Lightbox or populate BitmapCache");

                // Show window again -> pending ShowReport applies, Lightbox opens, tiles load cleanly
                L.SetLanguage("en");
                s.Window.Show();
                s.WaitForRefresh();
                Expect(WaitFor(() => s.ViewModel.IsLightboxOpen && s.ViewModel.LightboxAttachment?.Id == "t0"),
                    "B1: showing window applies deferred ShowReport and opens Lightbox");
                Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode && s.Window.LightboxOverlay.PreviewImage.Source != null),
                    "B1: Lightbox decodes deferred attachment once shown");
                s.ViewModel.CloseLightbox("user");
                Expect(WaitFor(() => s.Compact?.OpenBody != null && !s.Compact.OpenBody.Images.HasPendingDecodes
                    && s.Compact.OpenBody.Images.TileImages.All(img => img.Source != null)),
                    "B1: Compact tiles reload cleanly after show");
            }
        }
        finally
        {
            L.SetLanguage("en");
            Pump();
        }
    }

    /// <summary>M1: Compact virtualized scroll unloading ReportImagesStrip mid-decode restores tiles when scrolled back into view.</summary>
    private static void CompactVirtualizedScrollRestoresTiles(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "compact-virt-scroll");
        var topId = "67676767676767676767676767676767";
        var atts = Enumerable.Range(0, 4)
            .Select(i => CreateImageAttachment(mediaRoot, topId, "v" + i, "2d", "Virt " + i, "Level 1", 240, 180, asJpeg: false, Colors.MediumSeaGreen))
            .ToArray();

        var list = new List<AgentReport>();
        for (var i = 0; i < 120; i++)
        {
            if (i == 10)
            {
                var media = MakeMediaReport(topId, "Report #10 with 4 images", "Media report body.", atts);
                media.CreatedUtc = ReportJson.FormatUtc(DemoData.Now.AddHours(-i));
                media.UpdatedUtc = media.CreatedUtc;
                list.Add(media);
            }
            else
            {
                list.Add(DemoData.Report("filler-" + i.ToString("000"), "completed", "Filler report " + i,
                    ReportJson.FormatUtc(DemoData.Now.AddHours(-i)), DemoData.DocA(), body: "Filler body " + i));
            }
        }

        using (var readGate = new ManualResetEventSlim(false))
        using (var readStarted = new ManualResetEventSlim(false))
        using (var s = new Scenario(DisplayMode.Compact, reports: list))
        {
            s.Runtime.MediaRoot = mediaRoot;
            s.Runtime.BeforeReadBytes = _ =>
            {
                readStarted.Set();
                readGate.Wait(TimeSpan.FromSeconds(5));
            };
            s.Show();
            s.Select(topId);

            var strip = s.Compact.OpenBody.Images;
            Expect(readStarted.Wait(TimeSpan.FromSeconds(3)), "M1: Compact tile decode started");
            Expect(strip.HasPendingDecodes, "M1: tile decodes are in progress before virtualized scroll");

            // Scroll down in real scroll steps so WPF's VirtualizingStackPanel cleans up off-screen containers (unloading card 10)
            var scroll = InnerScroll(s.Compact.Feed);
            for (var step = 1; step <= 6 && strip.IsLoaded; step++)
            {
                scroll.ScrollToVerticalOffset(step * 1000);
                s.Compact.Feed.UpdateLayout();
                Pump();
            }
            var realizedIds = string.Join(",", Visuals<ReportCard>(s.Compact).Select(c => (c.DataContext as ReportListItemViewModel)?.ReportId));
            Expect(WaitFor(() => !strip.IsLoaded, 500),
                $"M1: card 10 ReportImagesStrip was unloaded by virtualization (IsLoaded={strip.IsLoaded}, offset={scroll.VerticalOffset:0.#}/{scroll.ScrollableHeight:0.#}, realized=[{realizedIds}], focus={Keyboard.FocusedElement})");

            // Release worker gate while unloaded; tiles must stay blank because decode was cancelled on Unloaded
            s.Runtime.BeforeReadBytes = null;
            readGate.Set();
            Thread.Sleep(30);
            Pump();
            Expect(strip.TileImages.All(img => img.Source == null), "M1: cancelled tiles stayed blank while unloaded");

            // Scroll back to report #10 -> ReportCard reattaches CompactCardBody -> ReportImagesStrip.OnLoaded restores all tiles!
            s.Compact.Feed.ScrollIntoView(s.ViewModel.Reports[10]);
            s.Compact.Feed.UpdateLayout();
            Pump();
            Expect(WaitFor(() => strip.IsLoaded && !strip.HasPendingDecodes && strip.TileImages.All(img => img.Source != null)),
                "M1: Compact virtualized Unloaded -> Loaded restored all 4 thumbnails");
        }
    }

    /// <summary>9 &amp; M5 &amp; N4. Pruned active media and Expired temp media resolve off-thread and display localized fallbacks and reactive tooltips.</summary>
    private static void PrunedAndExpiredFallbacks(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "fallbacks");
        Directory.CreateDirectory(mediaRoot);
        var prunedReportId = "77777777777777777777777777777777";
        var expiredReportId = "88888888888888888888888888888888";

        // Pruned: active storage, report directory does NOT exist
        var prunedAtt = new ReportAttachment
        {
            Id = "pruned_shot", File = "pruned_shot-11112222.png", ThumbFile = "pruned_shot-11112222.thumb.jpg",
            Storage = ReportAttachmentStorage.Active, Kind = "2d", Caption = "Pruned plan"
        };
        // Expired: temp storage, file missing
        var expiredAtt = new ReportAttachment
        {
            Id = "expired_shot", File = null, ThumbFile = "expired_shot-33334444.thumb.jpg",
            Storage = ReportAttachmentStorage.Temp, Kind = "3d", Caption = "Rejected option preview"
        };

        var rPruned = MakeMediaReport(prunedReportId, "Pruned report", "See ![Pruned](attachment:#0)", new[] { prunedAtt });
        var rExpired = MakeMediaReport(expiredReportId, "Expired report", "See ![Expired](attachment:#0)", new[] { expiredAtt });

        using (var s = new Scenario(DisplayMode.Wide, reports: new List<AgentReport> { rPruned, rExpired }))
        {
            s.Runtime.MediaRoot = mediaRoot;
            s.Show();

            s.Select(prunedReportId);
            var tileStatus = Visuals<TextBlock>(s.Wide.Images).Single(t => Equals(t.Tag, "ReportImageTileStatus"));
            Expect(WaitFor(() => !s.Wide.Images.HasPendingDecodes && tileStatus.Visibility == Visibility.Visible),
                "pruned tile resolved asynchronously off UI thread");
            Expect(tileStatus.Text == L.T("reports.media.status.pruned"),
                "pruned tile displays '" + L.T("reports.media.status.pruned") + "', got '" + tileStatus.Text + "'");
            Expect((s.Wide.Images.Tiles[0].ToolTip as string)?.Contains(L.T("reports.media.status.prunedDetail")) == true,
                "pruned tile ToolTip binding updated reactively");
            var prunedLink = ReportsChecks.BodyLinks(s.Wide.Body).Single(l => Equals(l.Tag, "ReportAttachmentLink"));
            Expect((prunedLink.ToolTip as string)?.Contains(L.T("reports.media.status.prunedDetail")) == true,
                "pruned inline attachment hyperlink ToolTip binding updated reactively");

            Click(s.Wide.Images.Tiles[0]);
            Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode
                && s.Window.LightboxOverlay.StatusMessageText.Visibility == Visibility.Visible),
                "pruned Lightbox status visible");
            Expect(s.Window.LightboxOverlay.StatusMessageText.Text == L.T("reports.media.status.prunedDetail"),
                "pruned Lightbox displays '" + L.T("reports.media.status.prunedDetail") + "'");
            Expect(!s.Window.LightboxOverlay.OpenExternalButton.IsEnabled, "Open External disabled when pruned");
            s.ViewModel.CloseLightbox("user");

            s.Select(expiredReportId);
            var expiredTileStatus = Visuals<TextBlock>(s.Wide.Images).Single(t => Equals(t.Tag, "ReportImageTileStatus"));
            Expect(WaitFor(() => !s.Wide.Images.HasPendingDecodes && expiredTileStatus.Visibility == Visibility.Visible),
                "expired tile resolved asynchronously off UI thread");
            Expect(expiredTileStatus.Text == L.T("reports.media.status.expired"),
                "expired tile displays '" + L.T("reports.media.status.expired") + "', got '" + expiredTileStatus.Text + "'");
            Click(s.Wide.Images.Tiles[0]);
            Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode
                && s.Window.LightboxOverlay.StatusMessageText.Visibility == Visibility.Visible),
                "expired Lightbox status visible");
            Expect(s.Window.LightboxOverlay.StatusMessageText.Text == L.T("reports.media.status.expired"),
                "expired Lightbox displays '" + L.T("reports.media.status.expired") + "'");
        }
    }

    /// <summary>10. Tall vertical image (280x4000), Lightbox 4,194,304-pixel cap (3000x3000), and rejection of 280x8000 (> 4096 edge).</summary>
    private static void TallVerticalAndPixelCapAndOversizeEdgeRejection(string tempRoot)
    {
        var mediaRoot = Path.Combine(tempRoot, "tall-vertical");
        var reportId = "99999999999999999999999999999999";
        var dir = Path.Combine(mediaRoot, reportId);
        Directory.CreateDirectory(dir);

        var tallName = "tall_elev-abcdef01.png";
        var tallPath = Path.Combine(dir, tallName);
        WriteTestImage(tallPath, 280, 4000, asJpeg: false, Colors.DarkSlateGray);

        var largeSquareName = "large_sq-abcdef02.png";
        var largeSquarePath = Path.Combine(dir, largeSquareName);
        WriteTestImage(largeSquarePath, 3000, 3000, asJpeg: false, Colors.MidnightBlue);

        var oversizeEdgeName = "oversize-abcdef03.png";
        var oversizeEdgePath = Path.Combine(dir, oversizeEdgeName);
        WriteTestImage(oversizeEdgePath, 280, 8000, asJpeg: false, Colors.Maroon);

        // Omit thumb_file so thumbnail strip decodes directly from the full images
        var tallAtt = new ReportAttachment
        {
            Id = "tall_elev", File = tallName, ThumbFile = null, Storage = ReportAttachmentStorage.Active,
            Kind = "2d", Caption = "Tall tower elevation", MimeType = "image/png", Width = 280, Height = 4000
        };
        var largeSqAtt = new ReportAttachment
        {
            Id = "large_sq", File = largeSquareName, ThumbFile = null, Storage = ReportAttachmentStorage.Active,
            Kind = "3d", Caption = "3000x3000 render", MimeType = "image/png", Width = 3000, Height = 3000
        };
        var oversizeAtt = new ReportAttachment
        {
            Id = "oversize_edge", File = oversizeEdgeName, ThumbFile = null, Storage = ReportAttachmentStorage.Active,
            Kind = "2d", Caption = "Oversize 280x8000", MimeType = "image/png", Width = 280, Height = 8000
        };

        var report = MakeMediaReport(reportId, "Dimension cap tests", "![Tall](attachment:#0) ![Square](attachment:#1) ![Oversize](attachment:#2)",
            new[] { tallAtt, largeSqAtt, oversizeAtt });
        using (var s = new Scenario(DisplayMode.Wide, reports: new List<AgentReport> { report }))
        {
            s.Runtime.MediaRoot = mediaRoot;
            s.Show();
            Expect(WaitFor(() => !s.Wide.Images.HasPendingDecodes), "all 3 dimension-cap tiles finished decoding");

            // 1. Tall 280x4000: thumbnail <= 280px longest edge, Lightbox <= 2048px longest edge
            var thumbBmp = s.Wide.Images.TileImages[0].Source as BitmapSource;
            Expect(thumbBmp != null && thumbBmp.PixelHeight <= ReportImageDecoder.ThumbnailMaxEdgePx && thumbBmp.PixelWidth <= ReportImageDecoder.ThumbnailMaxEdgePx,
                $"tall thumbnail capped at <= 280px longest edge (got {thumbBmp?.PixelWidth}x{thumbBmp?.PixelHeight})");
            var thumbRawBytes = ReportBitmapCache.EstimateBytes(thumbBmp);
            Expect(thumbRawBytes < 256 * 1024, "tall thumbnail uses tiny decoded bytes (" + thumbRawBytes + " B vs 4.5 MiB uncapped)");

            Click(s.Wide.Images.Tiles[0]);
            Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode && s.Window.LightboxOverlay.PreviewImage.Source != null),
                "tall Lightbox decoded");
            var lbBmp = (BitmapSource)s.Window.LightboxOverlay.PreviewImage.Source;
            Expect(lbBmp.PixelHeight <= ReportImageDecoder.LightboxMaxEdgePx && lbBmp.PixelWidth <= ReportImageDecoder.LightboxMaxEdgePx,
                $"tall Lightbox capped at <= 2048px longest edge (got {lbBmp.PixelWidth}x{lbBmp.PixelHeight})");
            Expect((long)lbBmp.PixelWidth * lbBmp.PixelHeight <= ReportImageDecoder.LightboxMaxDecodedPixels,
                "tall Lightbox respects total pixel cap");

            // 2. 3000x3000: Lightbox decodes <= 4,194,304 total pixels (and <= 2048 edge)
            s.ViewModel.OpenLightbox(1, "user");
            Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode && s.Window.LightboxOverlay.PreviewImage.Source != null),
                "3000x3000 Lightbox decoded");
            var sqBmp = (BitmapSource)s.Window.LightboxOverlay.PreviewImage.Source;
            var sqPixels = (long)sqBmp.PixelWidth * sqBmp.PixelHeight;
            Expect(sqPixels > 0 && sqPixels <= ReportImageDecoder.LightboxMaxDecodedPixels,
                $"3000x3000 Lightbox decoded <= 4,194,304 pixels (got {sqBmp.PixelWidth}x{sqBmp.PixelHeight} = {sqPixels})");

            // 3. 280x8000 (> 4096 MaxEdgePixels): rejected by both strip and Lightbox!
            Expect(s.Wide.Images.TileImages[2].Source == null,
                "280x8000 image (> 4096 edge) rejected by strip decoder");
            s.ViewModel.OpenLightbox(2, "user");
            Expect(WaitFor(() => !s.Window.LightboxOverlay.HasPendingDecode
                && s.Window.LightboxOverlay.StatusMessageText.Visibility == Visibility.Visible),
                "280x8000 image (> 4096 edge) shows unavailable status in Lightbox");
            Expect(s.Window.LightboxOverlay.PreviewImage.Source == null,
                "280x8000 image (> 4096 edge) rejected by Lightbox decoder");
        }
    }

    private static BitmapSource CreateFrozenBitmap(int width, int height, Color color)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static ReportAttachment CreateImageAttachment(
        string mediaRoot,
        string reportId,
        string id,
        string kind,
        string caption,
        string viewName,
        int width,
        int height,
        bool asJpeg,
        Color color,
        string hashTag = "1234abcd")
    {
        var dir = Path.Combine(mediaRoot, reportId);
        Directory.CreateDirectory(dir);
        var ext = asJpeg ? "jpg" : "png";
        var file = id + "-" + hashTag + "." + ext;
        var thumbFile = id + "-" + hashTag + ".thumb.jpg";
        WriteTestImage(Path.Combine(dir, file), width, height, asJpeg, color);
        var thumbW = width >= height ? Math.Min(width, 280) : Math.Max(1, (int)Math.Round(width * 280.0 / Math.Max(1, height)));
        var thumbH = height > width ? Math.Min(height, 280) : Math.Max(1, (int)Math.Round(height * 280.0 / Math.Max(1, width)));
        WriteTestImage(Path.Combine(dir, thumbFile), thumbW, thumbH, asJpeg: true, color);

        return new ReportAttachment
        {
            Id = id,
            File = file,
            ThumbFile = thumbFile,
            Storage = ReportAttachmentStorage.Active,
            Kind = kind,
            Caption = caption,
            MimeType = asJpeg ? "image/jpeg" : "image/png",
            Width = width,
            Height = height,
            ViewName = viewName
        };
    }

    private static void WriteTestImage(string path, int width, int height, bool asJpeg, Color color)
    {
        var bitmap = CreateFrozenBitmap(width, height, color);

        BitmapEncoder encoder = asJpeg ? (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 75 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            encoder.Save(fs);
    }

    private static AgentReport MakeMediaReport(string id, string summary, string body, ReportAttachment[] attachments, ReportDocument doc = null)
    {
        var report = DemoData.Report(id, "completed", summary, DemoData.Local(0, 14, 15), doc ?? DemoData.DocA(),
            body: body, changes: new ReportChanges { Complete = true });
        report.Attachments = attachments.ToList();
        return report;
    }

    private static bool RaisePreviewKey(Window window, Key key)
    {
        var source = PresentationSource.FromVisual(window);
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent
        };
        window.RaiseEvent(args);
        Pump();
        return args.Handled;
    }

    /// <summary>M8. Real GDI+ ReportThumbnailEncoder tests: 1x1, 8bpp indexed, RGBA white-flatten, tall 280x4000, high-entropy &lt;= 32 KiB, oversize &amp; corrupt rejection.</summary>
    private static void ThumbnailEncoderRealGdiChecks()
    {
        byte[] SavePng(System.Drawing.Bitmap bmp)
        {
            using (bmp)
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return ms.ToArray();
            }
        }

        // 1. 1x1 PNG (no upscale)
        var b1 = new System.Drawing.Bitmap(1, 1);
        b1.SetPixel(0, 0, System.Drawing.Color.Red);
        var r1 = RvtMcp.Plugin.Reports.Revit.ReportThumbnailEncoder.Encode(SavePng(b1));
        Expect(r1.Width == 1 && r1.Height == 1 && r1.Bytes.Length <= ReportAttachmentLimits.MaxThumbBytes, "M8: 1x1 thumb");
        Expect(r1.Bytes[0] == 0xFF && r1.Bytes[1] == 0xD8 && r1.Bytes[2] == 0xFF, "M8: 1x1 thumb is JPEG");

        // 2. 8bpp indexed PNG
        var b2 = new System.Drawing.Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format8bppIndexed);
        var r2 = RvtMcp.Plugin.Reports.Revit.ReportThumbnailEncoder.Encode(SavePng(b2));
        Expect(r2.Width == 64 && r2.Height == 64 && r2.Bytes.Length <= ReportAttachmentLimits.MaxThumbBytes, "M8: 8bpp indexed thumb");

        // 3. RGBA transparent alpha flattened onto white
        var b3 = new System.Drawing.Bitmap(80, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g3 = System.Drawing.Graphics.FromImage(b3)) g3.Clear(System.Drawing.Color.FromArgb(0, 0, 0, 0));
        var r3 = RvtMcp.Plugin.Reports.Revit.ReportThumbnailEncoder.Encode(SavePng(b3));
        using (var chkMs = new MemoryStream(r3.Bytes, writable: false))
        using (var chkBmp = new System.Drawing.Bitmap(chkMs))
        {
            var px = chkBmp.GetPixel(40, 40);
            Expect(px.R >= 250 && px.G >= 250 && px.B >= 250, $"M8: RGBA alpha flattened to white (got {px.R},{px.G},{px.B})");
        }

        // 4. Tall 280x4000 PNG -> longest edge capped at 320 px
        var b4 = new System.Drawing.Bitmap(280, 4000);
        var r4 = RvtMcp.Plugin.Reports.Revit.ReportThumbnailEncoder.Encode(SavePng(b4));
        Expect(Math.Max(r4.Width, r4.Height) == 320 && r4.Width <= 32 && r4.Bytes.Length <= ReportAttachmentLimits.MaxThumbBytes,
            $"M8: tall 280x4000 capped to 320px longest edge (got {r4.Width}x{r4.Height}, {r4.Bytes.Length}B)");

        // 5. High-entropy 1024x1024 noise forcing quality/size stepdown <= 32 KiB
        var b5 = new System.Drawing.Bitmap(1024, 1024, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        var rect = new System.Drawing.Rectangle(0, 0, 1024, 1024);
        var bd = b5.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly, b5.PixelFormat);
        var noise = new byte[1024 * 1024 * 3];
        new Random(42).NextBytes(noise);
        System.Runtime.InteropServices.Marshal.Copy(noise, 0, bd.Scan0, noise.Length);
        b5.UnlockBits(bd);
        var r5 = RvtMcp.Plugin.Reports.Revit.ReportThumbnailEncoder.Encode(SavePng(b5));
        Expect(r5.Bytes.Length <= ReportAttachmentLimits.MaxThumbBytes && Math.Max(r5.Width, r5.Height) <= 320,
            $"M8: high-entropy noise compressed <= 32 KiB (got {r5.Width}x{r5.Height}, {r5.Bytes.Length}B)");

        // 6. Oversized > 4096 edge rejected cleanly
        var b6 = new System.Drawing.Bitmap(4100, 16);
        var oversizeThrew = false;
        try { RvtMcp.Plugin.Reports.Revit.ReportThumbnailEncoder.Encode(SavePng(b6)); } catch (InvalidOperationException) { oversizeThrew = true; }
        Expect(oversizeThrew, "M8: >4096px image rejected by ReportThumbnailEncoder");

        // 7. Corrupt PNG body rejected cleanly
        var corrupt = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 10, 0, 0, 0, 10, 8, 2, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF };
        var corruptThrew = false;
        try { RvtMcp.Plugin.Reports.Revit.ReportThumbnailEncoder.Encode(corrupt); } catch { corruptThrew = true; }
        Expect(corruptThrew, "M8: corrupt PNG body rejected by ReportThumbnailEncoder");
    }
}
