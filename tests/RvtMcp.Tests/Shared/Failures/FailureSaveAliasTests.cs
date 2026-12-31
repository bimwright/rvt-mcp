using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RvtMcp.Failures;
using Xunit;

namespace RvtMcp.Tests;

public class FailureSaveAliasTests
{
    private static readonly Lazy<Type> ProbeType = new(() => CompileProbe());

    [Fact]
    public void Transient_document_save_skips_physical_alias_and_refreshes_identity_on_saved()
    {
        var result = (object[])ProbeType.Value.GetMethod("RunSaveScenario")!
            .Invoke(null, new object[] { "transient_stays_transient" })!;
        Assert.Equal(0, result[0]); // RecordPhysicalAlias NOT called
        Assert.Equal(true, result[1]); // OnSaved called with newIdentity=true
        Assert.Equal(0, result[2]); // UncertainModels stays empty
        Assert.Equal(false, result[3]); // StorageFailure NOT triggered
    }

    [Fact]
    public void Transient_saved_non_detached_document_upgrades_in_saving_and_records_alias()
    {
        var result = (object[])ProbeType.Value.GetMethod("RunSaveScenario")!
            .Invoke(null, new object[] { "transient_upgrades_on_refresh" })!;
        Assert.Equal(1, result[0]); // RecordPhysicalAlias called after upgrade to persistent
        Assert.Equal(false, result[1]); // OnSaved called with newIdentity=false
        Assert.Equal(0, result[2]);
        Assert.Equal(false, result[3]);
    }

    [Fact]
    public void Ledger_reset_during_save_skips_stale_physical_alias_and_refreshes_identity()
    {
        var result = (object[])ProbeType.Value.GetMethod("RunSaveScenario")!
            .Invoke(null, new object[] { "reset_during_save" })!;
        Assert.Equal(0, result[0]); // RecordPhysicalAlias skipped because reset generation changed
        Assert.Equal(true, result[1]); // OnSaved refreshes identity into post-reset ledger
        Assert.Equal(0, result[2]);
        Assert.Equal(false, result[3]);
        Assert.Equal("gen_2", result[4]); // Local reset generation synced
    }

    [Fact]
    public void Persistent_document_save_records_physical_alias_when_generation_matches()
    {
        var result = (object[])ProbeType.Value.GetMethod("RunSaveScenario")!
            .Invoke(null, new object[] { "persistent_normal" })!;
        Assert.Equal(1, result[0]);
        Assert.Equal(false, result[1]);
        Assert.Equal(0, result[2]);
        Assert.Equal(false, result[3]);
    }

