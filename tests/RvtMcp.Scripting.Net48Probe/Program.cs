using System;
using System.IO;
using System.Reflection;
using RvtMcp.Plugin;

// Usage: probe <roslyn|sqlite> <baseline|resolver>.
// Exits 0 on success, 1 with the full exception chain on failure.
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 2) { Console.WriteLine("usage: probe <roslyn|sqlite> <baseline|resolver>"); return 2; }
        var scenario = args[0];
        var mode = args[1];
        var engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine");
        if (mode == "resolver") PrivateDependencyResolver.Register(engine);
        try
        {
            var entry = Assembly.LoadFrom(Path.Combine(engine, "RvtMcp.Scripting.Net48Payload.dll"))
                .GetType("RvtMcp.Scripting.Net48Payload.ProbeEntry", true);
            if (scenario == "roslyn")
            {
                var errors = (int)entry.GetMethod("CompileCode").Invoke(null, new object[] { "public class C { public int M() => 1; }" });
                Console.WriteLine("roslyn_errors=" + errors);
            }
            else if (scenario == "sqlite")
            {
                var version = (string)entry.GetMethod("QuerySqliteVersion").Invoke(null, null);
                Console.WriteLine("sqlite_version=" + version);
            }
            else { Console.WriteLine("unknown scenario: " + scenario); return 2; }
            return 0;
        }
        catch (Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
                Console.WriteLine(e.GetType().Name + ": " + e.Message);
            return 1;
        }
    }
}
