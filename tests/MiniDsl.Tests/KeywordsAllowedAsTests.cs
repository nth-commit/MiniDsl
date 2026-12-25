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

        /// <summary>
        /// Where lookahead can't tell a keyword's own option from a terminal it stands for, the
        /// keyword is read as itself; any other name still goes to the terminal's option.
        /// </summary>
        [Fact]
        public void Reads_a_keyword_as_its_own_option_where_lookahead_cant_decide()
        {
            const string grammar = "Shop ::= Entry ( NEWLINE Entry )*\nEntry ::= 'count' | Name\nName ::= [a-z]+\n";
            Assert.Empty(Diagnostics(Allowed, grammar));
            Assert.Equal("'count' Keyword 'count' | Name Name 'n'", Show(Allowed, "count\nn", grammar));
        }

        /// <summary>A choice lookahead decides is read as it was: the keyword's place is the one the tokens after it fit.</summary>
        [Fact]
        public void Leaves_a_choice_lookahead_decides_as_it_was()
        {
            // Entry ::= 'count' Name | Name '=' Value: 'count' followed by '=' is the name of an assignment.
            Assert.Equal(
                "Name Name 'count' | '=' Punctuation '=' | Name Name 'x' | 'count' Keyword 'count' | Name Name 'n'",
                Show(Allowed, "count = x\ncount n"));
        }

        [Fact]
        public void Reports_a_choice_the_keywords_own_option_leaves_undecided()
        {
            var diagnostics = Diagnostics(Allowed, "Shop ::= 'count' | Name | Label\nLabel ::= Name\nName ::= [a-z]+\n");
            Assert.Equal(
                new[] { "PG003: demo.ebnf, looking 4 tokens ahead: Shop: Name | Label: both start Name" },
                diagnostics);
        }

        [Fact]
        public void Reports_an_entry_that_isnt_a_terminal_with_a_production()
        {
            var diagnostics = Diagnostics(", KeywordsAllowedAs = new[] { \"Shop\", \"NEWLINE\" }", "Shop ::= Entry ( NEWLINE Entry )*\nEntry ::= 'count' Name\nName ::= [a-z]+\n");
            Assert.Equal(
                new[]
                {
                    "PG025: KeywordsAllowedAs names Shop, which isn't a terminal with a lexical production, or a production that reads one",
                    "PG025: KeywordsAllowedAs names NEWLINE, which isn't a terminal with a lexical production, or a production that reads one",
                },
                diagnostics);
        }

        [Fact]
        public void Allows_only_the_keywords_the_terminals_production_matches()
        {
            var diagnostics = Diagnostics(Allowed, "Shop ::= Name ( 'count2' Name )?\nName ::= [a-z]+\n");
            Assert.Empty(diagnostics);
        }

        /// <summary>
        /// Keys as a YAML mapping reads them: a key the grammar knows, or any other word, which
        /// Unknown reads so a binder can say so. A key's value is words, keywords too.
        /// </summary>
        private const string Mapping = """
            Map     ::= Entry ( NEWLINE Entry )*
            Entry   ::= 'field' Scalar | 'count' Label | Unknown
            Unknown ::= Name Scalar?
            Scalar  ::= Name+
            Label   ::= Name
            Name    ::= [a-z]+
            """;

        private const string InValues = ", KeywordsAllowedAs = new[] { \"Scalar\", \"Label\" }";

        [Fact]
        public void Reads_a_keyword_as_a_name_only_inside_the_productions_it_names()
        {
            Assert.Equal(
                "'field' Keyword 'field' | Name Name 'count' | Name Name 'field' | " +
                "'count' Keyword 'count' | Name Name 'field' | " +
                "Name Name 'limt' | Name Name 'x'",
                Show(InValues, "field count field\ncount field\nlimt x", Mapping));
        }

        [Fact]
        public void Reads_a_keyword_where_a_production_outside_them_expects_a_name_as_a_keyword()
        {
            // Unknown's key isn't inside Scalar or Label, so 'field' there is the known key.
            Assert.Equal(
                "'field' Keyword 'field' | [5..5): Expected Name, found the end of the input",
                Show(InValues, "field", Mapping));
        }

        /// <summary>
        /// Keys of two mappings, each with a catch-all that reads any key as a name: a key of the
        /// mapping is its option, and any other key, a keyword of the other mapping too, is Unknown's.
        /// </summary>
        private const string Mappings = """
            Doc      ::= Entry ( NEWLINE Entry )*
            Entry    ::= 'field' Name | 'sort' Order | Unknown
            Order    ::= 'asc' | 'desc' | Unknown
            Unknown  ::= Name Name?
            Name     ::= [a-z]+
            """;

        [Fact]
        public void Reads_a_catch_all_beside_keyed_options()
        {
            Assert.Empty(Diagnostics(", KeywordsAllowedAs = new[] { \"Unknown\" }", Mappings));
            Assert.Empty(Diagnostics(Allowed, Mapping));
            Assert.Empty(Diagnostics(InValues, Mapping));
        }

        [Fact]
        public void Gives_a_keyword_its_own_option_and_the_catch_all_every_other_name()
        {
            // 'field' and 'sort' are Entry's options; 'asc' is a keyword Entry has no option for, and limt is no keyword.
            Assert.Equal(
                "'field' Keyword 'field' | Name Name 'x' | 'sort' Keyword 'sort' | 'asc' Keyword 'asc' | " +
                "Name Name 'asc' | Name Name 'x' | Name Name 'limt' | 'sort' Keyword 'sort' | Name Name 'field' | Name Name 'x'",
                Show(", KeywordsAllowedAs = new[] { \"Unknown\" }", "field x\nsort asc\nasc x\nlimt\nsort field x", Mappings));
        }

        [Fact]
        public void Reports_a_production_that_reads_no_terminal_with_a_production()
        {
            Assert.Equal(
                new[] { "PG025: KeywordsAllowedAs names Entry, which isn't a terminal with a lexical production, or a production that reads one" },
                Diagnostics(", KeywordsAllowedAs = new[] { \"Entry\" }", Mapping));
        }

        private static string Show(string options, string text, string grammar = Grammar)
        {
            var (compilation, diagnostics) = Generate(options, grammar);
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
