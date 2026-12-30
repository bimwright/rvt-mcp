// Usage:
//   stdio:  RvtMcp.Server.exe  — spawned by an MCP client (Claude Code, Cursor, Codex, LM Studio, …)
using System;
using System.Linq;
using System.Threading.Tasks;
using RvtMcp.Plugin;

namespace RvtMcp.Server
{
    partial class Program
    {
        static async Task Main(string[] args)
        {
            if (args.Any(a => a == "--help" || a == "-h"))
            {
                PrintHelp();
                return;
            }

            if (TryGetRemovedHttpTransportError(args, out var httpError))
            {
                Console.Error.WriteLine(httpError);
                Environment.Exit(1);
                return;
            }

            // A9 3-layer config precedence (JSON < env < CLI). A3 toolsets gating uses RvtMcpConfig.
            if (!LegacyDataMigration.TryMigrateOnce(Console.Error.WriteLine))
            { Environment.ExitCode = 1; return; }
            DiagnosticLog.MaintainLegacyLogs("server");
            AuthToken.CleanupLegacyDiscoveryFiles();
            var config = RvtMcpConfig.Load(args);
            if (config.IsConfigCorrupt)
                Console.Error.WriteLine("[RvtMcp] " + config.ConfigLoadError + " Starting in fail-closed read-only mode.");
            config.ValidateResponseLimits();
            ServerState.Config = config;
            ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(
                ToolsetFilter.Resolve(config), config);
            if (!string.IsNullOrWhiteSpace(config.Target))
            {
                if (!TryResolveTargetSelector(config.Target.Trim(), out var selector, out var targetError))
                {
                    Console.Error.WriteLine(
                        "[RvtMcp] Invalid --target value '" + config.Target + "'. " + targetError);
                    Environment.Exit(1);
                    return;
                }
                RevitTargetBinding.Initialize(selector);
            }

            InitializeRuntime(config);

            await RunStdio(config);
        }

        internal static bool TryGetRemovedHttpTransportError(string[] args, out string error)
        {
            if (args != null && args.Any(a =>
                string.Equals(a, "--http", StringComparison.OrdinalIgnoreCase)
                || (a != null && a.StartsWith("--http=", StringComparison.OrdinalIgnoreCase))))
            {
                error = "[RvtMcp] The --http transport has been removed. rvt-mcp runs over stdio only; configure your MCP client for stdio (or wrap it with an external stdio-to-HTTP proxy such as mcpo if you need an HTTP endpoint).";
                return true;
            }

            error = null;
            return false;
        }
    }
}
