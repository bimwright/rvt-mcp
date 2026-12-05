using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests;

public sealed class RemovedHttpTransportTests
{
    [Theory]
    [InlineData("--http")]
    [InlineData("--http", "8200")]
    [InlineData("--http=8200")]
    [InlineData("--HTTP", "8200")]
    [InlineData("--toolsets", "all", "--http", "8200")]
    public void TryGetRemovedHttpTransportError_RejectsHttpFlag(params string[] args)
    {
        var rejected = Program.TryGetRemovedHttpTransportError(args, out var error);

        Assert.True(rejected);
        Assert.NotNull(error);
        Assert.Contains("--http", error, StringComparison.Ordinal);
        Assert.Contains("stdio", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData]
    [InlineData("--toolsets", "all")]
    [InlineData("--read-only", "--target", "2026")]
    public void TryGetRemovedHttpTransportError_AllowsStdioArgs(params string[] args)
    {
        var rejected = Program.TryGetRemovedHttpTransportError(args, out var error);

        Assert.False(rejected);
        Assert.Null(error);
    }

    [Fact]
    public void PrintHelp_DoesNotAdvertiseHttpTransport()
    {
        var originalOut = Console.Out;
        using var sw = new StringWriter();
        try
        {
            Console.SetOut(sw);
            var method = typeof(Program).GetMethod("PrintHelp", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method);
            method!.Invoke(null, null);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        var output = sw.ToString();
        Assert.DoesNotContain("--http", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HTTP SSE", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("stdio", output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ServerProcess_WithHttpFlag_ExitsNonZeroWithMigrationGuidance()
    {
        var serverDll = typeof(Program).Assembly.Location;
        Assert.True(File.Exists(serverDll), $"Expected server assembly at {serverDll}");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"\"{serverDll}\" --http 8200",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            }
        };

        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(15_000), "Server process did not exit promptly on --http.");

        Assert.Equal(1, process.ExitCode);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("--http", stderr, StringComparison.Ordinal);
        Assert.Contains("stdio", stderr, StringComparison.OrdinalIgnoreCase);
    }
}
