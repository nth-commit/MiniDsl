using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// A compiler with [GeneratedCompilerRoot]s: Roots holds a value for each start, a compile of a
    /// root gives its result type, a file name picks a root by its Extension, and the parser writes
    /// ExtensionOf from them.
    /// </summary>
    public class RootsTests
    {
        private const string Grammar = """
            QueryDoc  ::= Clause ( ';' Clause )*
            Clause    ::= 'from' Name | 'where' Name
            ReportDoc ::= Line ( NEWLINE Line )*
            Line      ::= 'title' Name | 'query' QueryDoc
            Name      ::= [a-z]+
            """;

        /// <summary>A query binds to its clauses' count, a report to its lines' count. The parser writes no ExtensionOf.</summary>
        private const string Source = """
            using System.Linq;
            using MiniDsl;

            namespace Demo
            {
                public sealed record BoundQuery(int Clauses);

                public sealed record BoundReport(int Lines);

                public union BoundNode(BoundQuery, BoundReport);

                [GeneratedLexer("demo.ebnf", Terminals = new[] { "NEWLINE", "Name" })]
                public static partial class DemoLexer
                {
                }

                [GeneratedParser(typeof(DemoLexer), Starts = new[] { "QueryDoc", "ReportDoc" })]
                public static partial class DemoParser
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(DemoLexer.Token token) => null;
                }

                [GeneratedCompiler(typeof(DemoParser), Binds = typeof(BoundNode), BindingUnits = new[] { "QueryDoc", "ReportDoc" })]
                ROOTS
                public static partial class DemoCompiler
                {
                    private static partial Bound<BoundNode> Process(BindingUnit unit, Binding binding) => unit switch
                    {
                        DemoParser.QueryDocSyntax query => Bound<BoundNode>.Of(new BoundQuery(query.Clauses.Count)),
                        DemoParser.ReportDocSyntax report => Bound<BoundNode>.Of(new BoundReport(report.Lines.Count)),
                        _ => Bound<BoundNode>.Failed,
                    };

                    public static int Query(string text) => Compile(text, Roots.QueryDoc).Value!.Clauses;

                    public static string ByName(string text, string fileName)
                    {
                        var result = Compile(text, fileName, false);
                        return result.Value switch
                        {
                            BoundQuery query => $"query {query.Clauses}",
                            BoundReport report => $"report {report.Lines}",
                            _ => string.Join(" | ", result.Problems.Select(p => p.Message)),
                        };
                    }

                    public static string Endings() => string.Join(" ", DemoParser.Extensions);
                }
            }
            """;

        private const string Roots = """
            [GeneratedCompilerRoot("QueryDoc", typeof(BoundQuery), Extension = ".query.demo")]
                [GeneratedCompilerRoot("ReportDoc", typeof(BoundReport), Extension = ".report.demo")]
            """;

        [Fact]
        public void Compiles_a_root_to_its_result_type()
        {
            Assert.Equal(2, Run("Query", "from orders; where open"));
        }

        [Fact]
        public void Picks_the_root_by_the_file_name()
        {
            Assert.Equal("query 1", Run("ByName", "from orders", "a.query.demo"));
            Assert.Equal("report 2", Run("ByName", "title sales\nquery from orders", "a.report.demo"));
            Assert.Equal("a.demo isn't a file DemoParser reads: its name must end in .query.demo or .report.demo", Run("ByName", "from orders", "a.demo"));
        }

        [Fact]
        public void Writes_ExtensionOf_from_the_roots()
        {
            Assert.Equal(".query.demo .report.demo", Run("Endings"));
        }

        [Fact]
        public void Rejects_a_root_with_the_wrong_result_type()
        {
            var (compilation, diagnostics) = Generate(Roots, "public static BoundReport Wrong(string text) => DemoCompiler.Compile<BoundReport>(text, DemoCompiler.Roots.QueryDoc).Value!;");
            Assert.Empty(diagnostics);
            Assert.Contains(compilation.GetDiagnostics(), d => d.Id == "CS1503");
        }

        [Fact]
        public void Hides_the_compiles_where_the_start_and_type_are_apart()
        {
            var (compilation, _) = Generate(Roots, "", "namespace Demo { public static class Caller { public static object Old(string text) => DemoCompiler.Compile<BoundQuery>(text, DemoParser.Start.QueryDoc, false); } }");
            Assert.Contains(compilation.GetDiagnostics(), d => d.Id is "CS0122" or "CS1503");
        }

        [Theory]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))]", "PG028: The parser's start ReportDoc has no [GeneratedCompilerRoot]; give each start one, or none")]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))] [GeneratedCompilerRoot(\"ReportDoc\", typeof(BoundReport))] [GeneratedCompilerRoot(\"Clause\", typeof(BoundQuery))]", "PG027: [GeneratedCompilerRoot] names Clause, which isn't one of the parser's Starts")]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery), Extension = \".demo\")] [GeneratedCompilerRoot(\"ReportDoc\", typeof(BoundReport), Extension = \".DEMO\")]", "PG029: [GeneratedCompilerRoot]s QueryDoc and ReportDoc have the same Extension, .DEMO")]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery), Extension = \".q\")] [GeneratedCompilerRoot(\"ReportDoc\", typeof(BoundReport))]", "PG031: [GeneratedCompilerRoot] ReportDoc has no Extension, and another root has one; give every root one, or none")]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))] [GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))] [GeneratedCompilerRoot(\"ReportDoc\", typeof(BoundReport))]", "PG032: [GeneratedCompilerRoot] names QueryDoc twice")]
        public void Reports_roots_that_dont_fit_the_starts(string roots, string expected)
        {
            Assert.Contains(expected, Generate(roots, "").Diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        private static object Run(string method, params object[] arguments)
        {
            var (compilation, diagnostics) = Generate(Roots, "");
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            var context = new AssemblyLoadContext("roots", isCollectible: true);
            try
            {
                stream.Position = 0;
                return context.LoadFromStream(stream).GetType("Demo.DemoCompiler")!.GetMethod(method)!.Invoke(null, arguments)!;
            }
            finally
            {
                context.Unload();
            }
        }

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string roots, string extra, string? caller = null)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var source = Source.Replace("ROOTS", roots).Replace("public static string Endings()", extra + "\n        public static string Endings()");
            Compilation compilation = CSharpCompilation.Create(
                "Roots",
                new[] { CSharpSyntaxTree.ParseText(source, parse) }.Concat(caller == null ? new SyntaxTree[0] : new[] { CSharpSyntaxTree.ParseText(caller, parse) }),
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(new[] { new ParserGenerator().AsSourceGenerator() }, ImmutableArray.Create<AdditionalText>(new Text("/demo/demo.ebnf", Grammar)), parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out var diagnostics);
            return (compilation, diagnostics);
        }

        private sealed class Text : AdditionalText
        {
            private readonly string _text;

            public Text(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }
    }
}
