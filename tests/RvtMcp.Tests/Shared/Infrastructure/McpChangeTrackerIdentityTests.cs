using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests;

public class McpChangeTrackerIdentityTests
{
    private static readonly Lazy<Type> ProbeType = new(() => CompileProbe());

    [Fact]
    public void Invalid_and_detached_documents_return_null_without_throwing_or_logging()
    {
        var invalid = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { "invalid" })!;
        Assert.Null(invalid[0]);
        Assert.Empty((string[])invalid[1]);

        var detached = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { "detached" })!;
        Assert.Null(detached[0]);
        Assert.Empty((string[])detached[1]);
        Assert.Equal("detached", detached[2]);
    }

    [Theory]
    [InlineData("workshared_null_central", null)]
    [InlineData("workshared_empty_central", null)]
    [InlineData("workshared_throw_central", "history_identity_central")]
    public void Workshared_missing_or_throwing_central_never_falls_back_to_local_path(string scenario, string expectedLogTag)
    {
        var result = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { scenario })!;
        Assert.Null(result[0]); // Never synthesizes a central key from doc.PathName
        var logs = (string[])result[1];
        if (expectedLogTag == null) Assert.Empty(logs);
        else Assert.Contains(logs, line => line.Contains(expectedLogTag, StringComparison.Ordinal));
    }

    [Fact]
    public void Cloud_document_handles_missing_and_valid_paths_without_local_file_probe()
    {
        var valid = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { "cloud_valid" })!;
        var identity = JObject.Parse((string)valid[0]);
        Assert.Equal("cloud", identity.Value<string>("kind"));
        Assert.Null(identity["physicalKey"]!.Value<string>());
        Assert.Equal(0, valid[3]); // HistoryFileIdentity.TryGet was NOT called for cloud model
        Assert.Empty((string[])valid[1]);

        var empty = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { "cloud_empty" })!;
        Assert.Null(empty[0]);
        Assert.Empty((string[])empty[1]);

        var throwing = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { "cloud_throw" })!;
        Assert.Null(throwing[0]);
        Assert.Contains((string[])throwing[1], line => line.Contains("history_identity_cloud", StringComparison.Ordinal));
    }

    [Fact]
    public void Throwing_ProjectInformation_does_not_discard_valid_file_identity()
    {
        var result = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { "project_info_throws" })!;
        Assert.NotNull(result[0]);
        var identity = JObject.Parse((string)result[0]);
        Assert.Equal("file", identity.Value<string>("kind"));
        Assert.False(string.IsNullOrEmpty(identity.Value<string>("key")));
        Assert.Equal("phys_stub", identity.Value<string>("physicalKey"));
        Assert.Contains((string[])result[1], line => line.Contains("history_identity_metadata", StringComparison.Ordinal));
    }

    [Fact]
    public void DescribeForReport_reuses_central_path_without_calling_GetWorksharingCentralModelPath_twice()
    {
        var result = (object[])ProbeType.Value.GetMethod("RunScenario")!.Invoke(null, new object[] { "report_central" })!;
        Assert.Equal("central", result[2]);
        Assert.Equal(1, result[4]); // GetWorksharingCentralModelPath called only once!
    }

    private static Type CompileProbe([CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", ".."));
        var trackerRoot = CSharpSyntaxTree.ParseText(File.ReadAllText(
            Path.Combine(root, "src/shared/Infrastructure/ChangeTracking/McpChangeTracker.cs"))).GetRoot();
        var methodNames = new[] { "ModelIdentity", "DescribeForReport", "Identity" };
        var methods = string.Join("\n", trackerRoot.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => methodNames.Contains(m.Identifier.ValueText))
            .Select(m => m.ToFullString()));

        var text = "using System; using System.Collections.Generic; using Newtonsoft.Json.Linq; using RvtMcp.Plugin; public class Probe {"
            + methods + Body + "}";
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(ChangeHistoryIdentity).Assembly.Location)
            .Append(typeof(JObject).Assembly.Location)
            .Distinct()
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("TrackerIdentityProbe_" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(text) }, refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var emit = compilation.Emit(output);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("Probe")!;
    }

    private const string Body = """
public class ModelPath {
    public bool Empty;
    public string VisiblePath;
    public Guid ProjectGuid = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public Guid ModelGuid = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public Guid GetProjectGUID() => ProjectGuid;
    public Guid GetModelGUID() => ModelGuid;
}
public static class ModelPathUtils {
    public static string ConvertModelPathToUserVisiblePath(ModelPath path) =>
        path == null ? throw new ArgumentNullException(nameof(path)) : path.VisiblePath;
}
public class ProjectInfo {
    public string UniqueId = "uid-1";
    public string Name = "Sample";
    public string Number = "001";
}
public class OwnerFamilyStub { public string UniqueId = "fam-1"; }
public class Document {
    public bool IsValidObject = true;
    public bool IsDetached;
    public bool IsModelInCloud;
    public bool IsWorkshared;
    public bool IsFamilyDocument;
    public string PathName = @"C:\local\sample_user.rvt";
    public string Title = "Sample";
    public Guid CreationGUID = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public ModelPath CentralPath;
    public ModelPath CloudPath;
    public bool ThrowOnCentral;
    public bool ThrowOnCloud;
    public bool ThrowOnProjectInfo;
    public int CentralPathCalls;
    public OwnerFamilyStub OwnerFamily => new OwnerFamilyStub();
    public ProjectInfo ProjectInformation => ThrowOnProjectInfo ? throw new InvalidOperationException("InternalException") : new ProjectInfo();
    public ModelPath GetWorksharingCentralModelPath() {
        CentralPathCalls++;
        if (ThrowOnCentral) throw new InvalidOperationException("InternalException");
        return CentralPath;
    }
    public ModelPath GetCloudModelPath() {
        if (ThrowOnCloud) throw new InvalidOperationException("InternalException");
        return CloudPath;
    }
}
public static class ReportDocumentKinds {
    public const string Central = "central";
    public const string Detached = "detached";
    public const string Unsaved = "unsaved";
}
public class ReportDocument {
    public string Token, ModelKey, Title, Kind, MatchName;
    public bool IsFamily;
}
public static class DocumentTargetGuard { public static string GetOrCreateToken(Document doc) => "tok"; }
public static class ReportMatchName { public static string ForDocument(string kind, string title, string central) => title; }
static class App {
    public static readonly List<string> Logs = new List<string>();
    public static void DebugLog(string message) => Logs.Add(message);
}
static class HistoryDiagnostics {
    public static void Report(string operation, Exception ex, string callId = null, Action<string> log = null)
        => (log ?? App.DebugLog)(operation + ": " + ex.GetType().Name);
}
static class HistoryFileIdentity {
    public static int Calls;
    public static string TryGet(string path, Action<string> log = null) { Calls++; return "phys_stub"; }
}

public static object[] RunScenario(string scenario) {
    App.Logs.Clear();
    HistoryFileIdentity.Calls = 0;
    var doc = new Document();
    switch (scenario) {
        case "invalid":
            doc.IsValidObject = false;
            break;
        case "detached":
            doc.IsDetached = true;
            break;
        case "workshared_null_central":
            doc.IsWorkshared = true;
            doc.CentralPath = null;
            break;
        case "workshared_empty_central":
            doc.IsWorkshared = true;
            doc.CentralPath = new ModelPath { Empty = true };
            break;
        case "workshared_throw_central":
            doc.IsWorkshared = true;
            doc.ThrowOnCentral = true;
            break;
        case "cloud_valid":
            doc.IsModelInCloud = true;
            doc.CloudPath = new ModelPath { Empty = false };
            break;
        case "cloud_empty":
            doc.IsModelInCloud = true;
            doc.CloudPath = new ModelPath { Empty = true };
            break;
        case "cloud_throw":
            doc.IsModelInCloud = true;
            doc.ThrowOnCloud = true;
            break;
        case "project_info_throws":
            doc.ThrowOnProjectInfo = true;
            break;
        case "report_central":
            doc.IsWorkshared = true;
            doc.CentralPath = new ModelPath { Empty = false, VisiblePath = @"\\server\share\central.rvt" };
            var report = DescribeForReport(doc);
            return new object[] { null, App.Logs.ToArray(), report.Kind, HistoryFileIdentity.Calls, doc.CentralPathCalls };
    }
    var identity = Identity(doc);
    var reportKind = scenario == "detached" ? DescribeForReport(doc).Kind : null;
    return new object[] { identity?.ToString(), App.Logs.ToArray(), reportKind, HistoryFileIdentity.Calls, doc.CentralPathCalls };
}
""";
}
