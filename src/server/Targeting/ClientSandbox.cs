#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Bimwright.Targeting;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    /// <summary>Result of the client-sandbox check (family contract FC-TGT-07).</summary>
    internal sealed class ClientSandboxResult
    {
        internal ClientSandboxResult(bool detected, string? kind, IReadOnlyList<string> evidence)
        {
            Detected = detected;
            Kind = kind;
            Evidence = evidence;
        }

        internal bool Detected { get; }
        internal string? Kind { get; }
        internal IReadOnlyList<string> Evidence { get; }

        internal static readonly ClientSandboxResult NotDetected =
            new ClientSandboxResult(false, null, Array.Empty<string>());
    }

    /// <summary>
    /// Detects that this server runs inside the MCP client's Windows sandbox (FC-TGT-07).
    /// <list type="bullet">
    /// <item>AppContainer: per-user data is redirected under <c>…\Packages\&lt;package&gt;\AC</c> and the
    /// process cannot read Revit's descriptors or reach it, so discovery would silently find nothing.</item>
    /// <item>Low integrity (&lt; Medium RID <c>0x2000</c>): discovery and 2022–2024 TCP still work, but
    /// Windows blocks connecting to 2025–2027 Named Pipes with <c>UnauthorizedAccessException</c>. Only that
    /// pipe access denial is reported as <c>CLIENT_SANDBOXED</c>.</item>
    /// </list>
    /// </summary>
    internal static class ClientSandbox
    {
        internal const string KindAppContainer = "appcontainer";
        internal const string KindLowIntegrity = "low_integrity";
        internal const string EvidenceToken = "token_is_appcontainer";
        internal const string EvidencePath = "local_app_data_under_packages_ac";
        internal const string EvidenceLowIntegrity = "token_integrity_low";
        internal const uint MediumIntegrityRid = 0x2000;

        // "\Packages\<one segment>\AC" followed by a separator or the end of the path.
        private static readonly Regex PackagesAc = new Regex(@"\\Packages\\[^\\]+\\AC(?:\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Lazy<ClientSandboxResult> Probed = new Lazy<ClientSandboxResult>(() =>
        {
            string? localAppData;
            try { localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
            catch { localAppData = null; }
            return Classify(TokenIsAppContainer(), localAppData);
        });

        private static readonly Lazy<uint?> ProbedIntegrityRid = new Lazy<uint?>(TokenIntegrityLevel);

        internal static readonly ClientSandboxResult LowIntegrityResult =
            new ClientSandboxResult(true, KindLowIntegrity, new[] { EvidenceLowIntegrity });

        /// <summary>Test seam: when set, replaces the real (P/Invoke) AppContainer result. null restores it.</summary>
        internal static ClientSandboxResult? OverrideForTests;

        /// <summary>Test seam: when set, replaces the real (P/Invoke) integrity RID. null restores it.</summary>
        internal static uint? IntegrityRidOverrideForTests;

        /// <summary>AppContainer sandbox status, evaluated once per process, lazily.</summary>
        internal static ClientSandboxResult Current => OverrideForTests ?? Probed.Value;

        /// <summary>Windows mandatory integrity RID of the current process token, or null if unknown.</summary>
        internal static uint? CurrentIntegrityRid => IntegrityRidOverrideForTests ?? ProbedIntegrityRid.Value;

        /// <summary>Pure classifier: either signal on its own is evidence of an AppContainer.</summary>
        internal static ClientSandboxResult Classify(bool? tokenIsAppContainer, string? resolvedLocalAppData)
        {
            var evidence = new List<string>();
            if (tokenIsAppContainer == true) evidence.Add(EvidenceToken);
            if (IsUnderPackagesAc(resolvedLocalAppData)) evidence.Add(EvidencePath);
            return evidence.Count == 0
                ? ClientSandboxResult.NotDetected
                : new ClientSandboxResult(true, KindAppContainer, evidence);
        }

        /// <summary>Pure check: true when the process runs below Windows Medium mandatory integrity (&lt; 0x2000).</summary>
        internal static bool IsLowIntegrity(uint? integrityRid) =>
            integrityRid.HasValue && integrityRid.Value < MediumIntegrityRid;

        /// <summary>
        /// Pure classifier for Named Pipe <see cref="UnauthorizedAccessException"/>: AppContainer takes precedence,
        /// otherwise Low integrity explains the OS block; Medium/High returns <see cref="ClientSandboxResult.NotDetected"/>.
        /// </summary>
        internal static ClientSandboxResult ClassifyPipeAccessDenied(ClientSandboxResult appContainer, uint? integrityRid)
        {
            if (appContainer != null && appContainer.Detected) return appContainer;
            return IsLowIntegrity(integrityRid) ? LowIntegrityResult : ClientSandboxResult.NotDetected;
        }

        /// <summary>Whether a Named Pipe access denial on this process is caused by the client's sandbox.</summary>
        internal static ClientSandboxResult ForPipeAccessDenied() =>
            ClassifyPipeAccessDenied(Current, CurrentIntegrityRid);

        internal static bool IsUnderPackagesAc(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return PackagesAc.IsMatch(path!.Trim().Replace('/', '\\'));
        }

        /// <summary>TokenIsAppContainer of the current process token; null off Windows or on any failure.</summary>
        internal static bool? TokenIsAppContainer()
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token)) return null;
                try
                {
                    return GetTokenInformation(token, TokenInformationIsAppContainer, out int value, sizeof(int), out _)
                        ? value != 0
                        : null;
                }
                finally { CloseHandle(token); }
            }
            catch { return null; }
        }

        /// <summary>Mandatory integrity RID of the current process token (e.g. 0x1000 Low, 0x2000 Medium); null off Windows or on failure.</summary>
        internal static uint? TokenIntegrityLevel()
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token)) return null;
                try
                {
                    GetTokenInformation(token, TokenInformationIntegrityLevel, IntPtr.Zero, 0, out int length);
                    if (length <= 0) return null;
                    var buffer = Marshal.AllocHGlobal(length);
                    try
                    {
                        if (!GetTokenInformation(token, TokenInformationIntegrityLevel, buffer, length, out _))
                            return null;
                        // TOKEN_MANDATORY_LABEL begins with SID_AND_ATTRIBUTES.Sid (pointer-sized).
                        var sid = Marshal.ReadIntPtr(buffer);
                        if (sid == IntPtr.Zero) return null;
                        var countPtr = GetSidSubAuthorityCount(sid);
                        if (countPtr == IntPtr.Zero) return null;
                        var count = Marshal.ReadByte(countPtr);
                        if (count == 0) return null;
                        var ridPtr = GetSidSubAuthority(sid, (uint)(count - 1));
                        if (ridPtr == IntPtr.Zero) return null;
                        return unchecked((uint)Marshal.ReadInt32(ridPtr));
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                finally { CloseHandle(token); }
            }
            catch { return null; }
        }

        private const uint TokenQuery = 0x0008;
        private const int TokenInformationIntegrityLevel = 25;
        private const int TokenInformationIsAppContainer = 29;

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
            out int tokenInformation, int tokenInformationLength, out int returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
            IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint subAuthority);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    /// <summary>The CLIENT_SANDBOXED response pieces, shared by every path that reports it (FC-TGT-07).</summary>
    internal static class ClientSandboxGuidance
    {
        internal const string Code = "CLIENT_SANDBOXED";

        internal const string NextStep =
            "rvt-mcp is running inside your MCP client's sandbox (a Windows AppContainer), so it cannot see or reach Revit on this computer. " +
            "The command was not sent. The sandbox is how your client protects your computer by limiting what agent tools can access; " +
            "Revit and rvt-mcp are working normally. To use rvt-mcp, a person must choose to let this one MCP server run outside the sandbox " +
            "in the client's settings: prefer a per-server sandbox exception; otherwise use a client permission mode that runs local MCP servers unsandboxed. " +
            "Do not loosen file or folder permissions to work around it. Agents: report this to the user and do not try to bypass the sandbox.";

        internal const string LowIntegrityNextStep =
            "rvt-mcp is running inside your MCP client's sandbox (a Windows low-integrity process), so Windows blocked it from connecting to Revit's Named Pipe. " +
            "The command was not sent. The sandbox is how your client protects your computer by limiting what agent tools can access; " +
            "Revit and rvt-mcp are working normally. To use rvt-mcp, a person must choose to let this one MCP server run outside the sandbox " +
            "in the client's settings: prefer a per-server sandbox exception; otherwise use a client permission mode that runs local MCP servers unsandboxed. " +
            "Do not loosen pipe, file, or folder permissions to work around it. Agents: report this to the user and do not try to bypass the sandbox.";

        internal const string Message = Code + ": " + NextStep;
        internal const string LowIntegrityMessage = Code + ": " + LowIntegrityNextStep;

        internal static string NextStepFor(ClientSandboxResult? result) =>
            result != null && string.Equals(result.Kind, ClientSandbox.KindAppContainer, StringComparison.Ordinal)
                ? NextStep
                : LowIntegrityNextStep;

        internal static string MessageFor(ClientSandboxResult? result) =>
            Code + ": " + NextStepFor(result);

        internal static JObject SandboxJson(ClientSandboxResult result) => new JObject
        {
            ["detected"] = result.Detected,
            ["kind"] = result.Kind,
            ["evidence"] = new JArray(result.Evidence),
            ["data_dir"] = AuthToken.DiscoveryDir()
        };

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TargetPayload, object> DecisionCache = new();
        private static readonly object Replaced = new();
        private static readonly object Kept = new();

        /// <summary>True when a NO_TARGET payload must be reported as CLIENT_SANDBOXED: sandboxed and nothing live discovered.</summary>
        internal static bool Replaces(TargetPayload payload, bool? discoveryEmpty = null)
        {
            if (payload == null || payload.Code != TargetCode.NoTarget || payload.Candidates.Count > 0
                || !ClientSandbox.Current.Detected)
                return false;
            if (DecisionCache.TryGetValue(payload, out var cached))
                return ReferenceEquals(cached, Replaced);
            bool replace;
            if (discoveryEmpty.HasValue)
            {
                replace = discoveryEmpty.Value;
            }
            else
            {
                try { replace = RevitTargetBinding.ScanNoTitles().Live.Count == 0; }
                catch { replace = false; } // leave the original payload when discovery cannot be re-checked
            }
            DecisionCache.AddOrUpdate(payload, replace ? Replaced : Kept);
            return replace;
        }
    }
}
