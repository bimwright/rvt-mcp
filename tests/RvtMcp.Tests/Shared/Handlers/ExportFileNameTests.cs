using System;
using System.IO;
using RvtMcp.Plugin.Handlers;
using Xunit;

namespace RvtMcp.Tests;

// Live Revit 2027 (2026-12-10): export_image with outputPath ...\sweep-3d.png wrote
// "sweep-3d - 3D View - MCP Sweep 3D.png"; the requested file name was not kept.
public class ExportFileNameTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rvtmcp-image-" + Guid.NewGuid().ToString("N"));

    public ExportFileNameTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private string Produced(string content = "image")
    {
        var path = Path.Combine(_dir, "view - 3D View - Site.png");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Revit_file_name_is_moved_to_the_requested_path()
    {
        var produced = Produced();
        var requested = Path.Combine(_dir, "view.png");

        var final = ExportFileName.MoveToRequested(produced, requested, out var warning);

        Assert.Equal(requested, final);
        Assert.Null(warning);
        Assert.True(File.Exists(requested));
        Assert.False(File.Exists(produced));
    }

    [Fact]
    public void An_existing_file_at_the_requested_path_is_replaced()
    {
        var produced = Produced("new");
        var requested = Path.Combine(_dir, "view.png");
        File.WriteAllText(requested, "old");

        ExportFileName.MoveToRequested(produced, requested, out var warning);

        Assert.Null(warning);
        Assert.Equal("new", File.ReadAllText(requested));
    }

    [Fact]
    public void A_locked_target_keeps_the_Revit_file_and_says_why()
    {
        var produced = Produced();
        var requested = Path.Combine(_dir, "view.png");
        File.WriteAllText(requested, "old");

        using (new FileStream(requested, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var final = ExportFileName.MoveToRequested(produced, requested, out var warning);

            Assert.Equal(produced, final);
            Assert.StartsWith("Revit wrote the image as 'view - 3D View - Site.png'; it could not be renamed", warning);
        }
        Assert.True(File.Exists(produced));
    }

    [Fact]
    public void A_file_already_at_the_requested_path_is_left_alone()
    {
        var requested = Path.Combine(_dir, "view.png");
        File.WriteAllText(requested, "image");

        Assert.Equal(requested, ExportFileName.MoveToRequested(requested, requested, out var warning));
        Assert.Null(warning);
        Assert.True(File.Exists(requested));
    }
}
