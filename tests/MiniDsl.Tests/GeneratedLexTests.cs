using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// The Lex the generator writes when the grammar has a production for every terminal: the
    /// longest token at each place, with spaces skipped and NEWLINE between lines.
    /// </summary>
    public class GeneratedLexTests
    {
        private const string Grammar = """
            List   ::= Item ( NEWLINE Item )*
            Item   ::= 'let' Name '=' Value | 'print' Value | Value '=>' Value | Value '==' Value
            Value  ::= Name | Number | String

            Name   ::= Letter ( Letter | Digit | '_' )*
            Number ::= Digit+ ( '.' Digit+ )?
            String ::= '"' [^"#xA]* '"'
            Letter ::= [a-zA-Z]
            Digit  ::= [0-9]
            """;

        /// <summary>A lexer of the grammar, with Show, which gives the tokens Lex reads and the problems it reports.</summary>
        private const string Lexer = """
            using System.Linq;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("demo.ebnf", Terminals = new[] { TERMINALS })]
                public static partial class DemoLexer
                {
                    public static string Show(string text)
                    {
                        var problems = new Problems();
                        var tokens = Lex(text, problems).Select(t => $"{t.Kind} '{t.Text.Replace("\n", "\\n")}' {t.Span.Start}");
                        return string.Join(" | ", tokens.Concat(problems.Reported.Select(p => $"{p.Span.Start}: {p.Message}")));
                    }

                    LEX
                }

                PARSER
            }
            """;

        /// <summary>A grammar of names, each with a block of names indented under it.</summary>
        private const string Outline = """
            File  ::= Item ( NEWLINE Item )*
            Item  ::= Name Block?
            Block ::= INDENT Item ( NEWLINE Item )* DEDENT

            Name  ::= [a-z]+
            """;

        private const string OutlineTerminals = "\"Name\", \"NEWLINE\", \"INDENT\", \"DEDENT\"";

        /// <summary>A parser of the outline, with Check, which gives what it reports.</summary>
        private const string OutlineParser = """
            [GeneratedParser(typeof(DemoLexer))]
                public static partial class DemoParser
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(DemoLexer.Token token) => null;

                    public static string Check(string text)
                    {
                        var problems = new Problems();
                        var diagnostics = Parse(text, problems).Diagnostics.Select(d => d.ToString());
                        return string.Join(" | ", problems.Reported.Select(p => $"{p.Span}: {p.Message}").Concat(diagnostics));
                    }
                }
            """;

        private const string Terminals = "\"Name\", \"Number\", \"String\", \"NEWLINE\"";

        /// <summary>A keyword wins a tie with a terminal; a longer terminal wins over a keyword.</summary>
        [Fact]
        public void Reads_the_longest_token()
        {
            Assert.Equal(
                "Keyword 'let' 0 | Name 'letter_2' 4 | Punctuation '=' 13 | Number '12.5' 15 | EndOfFile '' 19",
                Show("let letter_2 = 12.5"));
        }

        [Fact]
        public void Reads_the_longest_punctuation()
        {
            Assert.Equal(
                "Name 'a' 0 | Punctuation '=>' 1 | Name 'b' 3 | Newline '\\n' 4 | Name 'c' 5 | Punctuation '==' 6 | Name 'd' 8 | EndOfFile '' 9",
                Show("a=>b\nc==d"));
        }

        /// <summary>A class of what a string can't hold: [^"#xA] stops at a quote and at the end of a line.</summary>
        [Fact]
        public void Reads_a_terminal_from_a_class_of_excluded_characters()
        {
            Assert.Equal(
                "Keyword 'print' 0 | String '\"a = b\"' 6 | EndOfFile '' 13",
                Show("print \"a = b\""));
            Assert.Equal(
                "Keyword 'print' 0 | Error '\"' 6 | Name 'a' 7 | Newline '\\n' 8 | Name 'b' 9 | Error '\"' 10 | EndOfFile '' 11 | 6: Can't read '\"' | 10: Can't read '\"'",
                Show("print \"a\nb\""));
        }

        /// <summary>
        /// NEWLINE comes once between two lines that hold tokens, at the first line break between
        /// them: not before the first line, nor after the last, nor once for each blank line.
        /// </summary>
        [Fact]
        public void Puts_a_newline_between_lines_with_tokens()
        {
            Assert.Equal(
                "Keyword 'print' 3 | Name 'a' 9 | Newline '\\n' 10 | Keyword 'print' 16 | Name 'b' 22 | EndOfFile '' 26",
                Show("\n\t\nprint a\n \r\n\t\nprint b\r\n\n"));
        }

        /// <summary>
        /// A run of characters nothing reads is one error, up to a space or a place a token starts.
        /// A literal only a lexical production quotes, such as the '.' of Number, isn't punctuation.
        /// </summary>
        [Fact]
        public void Reports_a_run_it_cannot_read_once()
        {
            Assert.Equal(
                "Keyword 'print' 0 | Error '?.?' 6 | Name 'b' 9 | Error '#' 11 | Number '1' 12 | EndOfFile '' 13 | 6: Can't read '?.?' | 11: Can't read '#'",
                Show("print ?.?b #1"));
        }

        /// <summary>Without NEWLINE among the terminals, a line break is only space.</summary>
        [Fact]
        public void Skips_line_breaks_without_NEWLINE()
        {
            Assert.Equal(
                "Keyword 'print' 0 | Name 'a' 6 | Keyword 'print' 8 | EndOfFile '' 13",
                Show("print a\nprint", "\"Name\", \"Number\", \"String\"", "List ::= Item+\n" + Grammar.Substring(Grammar.IndexOf("Item   ::=", System.StringComparison.Ordinal))));
        }

        /// <summary>A class that writes Lex keeps its own, though the generator could write one.</summary>
        [Fact]
        public void Keeps_a_Lex_the_class_writes()
        {
            Assert.Equal(
                "EndOfFile '' 0",
                Show(
                    "print a",
                    lex: """
                        public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) =>
                            new[] { new Token(TokenKind.EndOfFile, "", new Span(0, 0)) };
                        """));
        }

        /// <summary>
        /// When the generator can't write Lex, it declares it for the class to write, and says
        /// why in its docs.
        /// </summary>
        [Theory]
        [InlineData(Terminals + ", \"Word\"", "", "the grammar has no production for the terminal Word")]
        [InlineData(Terminals + ", \"INDENT\"", "", "it makes INDENT, DEDENT and NEWLINE together, and the terminals don't list DEDENT")]
        [InlineData("\"Name\", \"Number\", \"String\", \"INDENT\", \"DEDENT\"", "List ::= Item+\n", "it makes INDENT, DEDENT and NEWLINE together, and the terminals don't list NEWLINE")]
        [InlineData(Terminals, "Digit ::= Digit2\n", "the terminal Name's production refers to Digit2, which the grammar doesn't define")]
        [InlineData(Terminals, "Letter ::= [a-z] Letter?\n", "the terminal Name's production refers to itself, through Letter &gt; Letter")]
        [InlineData(Terminals, "String ::= #x1F600\n", "the terminal String's production holds #x1F600, past the characters a .NET pattern reads one by one")]
        public void Declares_Lex_when_it_cannot_write_it(string terminals, string replace, string reason)
        {
            var grammar = Grammar;
            if (replace.Length > 0)
            {
                var name = replace.Substring(0, replace.IndexOf(' '));
                var lines = grammar.Split('\n').Select(l => l.StartsWith(name + " ", System.StringComparison.Ordinal) ? replace.TrimEnd('\n') : l);
                grammar = string.Join("\n", lines);
            }

            var (compilation, diagnostics) = Generate(terminals, grammar, "");
            Assert.Empty(diagnostics.Select(d => d.ToString()));

            var lexer = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("DemoLexer.Tokens.g.cs", System.StringComparison.Ordinal)).ToString();
            Assert.Contains("static partial global::System.Collections.Generic.IReadOnlyList<Token> Lex(", lexer);
            Assert.Contains($"but {reason}.</remarks>", lexer);
            Assert.Contains(compilation.GetDiagnostics(), d => d.Id == "CS8795");
        }

        /// <summary>
        /// A line indented deeper than the one before opens a block with INDENT, in place of
        /// NEWLINE. A line less indented closes blocks with DEDENT, before its NEWLINE, and the end
        /// of the file closes the rest.
        /// </summary>
        [Fact]
        public void Opens_and_closes_blocks_by_indentation()
        {
            Assert.Equal(
                "Name 'a' 0 | Indent '' 4 | Name 'b' 4 | Indent '' 10 | Name 'c' 10 | Dedent '' 11 | Newline '\\n' 11 | Name 'd' 14 | "
                    + "Dedent '' 15 | Newline '\\n' 15 | Name 'e' 16 | Indent '' 20 | Name 'f' 20 | Dedent '' 21 | EndOfFile '' 21",
                Show("a\n  b\n    c\n  d\ne\n  f", OutlineTerminals, Outline));
        }

        /// <summary>A blank line, or one of spaces, opens and closes nothing.</summary>
        [Fact]
        public void Skips_blank_lines_in_layout()
        {
            Assert.Equal(
                "Name 'a' 0 | Indent '' 12 | Name 'b' 12 | Dedent '' 13 | EndOfFile '' 13",
                Show("a\n\n      \n  b", OutlineTerminals, Outline));
        }

        /// <summary>A line whose layout can't be read is reported, and gets an Error token so the parser doesn't report it again.</summary>
        [Theory]
        [InlineData("  a", "Name 'a' 2 | EndOfFile '' 3 | 0: The first line must not be indented")]
        [InlineData("a\n\tb", "Name 'a' 0 | Indent '' 3 | Error '' 3 | Name 'b' 3 | Dedent '' 4 | EndOfFile '' 4 | 2: Indent with spaces, not tabs")]
        [InlineData(
            "a\n    b\n  c",
            "Name 'a' 0 | Indent '' 6 | Name 'b' 6 | Dedent '' 7 | Newline '\\n' 7 | Error '' 10 | Name 'c' 10 | EndOfFile '' 11 | 8: This line's indentation matches no enclosing line")]
        public void Reports_layout_it_cannot_read(string text, string expected)
        {
            Assert.Equal(expected, Show(text, OutlineTerminals, Outline));
        }

        /// <summary>The parser reads the layout tokens as the grammar places them, and reports a line out of place once.</summary>
        [Theory]
        [InlineData("a\n  b\n    c\n  d\ne\n  f\n", "")]
        [InlineData("a\n    b\n  c", "[8..10): This line's indentation matches no enclosing line")]
        public void Parses_the_layout(string text, string expected)
        {
            var (compilation, diagnostics) = Generate(OutlineTerminals, Outline, "", OutlineParser);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Equal(expected, Invoke(compilation, "Demo.DemoParser", "Check", text));
        }

        /// <summary>The problems after the tokens, for a test that reads them apart.</summary>
        private static string Reorder(string shown)
        {
            var parts = shown.Split(" | ");
            return string.Join(" | ", parts.Where(p => !p.Contains(": ")).Concat(parts.Where(p => p.Contains(": "))));
        }

        /// <summary>What the generated lexer reads in <paramref name="text"/>: its tokens, then its problems.</summary>
        private static string Show(string text, string terminals = Terminals, string grammar = Grammar, string lex = "") =>
            Reorder(Run(terminals, grammar, lex, text));

        private static string Run(string terminals, string grammar, string lex, string text)
        {
            var (compilation, diagnostics) = Generate(terminals, grammar, lex);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            return Invoke(compilation, "Demo.DemoLexer", "Show", text);
        }

        /// <summary>Runs a static method of the compiled code that takes the text and gives a string.</summary>
        private static string Invoke(Compilation compilation, string type, string method, string text)
        {
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));

            var context = new AssemblyLoadContext("lexer", isCollectible: true);
            try
            {
                stream.Position = 0;
                var run = context.LoadFromStream(stream).GetType(type)!.GetMethod(method)!;
                return (string)run.Invoke(null, new object[] { text })!;
            }
            finally
            {
                context.Unload();
            }
        }

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string terminals, string grammar, string lex, string parser = "")
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "Lexer",
                new[] { CSharpSyntaxTree.ParseText(Lexer.Replace("TERMINALS", terminals).Replace("LEX", lex).Replace("PARSER", parser), parse) },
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
