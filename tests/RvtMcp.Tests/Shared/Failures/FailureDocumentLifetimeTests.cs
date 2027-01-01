using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace RvtMcp.Tests;

public class FailureDocumentLifetimeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Native_close_cleanup_never_hashes_a_dead_document_and_preserves_live_wrappers(bool succeeded)
    {
        var result = (object[])CompileProbe().Invoke(null, new object[] { succeeded })!;
        Assert.Null(result[0]);
        Assert.Equal(succeeded ? 0 : 1, result[1]);
        Assert.Equal(succeeded ? 0 : 1, result[2]);
        Assert.Equal(succeeded ? 0 : 1, result[3]);
        Assert.True((bool)result[4]);
    }

    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    public void Actual_closing_handler_allows_owned_discard_cleanup_even_after_a_stop(
        bool authorized, bool modified, bool stopped, bool expectedCancelled)
    {
        var values = (object[])CompileProbe().DeclaringType!.GetMethod("ClosingProbe")!
            .Invoke(null, new object[] { authorized, modified, stopped })!;
        Assert.Equal(expectedCancelled, values[0]);
        Assert.Equal(authorized ? 0 : 1, values[1]);
    }

    [Theory]
    [InlineData(true, true, "template.rft", true)]
    [InlineData(true, true, "", false)] // NewProjectDocument(UnitSystem) loads no file and works after a stop.
    [InlineData(true, false, "template.rft", false)]
    [InlineData(false, true, "template.rft", false)]
    public void Actual_creating_handler_refuses_a_template_only_after_the_call_stopped(
        bool inMcpCall, bool stopped, string template, bool expectedCancelled)
    {
        var cancelled = (bool)CompileProbe().DeclaringType!.GetMethod("CreatingProbe")!
            .Invoke(null, new object[] { inMcpCall, stopped, template })!;
        Assert.Equal(expectedCancelled, cancelled);
    }

    private static MethodInfo CompileProbe([CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "..", ".."));
        var names = new[] { "OnDocumentClosed", "OnDocumentClosing", "OnDocumentCreating", "PruneClosedDocuments", "PruneDocuments", "IsLiveDocument" };
        var methods = string.Join("\n", new[] { "FailureControl.cs", "FailureNativeEvents.cs" }
            .SelectMany(name => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "src/shared/Failures", name)))
                .GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            .Where(method => names.Contains(method.Identifier.ValueText)).Select(method => method.ToFullString()));
        var text = "using System; using System.Linq; using System.Collections.Generic; public class Probe {" + methods + Body + "}";
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Lifetime_" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(text) }, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var emit = compilation.Emit(output);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(output.ToArray()).GetType("Probe")!.GetMethod("Run")!;
    }

    private const string Body = """
public class Life { public bool Valid = true; }
public class Document {
 public Life Life;
 public bool IsModified;
 public bool IsValidObject => Life.Valid;
 public override int GetHashCode() => IsValidObject ? 1 : throw new InvalidOperationException("dead_document_hash");
 public override bool Equals(object obj) {
  if (!IsValidObject) throw new InvalidOperationException("dead_document_equals");
  return obj is Document other && ReferenceEquals(Life, other.Life);
 }
}
public class Model { public string ModelScopeKey="model"; }
public class DocumentState { public Document Document; public Model Model = new(); }
public enum RevitAPIEventStatus { Succeeded, Cancelled }
public class DocumentClosedEventArgs { public int DocumentId; public RevitAPIEventStatus Status; }
public class DocumentClosingEventArgs { public int DocumentId; public Document Document; public bool Cancelled; }
static Dictionary<Document,DocumentState> Documents = new();
static Dictionary<Document,string> Saving = new(), SyncAuthorities = new();
static Dictionary<int,DocumentState> Closing = new();
static bool InScope, Stopped, Authorized;
static int StateCalls;
static bool Scoped() => InScope;
static class Active {public static bool Stopped=>Probe.Stopped;}
public class DocumentCreatingEventArgs { public string Template; public bool Cancellable=>true; public bool Cancelled; public void Cancel()=>Cancelled=true; }
public static bool CreatingProbe(bool inScope,bool stopped,string template) {
 InScope=inScope;Stopped=stopped;
 var args=new DocumentCreatingEventArgs {Template=template};
 OnDocumentCreating(null,args);
 return args.Cancelled;
}
static class McpDocument {public static bool IsDiscardAuthorized(Document doc)=>Authorized;}
static DocumentState State(Document doc) {StateCalls++;return new DocumentState {Document=doc};}
static void DenyIncomplete(DocumentClosingEventArgs args,DocumentState state,string action,string description) {args.Cancelled=true;}
static bool Guard(DocumentClosingEventArgs args,DocumentState state,Model model,string action,string hash,string revision,string description,bool grant,bool complete) {
 args.Cancelled=Stopped;return !Stopped;
}
static string Hash(string value)=>value;
static string Revision(DocumentState state)=>"revision";
static void Invalidate(DocumentState state) {}
static void BumpContextGeneration() {}
static void ObserveCancelledOrFailed(RevitAPIEventStatus status,string action,Document doc) {}
public static object[] ClosingProbe(bool authorized,bool modified,bool stopped) {
 InScope=true;Stopped=stopped;Authorized=authorized;
 var doc=new Document {Life=new Life(),IsModified=modified};
 Documents.Add(doc,new DocumentState {Document=doc});
 var args=new DocumentClosingEventArgs {DocumentId=1,Document=doc};
 OnDocumentClosing(null,args);
 return new object[]{args.Cancelled,StateCalls};
}
public static object[] Run(bool succeeded) {
 var life = new Life(); var doc = new Document { Life=life }; var state = new DocumentState { Document=doc };
 Documents.Add(doc,state); Saving.Add(doc,"save"); SyncAuthorities.Add(doc,"sync"); Closing.Add(1,state);
 life.Valid = !succeeded;
 string error=null;
 try { OnDocumentClosed(null,new DocumentClosedEventArgs { DocumentId=1, Status=succeeded?RevitAPIEventStatus.Succeeded:RevitAPIEventStatus.Cancelled }); }
 catch(Exception ex) { error=ex.Message; }
 var newLife = new Life(); var next = new Document { Life=newLife };
 bool equivalent=false;
 try {
  Documents.Add(next,new DocumentState { Document=next });
  equivalent=Documents.ContainsKey(new Document { Life=newLife });
  Documents.Remove(next);
 } catch(Exception ex) { error ??= ex.Message; }
 return new object[]{error,Documents.Count,Saving.Count,SyncAuthorities.Count,equivalent};
}
""";
}
