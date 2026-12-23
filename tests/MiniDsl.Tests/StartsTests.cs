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
    /// A parser with Starts: a whole input can be any of them, a compile with a file name reads the
    /// start whose ending, by ExtensionOf, the name has, and rejects a name with none.
    /// </summary>
    public class StartsTests
    {
        /// <summary>A query is clauses; a report is lines, and a line can hold a query.</summary>
        private const string Grammar = """
            QueryDoc  ::= Clause ( ';' Clause )*
            Clause    ::= 'from' Name | 'where' Name
            ReportDoc ::= Line ( NEWLINE Line )*
            Line      ::= 'title' Name | 'query' QueryDoc
            Name      ::= [a-z]+
            """;

        /// <summary>A lexer, a parser with Starts and ExtensionOf, and a compiler, with Show, which gives the root's kind, each leaf and the problems.</summary>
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
                    EXTENSIONS
                }

                [GeneratedCompiler(typeof(DemoParser))]
                public static partial class DemoCompiler
                {
                    public static string Show(string text, string fileName)
                    {
                        var result = Compile(text, fileName);
                        var root = result.Syntax.Node;
                        var leaves = Leaves(root).Select(l => $"{l.Terminal} '{l.Token.Text}'");
                        return string.Join(" | ", new[] { root.Kind.ToString() }.Concat(leaves).Concat(result.Problems.Select(p => $"{p.Span}: {p.Message}")));
                    }

                    public static string Expected(string text, int offset, DemoParser.Start start) => string.Join(" ", DemoParser.ExpectedAt(text, offset, start));

                    private static IEnumerable<DemoParser.Leaf> Leaves(DemoParser.Element element) => element switch
                    {
                        DemoParser.Node node => node.Children.SelectMany(Leaves),
                        DemoParser.Leaf leaf when leaf.Terminal != "NEWLINE" => new[] { leaf },
                        _ => Enumerable.Empty<DemoParser.Leaf>(),
                    };
                }
            }
            """;

        private const string Starts = ", Starts = new[] { \"QueryDoc\", \"ReportDoc\" }";

        private const string Extensions = """
            private static partial string ExtensionOf(Start start) => start switch
                    {
                        Start.QueryDoc => ".query.demo",
                        Start.ReportDoc => ".report.demo",
                    };
            """;

        [Fact]
        public void Reads_a_file_as_the_start_its_name_ends_with()
        {
            Assert.Equal("QueryDoc | 'from' 'from' | Name 'orders' | ';' ';' | 'where' 'where' | Name 'open'", Show("from orders; where open", "q/Open.query.demo"));
            Assert.Equal(
                "ReportDoc | 'title' 'title' | Name 'sales' | 'query' 'query' | 'from' 'from' | Name 'orders'",
                Show("title sales\nquery from orders", "Sales.REPORT.demo"));
        }

        [Fact]
        public void Reports_what_the_start_doesnt_take()
        {
            Assert.Equal(
                "QueryDoc | 'title' 'title' | Name 'sales' | [0..5): Expected 'from' or 'where', found 'title'",
                Show("title sales", "Sales.query.demo"));
        }

        [Fact]
        public void Rejects_a_file_whose_name_has_no_starts_ending()
        {
            Assert.Equal(
                "QueryDoc | [0..0): sales.demo isn't a file DemoParser reads: its name must end in .query.demo or .report.demo",
                Show("title sales", "/x/sales.demo"));
        }

        [Fact]
        public void Completes_as_the_start()
        {
            Assert.Equal("'from' 'where'", Expected("", 0, 0));
            Assert.Equal("'title' 'query'", Expected("", 0, 1));
        }

        [Fact]
        public void Reads_the_first_production_without_it()
        {
            Assert.Empty(Diagnostics("", "", Grammar));
        }

        [Fact]
        public void Requires_ExtensionOf_with_more_than_one_start()
        {
            var (compilation, diagnostics) = Generate(Starts, "", Grammar);
            Assert.Empty(diagnostics);
            Assert.Contains(compilation.GetDiagnostics(), d => d.Id == "CS8795" && d.GetMessage().Contains("ExtensionOf"));
        }

        [Fact]
        public void Reports_a_start_that_isnt_a_production()
        {
            Assert.Equal(
                new[] { "PG026: Starts names Report, which isn't a production of demo.ebnf", "PG026: Starts names Name, which isn't a production of demo.ebnf" },
                Diagnostics(", Starts = new[] { \"QueryDoc\", \"Report\", \"Name\" }", Extensions, Grammar));
        }

        private static string Show(string text, string fileName) =>
            (string)Run("Show", text, fileName);

        private static string Expected(string text, int offset, int start) =>
            (string)Run("Expected", text, offset, start);

        private static object Run(string method, params object[] arguments)
        {
            var (compilation, diagnostics) = Generate(Starts, Extensions, Grammar);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            var context = new AssemblyLoadContext("starts", isCollectible: true);
            try
            {
                stream.Position = 0;
                var type = context.LoadFromStream(stream).GetType("Demo.DemoCompiler")!;
                var found = type.GetMethod(method)!;
                if (method == "Expected")
                {
                    arguments[2] = System.Enum.ToObject(found.GetParameters()[2].ParameterType, arguments[2]);
                }

                return found.Invoke(null, arguments)!;
            }
            finally
            {
                context.Unload();
            }
        }

        private static string[] Diagnostics(string options, string extensions, string grammar) =>
            Generate(options, extensions, grammar).Diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}").ToArray();

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string options, string extensions, string grammar)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var source = Source.Replace("OPTIONS", options).Replace("EXTENSIONS", extensions);
            if (options.Length == 0)
            {
                // With one start there is no Start enum to compile against.
                source = source.Replace("public static string Expected(string text, int offset, DemoParser.Start start) => string.Join(\" \", DemoParser.ExpectedAt(text, offset, start));", "");
            }

            Compilation compilation = CSharpCompilation.Create(
                "Starts",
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
