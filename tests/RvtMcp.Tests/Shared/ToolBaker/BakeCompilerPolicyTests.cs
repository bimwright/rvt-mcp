using System;
using System.Collections.Generic;
using System.Linq;
using RvtMcp.Plugin.ToolBaker;
using Microsoft.CodeAnalysis;
using Xunit;

namespace RvtMcp.Tests
{
    public class BakeCompilerPolicyTests
    {
        [Theory]
        [InlineData("UIApplication", "Autodesk.Revit.UI")]
        [InlineData("Transaction", "Autodesk.Revit.DB")]
        public void Validate_AllowsPublicRevitTypeShadowedByInternalGlobalTypes(string typeName, string namespaceName)
        {
            var references = References();
            MetadataReference Fixture(string name, string source)
            {
                var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                    name,
                    new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source) },
                    references,
                    new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                using var image = new System.IO.MemoryStream();
                var emitted = compilation.Emit(image);
                Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
                return MetadataReference.CreateFromImage(image.ToArray());
            }

            // Revit 2027 assemblies contain inaccessible global names that shadow the public API.
            var api = Fixture("RevitPublicFixture", $@"
internal class {typeName} {{ }}
namespace {namespaceName} {{ public class {typeName} {{ }} }}");
            var native = Fixture("RevitNativeFixture", $"internal class {typeName} {{ }}");
            var source = $@"
using {namespaceName};
public class BakedTool_public_api
{{
    public object Run() {{ return new {typeName}(); }}
}}";
            var allReferences = references.Concat(new[] { api, native }).ToArray();
            var compiler = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "BakedPublicFixture",
                new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source) },
                allReferences,
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.DoesNotContain(compiler.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);

            var result = BakeCompilerPolicy.Validate(source, allReferences);

            Assert.True(result.Allowed, result.Error);
        }

        [Fact]
        public void Validate_RejectsDirectProcessStart()
        {
            var result = ValidateBody(@"System.Diagnostics.Process.Start(""cmd"");");

            AssertDenied(result, "System.Diagnostics.Process");
        }

        [Fact]
        public void Validate_RejectsAliasedProcessStart()
        {
            var result = ValidateSource(@"
using P = System.Diagnostics.Process;
public class BakedTool_alias
{
    public object Run() { P.Start(""cmd""); return null; }
}");

            AssertDenied(result, "System.Diagnostics.Process");
        }

        [Fact]
        public void Validate_RejectsFullyQualifiedFileMutation()
        {
            var result = ValidateBody(@"System.IO.File.WriteAllText(""c:\\temp\\x.txt"", ""x"");");

            AssertDenied(result, "System.IO.File");
        }

        [Fact]
        public void Validate_RejectsHttpClient()
        {
            var result = ValidateBody(@"var client = new System.Net.Http.HttpClient();");

            AssertDenied(result, "System.Net.Http");
        }

        [Fact]
        public void Validate_RejectsProcessStartInfo()
        {
            var result = ValidateBody(@"var startInfo = new System.Diagnostics.ProcessStartInfo(""cmd"");");

            AssertDenied(result, "System.Diagnostics.ProcessStartInfo");
        }

        [Fact]
        public void Validate_RejectsSystemNetNamespaceUse()
        {
            var result = ValidateSource(@"
using System.Net;
public class BakedTool_net
{
    public object Run() { var client = new WebClient(); return client; }
}");

            AssertDenied(result, "System.Net");
        }

        [Fact]
        public void Validate_RejectsAssemblyLoad()
        {
            var result = ValidateBody(@"var assembly = System.Reflection.Assembly.Load(""SomeAssembly"");");

            AssertDenied(result, "System.Reflection.Assembly.Load*");
        }

        [Fact]
        public void Validate_RejectsAppDomainCreateDomain()
        {
            var result = ValidateBody(@"var domain = System.AppDomain.CreateDomain(""baked"");");

            AssertDenied(result, "System.AppDomain.CreateDomain");
        }

        [Fact]
        public void Validate_RejectsToolBakerRegistryEscape()
        {
            var result = ValidateSource(@"
using RvtMcp.Plugin.ToolBaker;
public class BakedTool_registry_escape
{
    public object Run()
    {
        new BakedToolRegistry().Save(new BakedToolMeta { Name = ""x"" }, ""source"");
        return null;
    }
}");

            AssertDenied(result, "RvtMcp.Plugin.ToolBaker");
        }

        [Fact]
        public void Validate_RejectsHandlerNamespaceEscape()
        {
            var result = ValidateSource(@"
using RvtMcp.Plugin.Handlers;
public class BakedTool_handler_escape
{
    public object Run() { return null; }
}");

            AssertDenied(result, "RvtMcp.Plugin.Handlers");
        }

        [Theory]
        [InlineData(@"[System.Runtime.InteropServices.DllImport(""user32.dll"")] public static extern int MessageBoxA(System.IntPtr h, string t, string c, int type);")]
        [InlineData(@"public unsafe object Run() { int value = 0; int* p = &value; return value; }")]
        [InlineData(@"public extern object Run();")]
        [InlineData(@"public object Run() { var t = System.Type.GetType(""System.Diagnostics.Process""); return t; }")]
        public void Validate_RejectsSyntaxEscapesAndReflectionStringPatterns(string memberSource)
        {
            var result = ValidateSource($@"
public class BakedTool_escape
{{
    {memberSource}
}}");

            Assert.False(result.Allowed);
            Assert.StartsWith("SecurityViolation:", result.Error);
        }

        [Fact]
        public void Validate_AllowsGeneratedWrapperRevitLinqAndJObject()
        {
            var result = ValidateSource(@"
using System;
using System.Linq;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;

public class BakedTool_allowed : IRevitCommand
{
    public string Name => ""allowed"";
    public string Description => ""allowed"";
    public string ParametersSchema => ""{}"";

    public CommandResult Execute(UIApplication app, string paramsJson)
    {
        try
        {
            var doc = app.ActiveUIDocument.Document;
            var uidoc = app.ActiveUIDocument;
            var request = JObject.Parse(paramsJson ?? ""{}"");
            var ids = new List<ElementId> { new ElementId(1), new ElementId(2) };
            var selected = ids.Where(id => id.IntegerValue > 0).Select(id => id.IntegerValue).ToList();
            var rounded = Math.Round(12.5);
            var stamp = DateTime.UtcNow.ToString(""o"");
            var marker = Guid.NewGuid().ToString();
            return CommandResult.Ok(new { count = selected.Count, rounded, stamp, marker, hasDoc = doc != null, hasUiDoc = uidoc != null, request });
        }
        catch (Exception ex)
        {
            return CommandResult.Fail(ex.Message);
        }
    }
}

namespace Autodesk.Revit.DB
{
    public class Document { }
    public class ElementId
    {
        public ElementId(int value) { IntegerValue = value; }
        public int IntegerValue { get; }
    }
}

namespace Autodesk.Revit.UI
{
    public class UIApplication
    {
        public UIDocument ActiveUIDocument { get; } = new UIDocument();
    }

    public class UIDocument
    {
        public Autodesk.Revit.DB.Document Document { get; } = new Autodesk.Revit.DB.Document();
    }
}

namespace RvtMcp.Plugin
{
    public interface IRevitCommand
    {
        string Name { get; }
        string Description { get; }
        string ParametersSchema { get; }
        CommandResult Execute(Autodesk.Revit.UI.UIApplication app, string paramsJson);
    }

    public class CommandResult
    {
        public static CommandResult Ok(object data) => new CommandResult();
        public static CommandResult Fail(string error) => new CommandResult();
    }
}");

            Assert.True(result.Allowed, result.Error);
        }

        [Fact]
        public void Validate_AllowsLinqToObjectsOperatorsAndQuerySyntax()
        {
            var result = ValidateSource(@"
using System;
using System.Linq;
using System.Collections.Generic;

public class BakedTool_linq_objects
{
    public object Run()
    {
        var items = new List<int> { 3, 1, 2, 2, 5 };
        var ordered = items.Where(x => x > 1).OrderBy(x => x).ThenByDescending(x => x).ToList();
        var grouped = items.GroupBy(x => x % 2).Select(g => g.Key + g.Count()).ToList();
        var lookup = items.ToLookup(x => x % 2);
        var query = (from x in items
                     where x > 1
                     orderby x
                     group x by x % 2 into g
                     select g.Key).FirstOrDefault();
        return new { ordered = ordered.Count, grouped = grouped.Count, lookup = lookup.Count, query };
    }
}");

            Assert.True(result.Allowed, result.Error);
        }

        [Fact]
        public void Validate_RejectsLinqExpressionsQueryableExecuteBypass()
        {
            var result = ValidateSource(@"
using System;
using System.Linq;

public class BakedTool_linq_bypass
{
    public object Run()
    {
        var expr = System.Linq.Expressions.Expression.Property(
            null,
            System.Linq.Expressions.Expression.Constant(typeof(object)).Type,
            ""Name"");
        return new[] { 1 }.AsQueryable().Provider.Execute(expr);
    }
}");

            Assert.False(result.Allowed);
            Assert.StartsWith("SecurityViolation:", result.Error);
        }

        [Theory]
        [InlineData(@"using System.Linq.Expressions; public class T { public object Run() => null; }", "System.Linq.Expressions")]
        [InlineData(@"using E = System.Linq.Expressions.Expression; public class T { public object Run() => E.Constant(1); }", "System.Linq.Expressions")]
        [InlineData(@"using static System.Linq.Queryable; public class T { public object Run() => AsQueryable(new[] { 1 }); }", "System.Linq.Queryable")]
        [InlineData(@"using P = System.Diagnostics.Process[]; public class T { public object Run() => null; }", "System.Diagnostics.Process")]
        [InlineData(@"using System.Linq; public class T { public object Run() => new[] { 1 }.AsQueryable(); }", "System.Linq.Queryable")]
        [InlineData(@"using System.Linq; public class T { public object Run() { IQueryProvider p = null; return p; } }", "System.Linq.IQueryProvider")]
        [InlineData(@"using System.Linq; public class T { public object Run() { IQueryable<int> q = null; return null; } }", "System.Linq.IQueryable")]
        [InlineData(@"using System.Linq; public class T { public object Run(object x) => x is IQueryable<int>; }", "System.Linq.IQueryable")]
        [InlineData(@"using System.Linq; public class T { public object Run(object x) => x as ParallelQuery<int>; }", "System.Linq.ParallelQuery")]
        [InlineData(@"using System.Linq; public class T { public object Run() => new[] { 1 }.AsParallel().ToList(); }", "System.Linq.Parallel")]
        [InlineData(@"using System; using System.Linq; using System.Collections.Generic; public class MyQuery : EnumerableQuery<int> { public MyQuery(IEnumerable<int> e) : base(e) {} } public class T { public object Run() { var q = new MyQuery(new[] { 1, 2 }); var r = new List<int>(); foreach (var item in from x in q where x > 1 select x) r.Add(item); return r; } }", "System.Linq.EnumerableQuery")]
        [InlineData(@"using System; public class MyLazy : Lazy<int> { public MyLazy() : base(() => 1) {} } public class T { public object Run() => new MyLazy(); }", "System.Lazy")]
        [InlineData(@"using Newtonsoft.Json.Linq; public class T { public object Run() => new JObject().ToObject<object>(new()); }", "Newtonsoft.Json.JsonSerializer")]
        public void Validate_RejectsLinqExpressionsQueryableAndParallelLinq(string source, string expected)
        {
            var result = ValidateSource(source);
            AssertDenied(result, expected);
        }

        [Fact]
        public void Validate_RejectsExcessiveGenericNestingDepth()
        {
            var typeExpr = "int";
            for (int i = 0; i < 26; i++)
                typeExpr = $"Box<{typeExpr}>";

            var source = $@"
public class Box<T> {{ }}
public class T
{{
    public object Run()
    {{
        {typeExpr} deep = null;
        return deep;
    }}
}}";

            var result = ValidateSource(source);
            AssertDenied(result, "type nesting depth");
        }

        [Fact]
        public void Validate_AllowsForeachOverArrayStringAndNonGenericEnumerable()
        {
            // Mirrors common Revit/BCL foreach patterns: int[], string (CharEnumerator),
            // and non-generic IEnumerable returning System.Collections.IEnumerator
            // (same shape as Revit ParameterSet and ElementSet).
            var arrayResult = ValidateSource(@"
public class BakedTool_foreach_array
{
    public object Run()
    {
        var total = 0;
        foreach (var n in new[] { 1, 2, 3 })
            total += n;
        return total;
    }
}");
            Assert.True(arrayResult.Allowed, "array foreach: " + arrayResult.Error);

            var stringResult = ValidateSource(@"
public class BakedTool_foreach_string
{
    public object Run()
    {
        var chars = 0;
        foreach (var c in ""abc"")
            chars += c;
        return chars;
    }
}");
            Assert.True(stringResult.Allowed, "string foreach: " + stringResult.Error);

            var nonGenericResult = ValidateSource(@"
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

public class FakeParameterSet : System.Collections.IEnumerable
{
    private readonly List<object> _items = new List<object> { ""a"", ""b"" };
    public System.Collections.IEnumerator GetEnumerator() => _items.GetEnumerator();
}

public class BakedTool_foreach_nongeneric
{
    public object Run()
    {
        var items = new List<string>();
        foreach (object p in new FakeParameterSet())
            items.Add(p?.ToString() ?? string.Empty);

        var obj = new JObject { [""count""] = items.Count };
        foreach (var kv in obj)
            items.Add(kv.Key);

        return items.Count;
    }
}");
            Assert.True(nonGenericResult.Allowed, "non-generic IEnumerable foreach: " + nonGenericResult.Error);
        }

        [Fact]
        public void Validate_AllowsLargeLinqHeavyBakedToolWithoutFalseComplexityFailure()
        {
            // 120 LINQ-heavy lines repeatedly reference common symbols; previously ++state.Checks
            // ran before Visited.Add and hit MaxSymbolChecks=8192 around ~100 lines.
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("using System;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using System.Linq;");
            sb.AppendLine("using Newtonsoft.Json.Linq;");
            sb.AppendLine("public class BakedTool_large_linq");
            sb.AppendLine("{");
            sb.AppendLine("    public object Run()");
            sb.AppendLine("    {");
            sb.AppendLine("        var seed = new List<int> { 1, 2, 3, 4, 5 };");
            sb.AppendLine("        var sum = 0;");
            for (int i = 0; i < 120; i++)
            {
                sb.AppendLine($"        var batch{i} = seed.Where(x => x > {i % 3}).Select(x => x + {i}).OrderBy(x => x).ToList(); sum += batch{i}.Count; var j{i} = new JObject {{ [\"k{i}\"] = batch{i}.FirstOrDefault() }};");
            }
            sb.AppendLine("        return sum;");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            var result = ValidateSource(sb.ToString());
            Assert.True(result.Allowed, result.Error);
        }

        private static BakeCompilerPolicyResult ValidateBody(string body)
        {
            return ValidateSource($@"
public class BakedTool_test
{{
    public object Run()
    {{
        {body}
        return null;
    }}
}}");
        }

        private static BakeCompilerPolicyResult ValidateSource(string source)
        {
            return BakeCompilerPolicy.Validate(source, References());
        }

        internal static MetadataReference[] References()
        {
            var assemblies = new[]
            {
                typeof(object).Assembly,
                typeof(Enumerable).Assembly,
                typeof(Queryable).Assembly,
                typeof(System.Linq.Expressions.Expression).Assembly,
                typeof(ParallelEnumerable).Assembly,
                typeof(List<>).Assembly,
                typeof(Console).Assembly,
                typeof(Newtonsoft.Json.Linq.JObject).Assembly,
                typeof(System.Net.Http.HttpClient).Assembly,
            };

            return assemblies
                .Concat(AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location)))
                .GroupBy(a => a.GetName().Name)
                .Select(g => g.OrderByDescending(a => a.GetName().Version).First())
                .Select(a => MetadataReference.CreateFromFile(a.Location))
                .ToArray();
        }

        private static void AssertDenied(BakeCompilerPolicyResult result, string expected)
        {
            Assert.False(result.Allowed);
            Assert.StartsWith("SecurityViolation:", result.Error);
            Assert.Contains(expected, result.Error);
        }
    }

    // Wall-clock bound on the policy itself: under the parallel suite the Roslyn work competes for CPU
    // and took 9-25 s, so this test runs alone in a non-parallel collection with the same 5 s bound.
    [CollectionDefinition("TimingSensitive", DisableParallelization = true)]
    public class TimingSensitiveCollection { }

    [Collection("TimingSensitive")]
    public class BakeCompilerPolicyTimingTests
    {
        [Fact]
        public void Validate_CompletesQuicklyOnGenericDagAndRecursiveTypes()
        {
            // Chained Pair<X, X> builds a depth-18 generic DAG (2^18 = 262,144 leaves if unmemoized,
            // which would exceed MaxSymbolChecks = 8192 unless memoized in ValidationState.Visited).
            var lines = new System.Text.StringBuilder();
            lines.AppendLine("using System.Collections.Generic;");
            lines.AppendLine("public class Pair<A, B> { }");
            lines.AppendLine("public class SelfNode { public SelfNode Next; }");
            lines.AppendLine("public class T {");
            lines.AppendLine("    static Pair<X, X> Dup<X>(X x) => null;");
            lines.AppendLine("    public object Run() {");
            lines.AppendLine("        var a0 = 0;");
            for (int i = 1; i <= 18; i++)
                lines.AppendLine($"        var a{i} = Dup(a{i - 1});");
            lines.AppendLine("        return new SelfNode();");
            lines.AppendLine("    }");
            lines.AppendLine("}");

            // Build references before timing: References() wraps every assembly loaded in the test
            // process, so its cost grows with the rest of the suite and is not the policy under test.
            var references = BakeCompilerPolicyTests.References();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = BakeCompilerPolicy.Validate(lines.ToString(), references);
            sw.Stop();

            Assert.True(result.Allowed, result.Error);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "Validation took too long: " + sw.Elapsed);
        }
    }
}
