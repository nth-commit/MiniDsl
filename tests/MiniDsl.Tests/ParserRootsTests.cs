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
    /// A parser with Roots: a whole input can be any of them, and a compile reads the root it's given.
    /// </summary>
    public class ParserRootsTests
    {
        /// <summary>A query is clauses; a report is lines, and a line can hold a query.</summary>
        private const string Grammar = """
            QueryDoc  ::= Clause ( ';' Clause )*
            Clause    ::= 'from' Name | 'where' Name
            ReportDoc ::= Line ( NEWLINE Line )*
            Line      ::= 'title' Name | 'query' QueryDoc
            Name      ::= [a-z]+
            """;

        /// <summary>A lexer, a parser with Roots, and a compiler, with Show, which gives the root's kind, each leaf and the problems.</summary>
        private const string Source = """
            using System.Collections.Generic;
            using System.Linq;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("demo.ebnf", Terminals = new[] { "NEWLINE", "Name" })]
                public static partial class DemoLexer
                {
                }

                [GeneratedParser(typeof(DemoLexer)OPTIONS)]
                public static partial class DemoParser
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(DemoLexer.Token token) => null;
                }

                [GeneratedCompiler(typeof(DemoParser))]
                public static partial class DemoCompiler
                {
                    public static string Show(string text, DemoParser.Root root)
                    {
                        var result = Compile(text, root);
                        var tree = result.Syntax.Node;
                        var leaves = Leaves(tree).Select(l => $"{l.Terminal} '{l.Token.Text}'");
                        return string.Join(" | ", new[] { tree.Kind.ToString() }.Concat(leaves).Concat(result.Problems.Select(p => $"{p.Span}: {p.Message}")));
                    }

                    public static string Expected(string text, int offset, DemoParser.Root root) => string.Join(" ", DemoParser.ExpectedAt(text, offset, root));

                    private static IEnumerable<DemoParser.Leaf> Leaves(DemoParser.Element element) => element switch
                    {
                        DemoParser.Node node => node.Children.SelectMany(Leaves),
                        DemoParser.Leaf leaf when leaf.Terminal != "NEWLINE" => new[] { leaf },
                        _ => Enumerable.Empty<DemoParser.Leaf>(),
                    };
                }
            }
            """;

        private const string Roots = ", Roots = new[] { \"QueryDoc\", \"ReportDoc\" }";

        [Fact]
        public void Reads_a_text_as_the_root_its_given()
        {
            Assert.Equal("QueryDoc | 'from' 'from' | Name 'orders' | ';' ';' | 'where' 'where' | Name 'open'", Show("from orders; where open", 0));
            Assert.Equal(
                "ReportDoc | 'title' 'title' | Name 'sales' | 'query' 'query' | 'from' 'from' | Name 'orders'",
                Show("title sales\nquery from orders", 1));
        }

        [Fact]
        public void Reports_what_the_root_doesnt_take()
        {
            Assert.Equal(
                "QueryDoc | 'title' 'title' | Name 'sales' | [0..5): Expected 'from' or 'where', found 'title'",
                Show("title sales", 0));
        }

        [Fact]
        public void Completes_as_the_root()
        {
            Assert.Equal("'from' 'where'", Expected("", 0, 0));
            Assert.Equal("'title' 'query'", Expected("", 0, 1));
        }

        [Fact]
        public void Reads_the_first_production_without_it()
        {
            Assert.Empty(Diagnostics("", Grammar));
        }

        [Fact]
        public void Needs_no_file_name_endings_for_more_than_one_root()
        {
            var (compilation, diagnostics) = Generate(Roots, Grammar);
            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        [Fact]
        public void Reports_a_root_that_isnt_a_production()
        {
            Assert.Equal(
                new[] { "PG026: Roots names Report, which isn't a production of demo.ebnf", "PG026: Roots names Name, which isn't a production of demo.ebnf" },
                Diagnostics(", Roots = new[] { \"QueryDoc\", \"Report\", \"Name\" }", Grammar));
        }

        [Fact]
        public void Names_a_keyword_production_Root_beside_the_enum()
        {
            var (compilation, diagnostics) = Generate(Roots, Grammar.Replace("'title' Name", "Root Name") + "\nRoot ::= 'title' | 'heading'\n");
            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.NotNull(compilation.GetTypeByMetadataName("Demo.DemoParser+RootKeyword"));
        }

        private static string Show(string text, int root) =>
            (string)Run("Show", text, root);

        private static string Expected(string text, int offset, int root) =>
            (string)Run("Expected", text, offset, root);

        private static object Run(string method, params object[] arguments)
        {
            var (compilation, diagnostics) = Generate(Roots, Grammar);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            var context = new AssemblyLoadContext("parser-roots", isCollectible: true);
            try
            {
                stream.Position = 0;
                var type = context.LoadFromStream(stream).GetType("Demo.DemoCompiler")!;
                var found = type.GetMethod(method)!;
                var last = arguments.Length - 1;
                arguments[last] = System.Enum.ToObject(found.GetParameters()[last].ParameterType, arguments[last]);

                return found.Invoke(null, arguments)!;
            }
            finally
            {
                context.Unload();
            }
        }

        private static string[] Diagnostics(string options, string grammar) =>
            Generate(options, grammar).Diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}").ToArray();

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string options, string grammar)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var source = Source.Replace("OPTIONS", options);
            if (options.Length == 0)
            {
                // With one root there is no Root enum to compile against.
                source = source.Replace("public static string Expected(string text, int offset, DemoParser.Root root) => string.Join(\" \", DemoParser.ExpectedAt(text, offset, root));", "")
                    .Replace("Show(string text, DemoParser.Root root)", "Show(string text)").Replace("Compile(text, root)", "Compile(text)");
            }

            Compilation compilation = CSharpCompilation.Create(
                "Roots",
                new[] { CSharpSyntaxTree.ParseText(source, parse) },
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(new[] { new ParserGenerator().AsSourceGenerator() }, ImmutableArray.Create<AdditionalText>(new Text("/demo/demo.ebnf", grammar)), parse)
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
