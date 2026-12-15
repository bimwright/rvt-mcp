using System;
using System.IO;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Regression tests for Q1 (create_revision workshared blast-radius receipt) and Q2
/// (export_ifc document_title receipt so callers immediately see which model was exported).
/// </summary>
public class RevisionAndIfcReceiptTests
{
    private static readonly Lazy<Func<string, JObject>> Probe = new(() => HandlerProbe.Compile(Seam, new[]
    {
        "src/shared/Handlers/Sheets/CreateRevisionHandler.cs",
        "src/shared/Handlers/Export/ExportIfcHandler.cs",
        "src/shared/Infrastructure/RevitCompat.cs",
    }));

    [Fact]
    public void Create_revision_on_workshared_model_reports_workshared_flag_and_note()
    {
        var result = Probe.Value("rev_workshared");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = (JObject)result["data"]!;
        Assert.True(data.Value<bool>("created"));
        Assert.True(data.Value<bool>("workshared"));
        var note = data.Value<string>("workshared_note");
        Assert.NotNull(note);
        Assert.Contains("Sheets", note);
        Assert.Contains("workshared", note);
    }

    [Fact]
    public void Create_revision_on_non_workshared_model_omits_workshared_note()
    {
        var result = Probe.Value("rev_local");
        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = (JObject)result["data"]!;
        Assert.True(data.Value<bool>("created"));
        Assert.False(data.Value<bool>("workshared"));
        Assert.Equal(JTokenType.Null, data["workshared_note"]!.Type);
    }

    [Theory]
    [InlineData("ifc_ok", true)]
    [InlineData("ifc_missing", false)]
    public void Export_ifc_receipt_always_names_exported_document_title(string scenario, bool expectedSuccess)
    {
        var result = Probe.Value(scenario);
        Assert.Equal(expectedSuccess, result.Value<bool>("success"));
        var data = (JObject)result["data"]!;
        Assert.Equal("LongDuc-MP-Model", data.Value<string>("document_title"));
        Assert.Equal(expectedSuccess, data.Value<bool>("exported"));
    }

    private const string Seam = """
using System;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
namespace Autodesk.Revit.DB {
 public enum TransactionStatus { Uninitialized, Started, Committed, RolledBack }
 public enum IFCVersion { Default, IFC2x3, IFC4 }
 public class ElementId {
  public int IntegerValue;
  public ElementId(int id){ IntegerValue = id; }
 }
 public class Element { public ElementId Id; }
 public class Revision : Element {
  public int SequenceNumber = 3;
  public string RevisionNumber = "3";
  public string Description = "";
  public string RevisionDate = "";
  public string IssuedTo = "";
  public string IssuedBy = "";
  public bool Issued;
  public static Revision Create(Document doc) => new Revision { Id = new ElementId(9001) };
 }
 public class IFCExportOptions { public IFCVersion FileVersion = IFCVersion.Default; }
 public class Document {
  public string Title = "LongDuc-MP-Model";
  public bool IsWorkshared;
  public bool IsReadOnly;
  public bool CreateOutputFile = true;
  public bool Export(string folder, string name, IFCExportOptions opts) {
   if (CreateOutputFile) File.WriteAllText(Path.Combine(folder, name + ".ifc"), "ISO-10303-21;");
   return true;
  }
 }
 public class Transaction : IDisposable {
  private bool _started;
  public Transaction(Document doc, string name) {}
  public TransactionStatus Start() { _started = true; return TransactionStatus.Started; }
  public bool HasStarted() => _started;
  public TransactionStatus Commit() { _started = false; return TransactionStatus.Committed; }
  public TransactionStatus RollBack() { _started = false; return TransactionStatus.RolledBack; }
  public void Dispose() {}
 }
}
namespace Autodesk.Revit.UI {
 public class UIDocument { public Document Document; }
 public class UIApplication { public UIDocument ActiveUIDocument; }
}
namespace RvtMcp.Plugin {
 public interface IRevitCommand {}
 public class CommandResult {
  public bool Success; public string Error; public object Data;
  public static CommandResult Fail(string error) => new CommandResult { Error = error };
  public static CommandResult Ok(object data) => new CommandResult { Success = true, Data = data };
 }
}
namespace RvtMcp.Plugin.Handlers {
 public static class ExportPathPolicy {
  public static string ValidateWriteFolderPath(string path, string field, bool requireExists = false)
   => string.IsNullOrWhiteSpace(path) ? field + " is required." : null;
 }
 public static class ExportTransaction {
  public static void Run(Document doc, string name, Action export) => export();
 }
}
public static class Probe {
 public static string Run(string scenario) {
  var doc = new Document();
  var app = new UIApplication { ActiveUIDocument = new UIDocument { Document = doc } };
  RvtMcp.Plugin.CommandResult r;
  if (scenario == "rev_workshared" || scenario == "rev_local") {
   doc.IsWorkshared = scenario == "rev_workshared";
   r = new RvtMcp.Plugin.Handlers.CreateRevisionHandler().Execute(app, "{\"description\":\"Issue 1\"}");
  } else {
   doc.CreateOutputFile = scenario == "ifc_ok";
   var dir = Path.Combine(Path.GetTempPath(), "rvt-ifc-test-" + Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(dir);
   try {
    var req = new JObject { ["output_folder"] = dir, ["file_name"] = "s4-snowdon.ifc" }.ToString();
    r = new RvtMcp.Plugin.Handlers.ExportIfcHandler().Execute(app, req);
   } finally {
    try { Directory.Delete(dir, true); } catch {}
   }
  }
  return JObject.FromObject(new { success = r.Success, error = r.Error, data = r.Data }).ToString();
 }
}
""";
}
