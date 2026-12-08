using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Data.Sqlite;

namespace RvtMcp.Scripting.Net48Payload
{
    /// <summary>Entry points the net48 probe calls by reflection to exercise Roslyn and SQLite without Revit.</summary>
    public static class ProbeEntry
    {
        public static int CompileCode(string code)
        {
            var tree = CSharpSyntaxTree.ParseText(code);
            var compilation = CSharpCompilation.Create(
                "ProbeScript",
                new[] { tree },
                new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            return compilation.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error);
        }

        public static string QuerySqliteVersion()
        {
            using (var conn = new SqliteConnection("Data Source=:memory:"))
            {
                conn.Open();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT sqlite_version()";
                    return (string)cmd.ExecuteScalar();
                }
            }
        }
    }
}
