using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Documents;
using Xunit;

namespace RvtMcp.Tests.Shared.Documents;

public class GetDocumentStateHandlerTests
{
    private static readonly Lazy<MethodInfo> Probe = new(Compile);
    private readonly string root = Path.Combine(Path.GetTempPath(), "rvt-document-state-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Scope_all_omits_loaded_links_and_keeps_open_documents()
    {
        var result = Run("all");
        Assert.True(result.Value<bool>("success"), result.ToString());
        Assert.Equal(new[] { "Host", "Busy", "Other" }, result["data"]["documents"].Select(d => d.Value<string>("title")));
        Assert.Equal("local_file", result["data"]["policy"].Value<string>("mode"));
        var hostUnits = result["data"]["documents"][0]["units"];
        Assert.Equal("Imperial", hostUnits.Value<string>("display_unit_system"));
        Assert.Equal("ft-in", hostUnits["specs"]["length"].Value<string>("label"));
        Assert.Equal("in", hostUnits["specs"]["pipe_size"].Value<string>("label"));
        Assert.Equal("in/12in", hostUnits["specs"]["piping_slope"].Value<string>("label"));
    }

    [Fact]
    public void A_failed_document_keeps_an_error_item_without_losing_other_documents()
    {
        var result = Run("broken");
        Assert.True(result.Value<bool>("success"), result.ToString());
        var documents = (JArray)result["data"]["documents"];
        Assert.Equal(3, documents.Count);
        Assert.Equal("Host", documents[0].Value<string>("title"));
        Assert.Equal("Broken", documents[1].Value<string>("title"));
        Assert.Equal("DOCUMENT_STATE_UNAVAILABLE", documents[1].Value<string>("error"));
        Assert.False(documents[1].Value<bool>("is_active"));
        Assert.DoesNotContain("private failure details", result.ToString());
        Assert.Equal("Other", documents[2].Value<string>("title"));
    }

    [Fact]
    public void Active_document_failure_is_reported_as_one_error_item()
    {
        var result = Run("active-broken");
        Assert.True(result.Value<bool>("success"), result.ToString());
        var document = Assert.Single((JArray)result["data"]["documents"]);
        Assert.Equal("Broken", document.Value<string>("title"));
        Assert.Equal("DOCUMENT_STATE_UNAVAILABLE", document.Value<string>("error"));
        Assert.True(document.Value<bool>("is_active"));
        Assert.Equal(JTokenType.Null, result["data"]["policy"].Type);
    }

    [Fact]
    public void Failure_before_active_identity_is_known_is_reported_as_unknown()
    {
        var result = Run("link-status-error");
        Assert.True(result.Value<bool>("success"), result.ToString());
        var documents = (JArray)result["data"]["documents"];
        var failed = Assert.Single(documents, d => d.Value<string>("title") == "Linked");
        Assert.Equal("DOCUMENT_STATE_UNAVAILABLE", failed.Value<string>("error"));
        Assert.Equal(JTokenType.Null, failed["is_active"].Type);
        Assert.Contains(documents, d => d.Value<string>("title") == "Other");
        Assert.DoesNotContain("private failure details", result.ToString());
    }

    [Fact]
    public async Task Busy_index_is_local_to_its_document_in_all_and_active_scopes()
    {
        // Both the real index implementation in this test and the compiled handler
        // use the same named mutex. Dedicated threads keep waits off the thread pool.
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var indexPath = Path.Combine(root, "Busy.checkpoints", "index.json");
        var holder = StartWorker(() => CheckpointIndex.Update(indexPath, "Busy.rvt", _ =>
        {
            entered.SetResult(true);
            release.Task.GetAwaiter().GetResult();
            return false;
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var all = StartWorker(() => Run("all"));
            var active = StartWorker(() => Run("active-busy"));
            await Task.WhenAll(all, active).WaitAsync(TimeSpan.FromSeconds(30));

            var allResult = await all;
            Assert.True(allResult.Value<bool>("success"), allResult.ToString());
            var documents = (JArray)allResult["data"]["documents"];
            Assert.Equal(new[] { "Host", "Busy", "Other" }, documents.Select(d => d.Value<string>("title")));
            Assert.Equal("not_created", documents[0]["checkpoints"].Value<string>("index_status"));
            Assert.Equal("busy", documents[1]["checkpoints"].Value<string>("index_status"));
            Assert.Equal(JTokenType.Null, documents[1]["checkpoints"]["count"].Type);
            Assert.Equal("not_created", documents[2]["checkpoints"].Value<string>("index_status"));
            Assert.Equal("local_file", allResult["data"]["policy"].Value<string>("mode"));

            var activeResult = await active;
            Assert.True(activeResult.Value<bool>("success"), activeResult.ToString());
            var activeDocument = Assert.Single((JArray)activeResult["data"]["documents"]);
            Assert.Equal("busy", activeDocument["checkpoints"].Value<string>("index_status"));
            Assert.Equal("local_file", activeResult["data"]["policy"].Value<string>("mode"));
        }
        finally
        {
            release.TrySetResult(true);
            await holder.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void Workshared_local_policy_reports_sync_approval_ask_allow_project_and_allow_all()
    {
        Directory.CreateDirectory(root);
        var localPath = Path.Combine(root, "WorksharedLocal.rvt");
        var centralPath = Path.Combine(root, "WorksharedCentral.rvt");
        File.WriteAllText(localPath, "local");
        File.WriteAllText(centralPath, "central");
        var approvalsPath = Path.Combine(root, "documents", "sync-approvals.json");
        var previousOverride = SyncApprovalStore.PathOverrideForTests;
        try
        {
            SyncApprovalStore.PathOverrideForTests = approvalsPath;

            var askResult = Run("active-workshared");
            Assert.True(askResult.Value<bool>("success"), askResult.ToString());
            Assert.Equal("workshared_local", askResult["data"]["policy"].Value<string>("mode"));
            Assert.Equal("ask", askResult["data"]["policy"].Value<string>("sync_approval"));

            var store = new SyncApprovalStore(approvalsPath);
            var centralPhysical = HistoryFileIdentity.TryGet(centralPath);
            Assert.False(string.IsNullOrEmpty(centralPhysical));
            Assert.True(store.GrantProject(centralPhysical, "scope_ws", "WorksharedLocal", "WorksharedCentral.rvt",
                "claude-code", "user-a", "alice", DateTimeOffset.UtcNow));

            var projectResult = Run("active-workshared");
            Assert.Equal("allow_project", projectResult["data"]["policy"].Value<string>("sync_approval"));

            Assert.True(store.GrantAll("claude-code", "user-a", "alice", DateTimeOffset.UtcNow));
            var allResult = Run("active-workshared");
            Assert.Equal("allow_all", allResult["data"]["policy"].Value<string>("sync_approval"));
        }
        finally
        {
            SyncApprovalStore.PathOverrideForTests = previousOverride;
            if (Directory.Exists(root)) try { Directory.Delete(root, true); } catch { }
        }
    }

    private JObject Run(string scenario) => JObject.Parse((string)Probe.Value.Invoke(null, new object[] { scenario, root }));

    private static Task<T> StartWorker<T>(Func<T> action) => Task.Factory.StartNew(action,
        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static MethodInfo Compile() => CompileAt();
    private static MethodInfo CompileAt([CallerFilePath] string testFile = "")
    {
        var repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile), "..", "..", "..", ".."));
        var files = new[]
        {
            "src/shared/Handlers/Documents/GetDocumentStateHandler.cs",
            "src/shared/Infrastructure/DocumentUnitsReader.cs",
            "src/shared/Infrastructure/ParameterUnitConverter.cs",
            "src/shared/Documents/CheckpointIndex.cs",
            "src/shared/Documents/CheckpointPlanner.cs",
            "src/shared/Documents/DocumentPolicy.cs"
        };
        var sources = files.Select(file => File.ReadAllText(Path.Combine(repo, file))).Append(Doubles);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
            .Split(Path.PathSeparator).Append(typeof(JObject).Assembly.Location).Distinct()
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("DocumentStateProbe_" + Guid.NewGuid().ToString("N"),
            sources.Select(source => CSharpSyntaxTree.ParseText(source)), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var emitted = compilation.Emit(output);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("DocumentStateProbe").GetMethod("Run");
    }

    // Compile and execute the production handler and index with a minimal Revit boundary.
    private const string Doubles = """
using System;
using System.IO;
using System.Collections.Generic;
using Newtonsoft.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
namespace Autodesk.Revit.DB {
 public enum DisplayUnit { METRIC, IMPERIAL }
 public class ForgeTypeId { public string TypeId; public ForgeTypeId(string id) { TypeId = id; } }
 public static class SpecTypeId {
  public static readonly ForgeTypeId Length = new ForgeTypeId("autodesk.spec.aec:length-2.0.1");
  public static readonly ForgeTypeId PipeSize = new ForgeTypeId("autodesk.spec.aec.piping:pipeSize-2.0.0");
  public static readonly ForgeTypeId DuctSize = new ForgeTypeId("autodesk.spec.aec.hvac:ductSize-2.0.0");
  public static readonly ForgeTypeId PipeInsulationThickness = new ForgeTypeId("autodesk.spec.aec.piping:pipeInsulationThickness-2.0.0");
  public static readonly ForgeTypeId Area = new ForgeTypeId("autodesk.spec.aec:area-2.0.0");
  public static readonly ForgeTypeId Volume = new ForgeTypeId("autodesk.spec.aec:volume-2.0.0");
  public static readonly ForgeTypeId Angle = new ForgeTypeId("autodesk.spec.aec:angle-2.0.0");
  public static readonly ForgeTypeId Slope = new ForgeTypeId("autodesk.spec.aec:slope-2.0.0");
  public static readonly ForgeTypeId PipingSlope = new ForgeTypeId("autodesk.spec.aec.piping:slope-2.0.0");
 }
 public class FormatOptions {
  private readonly ForgeTypeId unitId;
  public FormatOptions(string unitTypeId) { unitId = new ForgeTypeId(unitTypeId); }
  public ForgeTypeId GetUnitTypeId() => unitId;
 }
 public class Units {
  public FormatOptions GetFormatOptions(ForgeTypeId spec) {
   if (spec == SpecTypeId.Length) return new FormatOptions("autodesk.unit.unit:feetFractionalInches-1.0.1");
   if (spec == SpecTypeId.PipeSize || spec == SpecTypeId.DuctSize || spec == SpecTypeId.PipeInsulationThickness)
    return new FormatOptions("autodesk.unit.unit:fractionalInches-1.0.1");
   if (spec == SpecTypeId.Area) return new FormatOptions("autodesk.unit.unit:squareFeet-1.0.1");
   if (spec == SpecTypeId.Volume) return new FormatOptions("autodesk.unit.unit:cubicFeet-1.0.1");
   if (spec == SpecTypeId.Angle) return new FormatOptions("autodesk.unit.unit:degrees-1.0.1");
   return new FormatOptions("autodesk.unit.unit:riseDividedBy12Inches-1.0.1");
  }
 }
 public class DocumentVersion { public int NumberOfSaves = 1; public Guid VersionGUID = Guid.Empty; }
 public class Document {
  public string Title, PathName; public bool IsFamilyDocument, IsModified, FailState, FailLink;
  public DisplayUnit DisplayUnitSystem = DisplayUnit.IMPERIAL;
  private bool linked;
  public bool IsLinked { get { if (FailLink) throw new InvalidOperationException("private failure details"); return linked; } set { linked=value; } }
  public Units GetUnits() => new Units();
  public static DocumentVersion GetDocumentVersion(Document doc) => new DocumentVersion();
 }
}
namespace Autodesk.Revit.UI {
 public class UIDocument { public Document Document; }
 public class Application { public List<Document> Documents = new List<Document>(); }
 public class UIApplication { public UIDocument ActiveUIDocument; public Application Application = new Application(); }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand { }
 public class CommandResult {
  public bool Success; public object Data; public string Error;
  public static CommandResult Ok(object data) => new CommandResult { Success=true, Data=data };
  public static CommandResult Fail(string error) => new CommandResult { Error=error };
 }
 public static class DocumentTargetGuard { public static string GetOrCreateToken(Document doc) => doc.Title; }
}
namespace RvtMcp.Plugin.Documents {
 public class BackupLimitRecord { public int MinBackups; public string EnsuredBy; }
 public class BackupLimitRegistry { public BackupLimitRecord Get(string path) => null; }
 public static class BackupFileCounter { public static int Count(string path) => 0; }
 public static class CheckpointSpace { public static long AvailableBytes(string path) => 1; }
}
namespace RvtMcp.Plugin.Handlers {
 internal static class DocumentLifecycleSupport {
  internal class Context { internal string Path, Mode, ModeError, CentralPath; }
  internal class Versions { internal int MemorySaves, DiskSaves; internal Guid MemoryGuid, DiskGuid; internal string Status, SavedInVersion; internal bool? UpgradeOnSave; }
  internal static Context Capture(Document doc) {
   if (doc.FailState) throw new InvalidOperationException("private failure details");
   if (doc.Title == "WorksharedLocal")
    return new Context { Path=doc.PathName, Mode="workshared_local", CentralPath=Path.Combine(Path.GetDirectoryName(doc.PathName), "WorksharedCentral.rvt") };
   return new Context { Path=doc.PathName, Mode="local_file" };
  }
  internal static int HostYear(UIApplication app) => 2026;
  internal static Versions ReadVersions(Document doc, string path, int year) => new Versions();
  internal static string CheckpointDirectory(string path) => Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + ".checkpoints");
  internal static string IndexPath(string path) => Path.Combine(CheckpointDirectory(path), "index.json");
 }
}
public static class DocumentStateProbe {
 public static string Run(string scenario, string root) {
  Document D(string name) => new Document { Title=name, PathName=Path.Combine(root, name + ".rvt") };
  var host=D("Host"); var busy=D("Busy"); var other=D("Other"); var ws=D("WorksharedLocal");
  var link=D("Linked"); link.IsLinked=true; link.FailLink=scenario == "link-status-error";
  var broken=D("Broken"); broken.FailState=true;
  var app=new UIApplication();
  if (scenario == "active-workshared") { app.Application.Documents.Add(ws); }
  else {
   app.Application.Documents.Add(host);
   if (scenario == "broken" || scenario == "active-broken") app.Application.Documents.Add(broken);
   else app.Application.Documents.Add(busy);
   app.Application.Documents.Add(link); app.Application.Documents.Add(other);
  }
  var selected=scenario == "active-workshared" ? ws : scenario == "active-busy" ? busy : scenario == "active-broken" ? broken : host;
  app.ActiveUIDocument=new UIDocument { Document=selected };
  var scope=scenario.StartsWith("active-") ? "active" : "all";
  var result=new RvtMcp.Plugin.Handlers.GetDocumentStateHandler().Execute(app, "{\"scope\":\"" + scope + "\"}");
  return JsonConvert.SerializeObject(new { success=result.Success, data=result.Data, error=result.Error });
 }
}
""";
}