    private static Type CompileProbe([CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", ".."));
        var eventsTree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "src/shared/Failures/FailureNativeEvents.cs")));
        var eventsRoot = eventsTree.GetRoot();
        var saveIdentityClass = eventsRoot.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText == "SaveIdentity").ToFullString();
        var methodNames = new[] { "OnDocumentSaving", "OnDocumentSaved" };
        var methods = string.Join("\n", eventsRoot.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => methodNames.Contains(m.Identifier.ValueText))
            .Select(m => m.ToFullString()));

        var text = "using System; using System.Collections.Generic; using RvtMcp.Failures; public class Probe {"
            + saveIdentityClass + "\n" + methods + Body + "}";
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(FailureModel).Assembly.Location)
            .Distinct()
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("SaveAliasProbe_" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(text) }, refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var emit = compilation.Emit(output);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("Probe")!;
    }

    private const string Body = """
public enum RevitAPIEventStatus { Succeeded, Cancelled, Failed }
public class Document {
    public string PathName;
    public bool IsDetached;
    public bool IsWorkshared;
}
public class DocumentSavingEventArgs { public Document Document; }
public class DocumentSavedEventArgs { public Document Document; public RevitAPIEventStatus Status = RevitAPIEventStatus.Succeeded; }
public class DocumentState { public Document Document; public FailureModel Model; }
public class BasicFileInfo : IDisposable {
    public string Format => "2026";
    public bool IsCentral => false;
    public string CentralPath => null;
    public bool IsSavedInCurrentVersion => true;
    public static BasicFileInfo Extract(string path) => new BasicFileInfo();
    public void Dispose() { }
}
public static class Handlers {
    public static class OpenModelLocalPolicy {
        public static bool PathsEqual(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
public static class RvtMcp {
    public static class Plugin {
        public static class Documents {
            public static class DocumentModeClassifier {
                public static bool IsCentralFile(bool ws, bool isCentral, string path, string central) => false;
            }
        }
    }
}
public static class HistoryFileIdentity {
    public static string TryGet(string path) => "physical_after_save";
}
public class FakeStore {
    public string Generation = "gen_1";
    public int AliasCalls;
    public string RefreshResetState() => Generation;
    public FailurePersistenceResult RecordPhysicalAlias(string scope, string physical) {
        AliasCalls++;
        return new FailurePersistenceResult { Persistence = "recorded", Durable = true };
    }
}
public class FakeScope {
    public bool StorageFailed;
    public FailureOperation Operation = new FailureOperation();
    public void StorageFailure() { StorageFailed = true; }
}
static FakeStore Store;
static FakeScope Active;
static string _ledgerResetGeneration;
static readonly Dictionary<Document, SaveIdentity> Saving = new Dictionary<Document, SaveIdentity>();
static readonly Dictionary<Document, string> SyncAuthorities = new Dictionary<Document, string>();
static readonly HashSet<string> UncertainModels = new HashSet<string>(StringComparer.Ordinal);
static int Year = 2026;
static bool _upgradeOnRefresh;
static bool _onSavedNewIdentity;
static DocumentState _currentState;

static bool Scoped() => false;
static string Hash(string s) => s;
static string Revision(DocumentState s) => "1";
static string DocumentCentralPath(Document d) => null;
static void DenyIncomplete(object args, DocumentState state, string action, string desc) { }
static bool Guard(object args, DocumentState state, FailureModel model, string action, string ctx, string rev, string desc, bool risk, bool complete) => true;
static void RefreshLedgerResetState() { _ledgerResetGeneration = Store.RefreshResetState(); }
static DocumentState State(Document doc, bool refresh = false) {
    if (refresh && _upgradeOnRefresh) {
        _currentState.Model = new FailureModel { ModelScopeKey = "persistent_upgraded", IsTransient = false };
    }
    return _currentState;
}
static void OnSaved(RevitAPIEventStatus status, Document document, string action, bool newIdentity) {
    _onSavedNewIdentity = newIdentity;
}

public static object[] RunSaveScenario(string scenario) {
    Saving.Clear();
    UncertainModels.Clear();
    Store = new FakeStore { Generation = "gen_1" };
    Active = new FakeScope();
    _ledgerResetGeneration = "gen_1";
    _upgradeOnRefresh = scenario == "transient_upgrades_on_refresh";
    _onSavedNewIdentity = false;

    var doc = new Document
    {
        PathName = @"C:\models\sample.rvt",
        IsDetached = scenario == "transient_stays_transient"
    };
    _currentState = new DocumentState
    {
        Document = doc,
        Model = new FailureModel
        {
            ModelScopeKey = scenario.StartsWith("transient", StringComparison.Ordinal) ? "transient_scope" : "persistent_scope",
            IsTransient = scenario.StartsWith("transient", StringComparison.Ordinal)
        }
    };

    OnDocumentSaving(null, new DocumentSavingEventArgs { Document = doc });
    if (scenario == "reset_during_save") Store.Generation = "gen_2";
    OnDocumentSaved(null, new DocumentSavedEventArgs { Document = doc, Status = RevitAPIEventStatus.Succeeded });

    return new object[] { Store.AliasCalls, _onSavedNewIdentity, UncertainModels.Count, Active.StorageFailed, _ledgerResetGeneration };
}
""";
}
