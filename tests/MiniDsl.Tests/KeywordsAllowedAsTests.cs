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
    /// A parser with KeywordsAllowedAs: where the grammar expects one of those terminals, a keyword
    /// whose text the terminal's production matches is read as that terminal, and the choices
    /// that can then start alike are decided by lookahead or reported.
    /// </summary>
    public class KeywordsAllowedAsTests
    {
        /// <summary>
        /// An entry counts a name, or names a value; a value counts a name, or is one. 'count' is a
        /// keyword, and with KeywordsAllowedAs also a name.
        /// </summary>
        private const string Grammar = """
            Shop  ::= Entry ( NEWLINE Entry )*
            Entry ::= 'count' Name | Name '=' Value
            Value ::= 'count' Name | Name
            Name  ::= [a-z]+
            """;

        /// <summary>A generated lexer and a parser, with Show, which gives each leaf and the problems.</summary>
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

                    public static string Show(string text)
                    {
                        var result = Parse(text, new DemoLexer.Problems());
                        var leaves = Leaves(result.Root).Select(l => $"{l.Terminal} {l.Token.Kind} '{l.Token.Text}'");
                        return string.Join(" | ", leaves.Concat(result.Diagnostics.Select(d => $"{d.Span}: {d.Message}")));
                    }

                    private static IEnumerable<Leaf> Leaves(Element element) => element switch
                    {
                        Node node => node.Children.SelectMany(Leaves),
                        Leaf leaf when leaf.Terminal != "NEWLINE" => new[] { leaf },
                        _ => Enumerable.Empty<Leaf>(),
                    };
                }
            }
            """;

        private const string Allowed = ", KeywordsAllowedAs = new[] { \"Name\" }";

        [Fact]
        public void Reads_a_keyword_only_as_a_keyword_without_it()
        {
            Assert.Equal("'count' Keyword 'count' |  Punctuation '=' |  Name 'x' | [6..7): Expected Name, found '='", Show("", "count = x"));
        }

        [Fact]
        public void Reads_a_keyword_as_a_name_where_the_grammar_expects_one()
        {
            Assert.Equal(
                "Name Name 'count' | '=' Punctuation '=' | 'count' Keyword 'count' | Name Name 'x' | " +
                "'count' Keyword 'count' | Name Name 'count' | " +
                "Name Name 'n' | '=' Punctuation '=' | Name Name 'count'",
                Show(Allowed, "count = count x\ncount count\nn = count"));
        }

        [Fact]
        public void Recovers_and_labels_errors_as_without_it()
        {
            Assert.Equal(
                "Name Name 'n' | '=' Punctuation '=' |  Punctuation '=' | " +
                "Name Name 'count' | '=' Punctuation '=' | Name Name 'count' | " +
                " Punctuation '=' |  Name 'x' | " +
                "[4..5): Expected 'count' or Name, found '=' | [20..21): Expected 'count' or Name, found '='",
                Show(Allowed, "n = =\ncount = count\n= x"));
        }

        [Fact]
        public void Reports_a_choice_that_lookahead_cant_decide_once_keywords_are_names()
        {
            var diagnostics = Diagnostics(Allowed, "Shop ::= 'count' | Name\nName ::= [a-z]+\n");
            Assert.Equal(
                new[] { "PG003: demo.ebnf, looking 4 tokens ahead: Shop: 'count' | Name: both start 'count'" },
                diagnostics);
        }

        [Fact]
        public void Reports_an_entry_that_isnt_a_terminal_with_a_production()
        {
            var diagnostics = Diagnostics(", KeywordsAllowedAs = new[] { \"Entry\", \"NEWLINE\" }", Grammar);
            Assert.Equal(
                new[]
                {
                    "PG022: KeywordsAllowedAs names Entry, which isn't a terminal with a lexical production",
                    "PG022: KeywordsAllowedAs names NEWLINE, which isn't a terminal with a lexical production",
                },
                diagnostics);
        }

        [Fact]
        public void Allows_only_the_keywords_the_terminals_production_matches()
        {
            var diagnostics = Diagnostics(Allowed, "Shop ::= Name ( 'count2' Name )?\nName ::= [a-z]+\n");
            Assert.Empty(diagnostics);
        }

        private static string Show(string options, string text)
        {
            var (compilation, diagnostics) = Generate(options, Grammar);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            var context = new AssemblyLoadContext("keywords", isCollectible: true);
            try
            {
                stream.Position = 0;
                var show = context.LoadFromStream(stream).GetType("Demo.DemoParser")!.GetMethod("Show")!;
                return (string)show.Invoke(null, new object[] { text })!;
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
            if (!grammar.Contains("NEWLINE"))
            {
                source = source.Replace("\"NEWLINE\", ", "");
            }

            Compilation compilation = CSharpCompilation.Create(
                "Keywords",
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
