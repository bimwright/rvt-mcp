using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    // Revit 2022-2024 (net48): System.Memory 4.0.1.2 asks for System.Runtime.CompilerServices.Unsafe 4.0.4.1
    // while the add-in ships 6.0.0.0, and Microsoft.Data.Sqlite / SQLitePCLRaw ask for System.Memory 4.0.1.1
    // while the add-in ships 4.0.1.2. Without a resolver, both Roslyn and SQLite fail unless Revit's app base
    // happens to ship those exact versions (Revit 2024 does; Revit 2022 and 2023 do not).
    public sealed class Net48PrivateDependencyTests
    {
        private const string UnsafeToken = "b03f5f7f11d50a3a";
        private const string MemoryToken = "cc7b13ffcd2ddd51";

        [Fact]
        public async Task Net48_roslyn_without_the_resolver_fails_with_PerTypeValues()
        {
            // Guards the probe itself: if this passes without the resolver, the probe no longer reproduces Revit 2022/2023.
            var (exitCode, output) = await RunProbe("roslyn", "baseline");
            Assert.True(exitCode == 1, output);
            Assert.Contains("PerTypeValues`1", output);
            Assert.Contains("System.Runtime.CompilerServices.Unsafe, Version=4.0.4.1", output);
        }

        [Fact]
        public async Task Net48_roslyn_with_the_resolver_parses_and_compiles()
        {
            var (exitCode, output) = await RunProbe("roslyn", "resolver");
            Assert.True(exitCode == 0, output);
            Assert.Contains("roslyn_errors=0", output);
        }

        [Fact]
        public async Task Net48_sqlite_without_the_resolver_fails_with_System_Memory_4_0_1_1()
        {
            // Guards the SQLite probe: Microsoft.Data.Sqlite / SQLitePCLRaw ask for System.Memory 4.0.1.1.
            var (exitCode, output) = await RunProbe("sqlite", "baseline");
            Assert.True(exitCode == 1, output);
            Assert.Contains("System.Memory, Version=4.0.1.1", output);
        }

        [Fact]
        public async Task Net48_sqlite_with_the_resolver_opens_and_queries()
        {
            var (exitCode, output) = await RunProbe("sqlite", "resolver");
            Assert.True(exitCode == 0, output);
            Assert.Contains("sqlite_version=", output);
        }

        [Fact]
        public void Resolver_serves_a_newer_copy_of_a_listed_dependency()
        {
            using var dir = new TempDir("System.Runtime.CompilerServices.Unsafe", "System.Memory");
            var unsafePath = PrivateDependencyResolver.FindCopy(dir.Path,
                Request("System.Runtime.CompilerServices.Unsafe", "4.0.4.1", UnsafeToken),
                _ => Copy("System.Runtime.CompilerServices.Unsafe", "6.0.0.0", UnsafeToken));
            Assert.Equal(Path.Combine(dir.Path, "System.Runtime.CompilerServices.Unsafe.dll"), unsafePath);

            var memoryPath = PrivateDependencyResolver.FindCopy(dir.Path,
                Request("System.Memory", "4.0.1.1", MemoryToken),
                _ => Copy("System.Memory", "4.0.1.2", MemoryToken));
            Assert.Equal(Path.Combine(dir.Path, "System.Memory.dll"), memoryPath);
        }

        [Fact]
        public void Resolver_refuses_an_older_copy()
        {
            using var dir = new TempDir("System.Memory");
            Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path,
                Request("System.Memory", "4.0.2.0", MemoryToken),
                _ => Copy("System.Memory", "4.0.1.2", MemoryToken)));
        }

        [Fact]
        public void Resolver_refuses_a_copy_with_another_public_key_token()
        {
            using var dir = new TempDir("System.Memory");
            var other = Copy("System.Memory", "4.0.1.2", MemoryToken);
            other.SetPublicKeyToken(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path,
                Request("System.Memory", "4.0.1.1", MemoryToken), _ => other));
        }

        [Fact]
        public void Resolver_ignores_assemblies_outside_the_private_dependency_set()
        {
            using var dir = new TempDir("Newtonsoft.Json");
            Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path,
                "Newtonsoft.Json, Version=12.0.0.0, Culture=neutral, PublicKeyToken=30ad4fe6b2a6aeed",
                _ => throw new InvalidOperationException("must not read a file outside the set")));
        }

        [Fact]
        public void Resolver_returns_null_when_the_addin_has_no_copy()
        {
            using var dir = new TempDir();
            Assert.Null(PrivateDependencyResolver.FindCopy(dir.Path,
                Request("System.Buffers", "4.0.3.0", MemoryToken),
                _ => throw new InvalidOperationException("must not read a missing file")));
        }

        private static string Request(string name, string version, string token) =>
            $"{name}, Version={version}, Culture=neutral, PublicKeyToken={token}";

        private static AssemblyName Copy(string name, string version, string token) =>
            new AssemblyName(Request(name, version, token));

        private static async Task<(int ExitCode, string Output)> RunProbe(string scenario, string mode)
        {
            var probe = Path.Combine(AppContext.BaseDirectory, "script-probe-net48", "RvtMcp.Scripting.Net48Probe.exe");
            using var process = Process.Start(new ProcessStartInfo(probe)
            {
                ArgumentList = { scenario, mode },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await stdout + await stderr);
        }

        private sealed class TempDir : IDisposable
        {
            public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rvtmcp-deps-" + Guid.NewGuid().ToString("N"));

            public TempDir(params string[] assemblies)
            {
                Directory.CreateDirectory(Path);
                foreach (var name in assemblies) File.WriteAllText(System.IO.Path.Combine(Path, name + ".dll"), "");
            }

            public void Dispose() => Directory.Delete(Path, true);
        }
    }
}
