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
    /// A compiler with [GeneratedCompilerRoot]s: Roots holds a value for each of the parser's roots, a compile of a
    /// root gives its result type, and CompileAny takes any root.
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

        /// <summary>A query binds to its clauses' count, a report to its lines' count.</summary>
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

                [GeneratedParser(typeof(DemoLexer), Roots = new[] { "QueryDoc", "ReportDoc" })]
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

                    public static string Any(string text, bool isReport)
                    {
                        var result = CompileAny(text, isReport ? Roots.ReportDoc : Roots.QueryDoc, false);
                        return result.Value switch
                        {
                            BoundQuery query => $"query {query.Clauses}",
                            BoundReport report => $"report {report.Lines}",
                            _ => string.Join(" | ", result.Problems.Select(p => p.Message)),
                        };
                    }

                    public static string Expected(string text) => string.Join(" ", ExpectedAt(text, 0, Roots.ReportDoc));
                }
            }
            """;

        private const string Roots = """
            [GeneratedCompilerRoot("QueryDoc", typeof(BoundQuery))]
                [GeneratedCompilerRoot("ReportDoc", typeof(BoundReport))]
            """;

        [Fact]
        public void Compiles_a_root_to_its_result_type()
        {
            Assert.Equal(2, Run("Query", "from orders; where open"));
        }

        [Fact]
        public void Compiles_any_root()
        {
            Assert.Equal("query 1", Run("Any", "from orders", false));
            Assert.Equal("report 2", Run("Any", "title sales\nquery from orders", true));
        }

        [Fact]
        public void Completes_as_a_root()
        {
            Assert.Equal("'title' 'query'", Run("Expected", ""));
        }

        [Fact]
        public void Rejects_a_root_with_the_wrong_result_type()
        {
            var (compilation, diagnostics) = Generate(Roots, "public static BoundReport Wrong(string text) => DemoCompiler.Compile<BoundReport>(text, DemoCompiler.Roots.QueryDoc).Value!;");
            Assert.Empty(diagnostics);
            Assert.Contains(compilation.GetDiagnostics(), d => d.Id == "CS1503");
        }

        [Fact]
        public void Hides_the_compiles_where_the_root_and_type_are_apart()
        {
            var (compilation, _) = Generate(Roots, "", "namespace Demo { public static class Caller { public static object Old(string text) => DemoCompiler.Compile<BoundQuery>(text, DemoParser.Root.QueryDoc, false); } }");
            Assert.Contains(compilation.GetDiagnostics(), d => d.Id is "CS0122" or "CS1503");
        }

        [Fact]
        public void Names_the_roots_of_the_parser_and_compiler_beside_a_using_static_of_both()
        {
            var (compilation, diagnostics) = Generate(Roots, "", """
                using static Demo.DemoParser;
                using static Demo.DemoCompiler;
                namespace Demo
                {
                    public static class Caller
                    {
                        public static BoundQuery? Compiled(string text) => DemoCompiler.Compile(text, Roots.QueryDoc).Value;
                        public static Result Parsed(string text) => DemoParser.Parse(text, new DemoLexer.Problems(), Root.QueryDoc);
                        public static int Count => AllRoots.Count;
                    }
                }
                """);
            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        [Theory]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))]", "PG028: The parser's root ReportDoc has no [GeneratedCompilerRoot]; give each root one, or none")]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))] [GeneratedCompilerRoot(\"ReportDoc\", typeof(BoundReport))] [GeneratedCompilerRoot(\"Clause\", typeof(BoundQuery))]", "PG027: [GeneratedCompilerRoot] names Clause, which isn't one of the parser's Roots")]
        [InlineData("[GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))] [GeneratedCompilerRoot(\"QueryDoc\", typeof(BoundQuery))] [GeneratedCompilerRoot(\"ReportDoc\", typeof(BoundReport))]", "PG032: [GeneratedCompilerRoot] names QueryDoc twice")]
        public void Reports_roots_that_dont_fit_the_parsers(string roots, string expected)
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
            var source = Source.Replace("ROOTS", roots).Replace("public static string Expected(string text)", extra + "\n        public static string Expected(string text)");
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
