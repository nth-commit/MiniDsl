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
                [GeneratedLexer("demo.ebnf", Terminals = new[] { TERMINALS }BRACKETSOPTIONS)]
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
                        var problems = new DemoLexer.Problems();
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
        /// A run of characters nothing reads is one Error token, up to a space or a place a token
        /// starts. A line gets one lexical error, its first. A literal only a lexical production
        /// quotes, such as the '.' of Number, isn't punctuation.
        /// </summary>
        [Fact]
        public void Reports_a_run_it_cannot_read_once()
        {
            Assert.Equal(
                "Keyword 'print' 0 | Error '?.?' 6 | Name 'b' 9 | Error '#' 11 | Number '1' 12 | Newline '\\n' 13 | Error '$' 14 | EndOfFile '' 15 | 6: Can't read '?.?' | 14: Can't read '$'",
                Show("print ?.?b #1\n$"));
        }

        /// <summary>Span is the lexer's own, and partial, so a language can give it a conversion to a host's span.</summary>
        [Fact]
        public void Lets_a_language_add_to_its_span()
        {
            var (compilation, diagnostics) = Generate(Terminals, Grammar, """
                public readonly partial struct Span
                {
                    public static implicit operator System.Range(Span span) => span.Start..span.End;
                }

                public static string Second(string text)
                {
                    System.Range range = Lex(text, new Problems())[1].Span;
                    var (start, length) = Lex(text, new Problems())[1].Span;
                    return text[range] + " " + start + " " + length;
                }
                """);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Equal("letter 6 6", Invoke(compilation, "Demo.DemoLexer", "Second", "print letter"));
        }

        /// <summary>
        /// A lexer words the error for what it can't read with WordUnreadable, when it writes one,
        /// and may report it over more of the line. The Error token keeps what it can't read.
        /// </summary>
        [Fact]
        public void Words_what_it_cannot_read_as_the_class_says()
        {
            Assert.Equal(
                "Name 'a' 0 | Error '~~' 2 | EndOfFile '' 4 | 0: Unexpected characters '~~' after a",
                Show(
                    "a ~~",
                    lex: """
                        static partial void WordUnreadable(string text, Span unread, ref Span reported, ref string message)
                        {
                            message = $"Unexpected character{(unread.Length == 1 ? "" : "s")} '{text.Substring(unread.Start, unread.Length)}' after {text.Substring(0, unread.Start).Trim()}";
                            reported = new Span(0, unread.End);
                        }
                        """));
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
        /// A class that writes Lex gets LexRange, which reads a part of the text with the patterns of
        /// the terminals that have a production. Spans are in the whole text, and a terminal without
        /// a production, which only the class's Lex makes, is no error.
        /// </summary>
        [Fact]
        public void Gives_a_Lex_the_class_writes_LexRange()
        {
            Assert.Equal(
                "Word '>>' 0 | Keyword 'print' 3 | Name 'a' 9 | Number '12' 11 | Error '?' 14 | EndOfFile '' 15 | 14: Can't read '?'",
                Show(
                    ">> print a 12 ?",
                    Terminals + ", \"Word\"",
                    lex: """
                        public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) =>
                            new[] { new Token(TokenKind.Word, ">>", new Span(0, 2)) }
                                .Concat(LexRange(text, 2, text.Length - 2, problems))
                                .Append(new Token(TokenKind.EndOfFile, "", new Span(text.Length, 0)))
                                .ToList();
                        """));
        }

        /// <summary>
        /// When the generator can't write Lex, it declares it for the class to write, says why in
        /// its docs, and reports why (PG019) beside C#'s error that the class hasn't written it.
        /// </summary>
        [Theory]
        [InlineData(Terminals + ", \"Word\"", "", "the grammar has no production for the terminal Word")]
        [InlineData(Terminals + ", \"INDENT\"", "", "it makes INDENT, DEDENT and NEWLINE together, and the terminals don't list DEDENT")]
        [InlineData("\"Name\", \"Number\", \"String\", \"INDENT\", \"DEDENT\"", "List ::= Item+\n", "it makes INDENT, DEDENT and NEWLINE together, and the terminals don't list NEWLINE")]
        [InlineData(Terminals, "Digit ::= Digit2\n", "the terminal Name's production refers to Digit2, which the grammar doesn't define; the terminal Number's production refers to Digit2, which the grammar doesn't define")]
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
            Assert.Equal(new[] { $"PG019: DemoLexer doesn't write Lex, and the generator can't: {reason.Replace("&gt;", ">")}" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));

            var lexer = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("DemoLexer.Tokens.g.cs", System.StringComparison.Ordinal)).ToString();
            Assert.Contains("static partial global::System.Collections.Generic.IReadOnlyList<Token> Lex(", lexer);
            Assert.Contains($"but {reason}.</remarks>", lexer);
            Assert.Contains(compilation.GetDiagnostics(), d => d.Id == "CS8795");
        }

        /// <summary>
        /// A code block's lines are any lines but a closing fence, by an exception, so a block
        /// ends at its own fence, and the next block is a token of its own.
        /// </summary>
        [Fact]
        public void Excludes_what_an_exception_names()
        {
            const string grammar = """
                List      ::= Item ( NEWLINE Item )*
                Item      ::= Name | CodeBlock

                Name      ::= [a-z]+
                CodeBlock ::= '```' Newline CodeLine* Fence '```'
                CodeLine  ::= [^#xA]* #xA - ( Fence '```' [^#xA]* #xA )
                Fence     ::= [ ]*
                Newline   ::= #xA
                """;
            Assert.Equal(
                "CodeBlock '```\\nx\\n  ```' 0 | Newline '\\n' 11 | Name 'y' 12 | Newline '\\n' 13 | CodeBlock '```\\n```' 14 | EndOfFile '' 21",
                Show("```\nx\n  ```\ny\n```\n```", "\"Name\", \"CodeBlock\", \"NEWLINE\"", grammar));
        }

        /// <summary>
        /// A W3C literal has no escapes, so <c>'\\'</c> is two backslashes. The generator warns of
        /// a literal that looks like a C-style escape, and reads it as written.
        /// </summary>
        [Fact]
        public void Warns_of_a_backslash_escape_in_a_literal()
        {
            var grammar = Grammar.Replace("String ::= '\"' [^\"#xA]* '\"'", "String ::= '\"' ( [^\"\\#xA] | Escape )* '\"'\nEscape ::= '\\\\' ( '\"' | 'n' ) | \"\\'\"");
            var (compilation, diagnostics) = Generate(Terminals, grammar, "");
            Assert.Equal(
                new[]
                {
                    @"PG020: Escape quotes ""\'"", which holds \': a W3C EBNF literal has no escapes, so each backslash in it is a backslash of the text. One backslash is '\'.",
                    @"PG020: Escape quotes '\\', which holds \\: a W3C EBNF literal has no escapes, so each backslash in it is a backslash of the text. One backslash is '\'.",
                },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
            // Each is located at its literal in the grammar file.
            Assert.Equal(
                new[] { @"/demo/demo.ebnf 7: ""\'""", @"/demo/demo.ebnf 7: '\\'" },
                diagnostics.Select(d => $"{d.Location.GetLineSpan().Path} {d.Location.GetLineSpan().StartLinePosition.Line}: {grammar.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length)}"));
            // Two backslashes and a quote are the Escape, inside the String's quotes.
            Assert.Equal(@"String '""\\""""' 0 | EndOfFile '' 5", Invoke(compilation, "Demo.DemoLexer", "Show", @"""\\"""""));
        }

        /// <summary>PG019 gives every reason, so the grammar can be put right in one go.</summary>
        [Fact]
        public void Reports_every_reason_it_cannot_write_Lex()
        {
            var grammar = Grammar.Replace("Letter ::= [a-zA-Z]", "Letter ::= UnicodeLetter").Replace("Digit  ::= [0-9]", "Digit  ::= Numeral | Numeral2");
            var (_, diagnostics) = Generate(Terminals + ", \"Word\"", grammar, "");
            Assert.Equal(
                new[]
                {
                    "PG019: DemoLexer doesn't write Lex, and the generator can't: "
                    + "the terminal Name's production refers to UnicodeLetter, which the grammar doesn't define; "
                    + "the terminal Name's production refers to Numeral, which the grammar doesn't define; "
                    + "the terminal Name's production refers to Numeral2, which the grammar doesn't define; "
                    + "the terminal Number's production refers to Numeral, which the grammar doesn't define; "
                    + "the terminal Number's production refers to Numeral2, which the grammar doesn't define; "
                    + "the grammar has no production for the terminal Word",
                },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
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

        /// <summary>
        /// A line whose layout can't be read is reported at its first token, or a tab over its
        /// indentation, and gets an Error token so the parser doesn't report it again. A line gets one error: a tab in its
        /// indentation, and not its misalignment too, nor what can't be read after it.
        /// </summary>
        [Theory]
        [InlineData("  a", "Name 'a' 2 | EndOfFile '' 3 | 2: The first line must not be indented")]
        [InlineData("a\n\tb", "Name 'a' 0 | Indent '' 3 | Error '' 3 | Name 'b' 3 | Dedent '' 4 | EndOfFile '' 4 | 2: Indent with spaces, not tabs")]
        [InlineData(
            "a\n    b\n  c",
            "Name 'a' 0 | Indent '' 6 | Name 'b' 6 | Dedent '' 7 | Newline '\\n' 7 | Error '' 10 | Name 'c' 10 | EndOfFile '' 11 | 10: This line's indentation matches no enclosing line")]
        [InlineData(
            "a\n    b\n \tc ~",
            "Name 'a' 0 | Indent '' 6 | Name 'b' 6 | Dedent '' 7 | Newline '\\n' 7 | Error '' 10 | Name 'c' 10 | Error '~' 12 | EndOfFile '' 13 | 8: Indent with spaces, not tabs")]
        public void Reports_layout_it_cannot_read(string text, string expected)
        {
            Assert.Equal(expected, Show(text, OutlineTerminals, Outline));
        }

        /// <summary>The parser reads the layout tokens as the grammar places them, and reports a line out of place once.</summary>
        [Theory]
        [InlineData("a\n  b\n    c\n  d\ne\n  f\n", "")]
        [InlineData("a\n    b\n  c", "[10..11): This line's indentation matches no enclosing line")]
        public void Parses_the_layout(string text, string expected)
        {
            var (compilation, diagnostics) = Generate(OutlineTerminals, Outline, "", OutlineParser);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Equal(expected, Invoke(compilation, "Demo.DemoParser", "Check", text));
        }

        /// <summary>A grammar of names, each with arguments in brackets and a block indented under it.</summary>
        private const string Bracketed = """
            File  ::= Item ( NEWLINE Item )*
            Item  ::= Name Args? Block?
            Args  ::= '(' Name* ')' | '[' Name* ']'
            Block ::= INDENT Item ( NEWLINE Item )* DEDENT

            Name  ::= [a-z]+
            """;

        private const string Pairs = "\"()\", \"[]\"";

        /// <summary>
        /// Inside brackets a line break is only space: no NEWLINE, INDENT or DEDENT, and no
        /// layout error, though the closing bracket stands less indented on a line of its own.
        /// </summary>
        [Fact]
        public void Makes_no_layout_inside_brackets()
        {
            Assert.Equal(
                "Name 'a' 0 | Punctuation '(' 2 | Name 'b' 3 | Name 'c' 9 | Punctuation ')' 11 | Newline '\\n' 12 | Name 'd' 13 | EndOfFile '' 14",
                Show("a (b\n    c\n)\nd", OutlineTerminals, Bracketed, brackets: Pairs));
        }

        /// <summary>Each pair opens and closes the same count, so brackets of one kind can stand inside the other.</summary>
        [Fact]
        public void Counts_brackets_of_every_pair()
        {
            Assert.Equal(
                "Name 'a' 0 | Punctuation '[' 2 | Name 'b' 3 | Punctuation '(' 5 | Name 'c' 6 | Name 'd' 8 | Punctuation ')' 9 | Name 'e' 11 | Punctuation ']' 12 | EndOfFile '' 13",
                Show("a [b (c\nd)\ne]", OutlineTerminals, Bracketed, brackets: Pairs));
        }

        /// <summary>
        /// A closing bracket with none open counts for nothing, and an opening one never closed
        /// leaves the rest of the text inside it; the parser reports either.
        /// </summary>
        [Theory]
        [InlineData("a )\nb", "Name 'a' 0 | Punctuation ')' 2 | Newline '\\n' 3 | Name 'b' 4 | EndOfFile '' 5")]
        [InlineData("a (\n  b\nc", "Name 'a' 0 | Punctuation '(' 2 | Name 'b' 6 | Name 'c' 8 | EndOfFile '' 9")]
        public void Reads_brackets_that_do_not_pair(string text, string expected)
        {
            Assert.Equal(expected, Show(text, OutlineTerminals, Bracketed, brackets: Pairs));
        }

        /// <summary>With NEWLINE and no INDENT or DEDENT, a line break inside brackets makes no NEWLINE.</summary>
        [Fact]
        public void Makes_no_newline_inside_brackets()
        {
            Assert.Equal(
                "Punctuation '(' 0 | Name 'a' 1 | Name 'b' 3 | Punctuation ')' 4 | Newline '\\n' 5 | Name 'c' 6 | EndOfFile '' 7",
                Show("(a\nb)\nc", "\"Name\", \"NEWLINE\"", "List ::= Item ( NEWLINE Item )*\nItem ::= Name | '(' Item* ')'\nName ::= [a-z]+\n", brackets: "\"()\""));
        }

        /// <summary>The parser reads a bracketed list that spans lines, then a block under its line.</summary>
        [Fact]
        public void Parses_brackets_that_span_lines()
        {
            var (compilation, diagnostics) = Generate(OutlineTerminals, Bracketed, "", OutlineParser, Pairs);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Equal("", Invoke(compilation, "Demo.DemoParser", "Check", "a (b\n      c\n)\n  d [e\nf]\ng"));
        }

        [Theory]
        [InlineData("\"(\"", "PG017: Brackets has '(': a pair is two characters, an opening bracket and a different closing one")]
        [InlineData("\"((\"", "PG017: Brackets has '((': a pair is two characters, an opening bracket and a different closing one")]
        [InlineData("\"()\", \"{}\"", "PG017: Brackets has '{}': the grammar doesn't quote '{' or '}' as punctuation")]
        public void Reports_a_bad_bracket(string brackets, string expected)
        {
            var (_, diagnostics) = Generate(OutlineTerminals, Bracketed, "", brackets: brackets);
            Assert.Equal(new[] { expected }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>Brackets belong to the Lex the generator writes: with the class's own, they do nothing, and the generator warns.</summary>
        [Fact]
        public void Warns_of_brackets_it_does_not_use()
        {
            var lex = "public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) => new Token[0];";
            var (_, diagnostics) = Generate(OutlineTerminals, Bracketed, lex, brackets: Pairs);
            Assert.Equal(new[] { "PG018: Brackets does nothing, since the generator doesn't write Lex: DemoLexer writes it" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>A template: text with names in braces, where whitespace is part of the text.</summary>
        private const string Template = """
            Template ::= ( Text | Hole )*
            Hole     ::= '{' Text '}'

            Text     ::= [^{}$#xA]+ | #xA
            """;

        private const string KeepWhitespace = ", SkipWhitespace = false";

        /// <summary>Without skipping, whitespace is a token's: at the start and end of the text, alone, and beside punctuation.</summary>
        [Theory]
        [InlineData(" a { b }\t", "Text ' a ' 0 | Punctuation '{' 3 | Text ' b ' 4 | Punctuation '}' 7 | Text '\t' 8 | EndOfFile '' 9")]
        [InlineData(" \r\n\n ", "Text ' \r' 0 | Text '\\n' 2 | Text '\\n' 3 | Text ' ' 4 | EndOfFile '' 5")]
        [InlineData("", "EndOfFile '' 0")]
        public void Keeps_whitespace_when_it_does_not_skip_it(string text, string expected)
        {
            Assert.Equal(expected, Show(text, "\"Text\"", Template, options: KeepWhitespace));
        }

        /// <summary>Whitespace no token reads is an error when it isn't skipped. A line still gets one.</summary>
        [Fact]
        public void Reports_whitespace_nothing_reads_when_it_does_not_skip_it()
        {
            Assert.Equal(
                "Name 'a' 0 | Error ' $ ' 1 | Name 'b' 4 | Error ' ' 5 | Name 'c' 6 | EndOfFile '' 7 | 1: Can't read ' $ '",
                Show("a $ b c", "\"Name\"", "List ::= Name*\nName ::= [a-z]+\n", options: KeepWhitespace));
        }

        /// <summary>NEWLINE, INDENT, DEDENT and Brackets are about the whitespace Lex skips, so they can't go with keeping it.</summary>
        [Theory]
        [InlineData("\"Name\", \"NEWLINE\"", "", "NEWLINE needs")]
        [InlineData(OutlineTerminals, "", "NEWLINE, INDENT, DEDENT need")]
        [InlineData("\"Name\"", Pairs, "Brackets needs")]
        public void Reports_layout_when_it_does_not_skip_whitespace(string terminals, string brackets, string needs)
        {
            var (_, diagnostics) = Generate(terminals, brackets.Length > 0 ? "List ::= Name ( '(' Name ')' | '[' Name ']' )*\nName ::= [a-z]+\n" : terminals == OutlineTerminals ? Outline : "List ::= Name ( NEWLINE Name )*\nName ::= [a-z]+\n", "", brackets: brackets, options: KeepWhitespace);
            Assert.Equal(
                new[] { $"PG019: DemoLexer doesn't write Lex, and the generator can't: SkipWhitespace is false, and {needs} the whitespace it skips" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Warns_of_SkipWhitespace_it_does_not_use()
        {
            var lex = "public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) => new Token[0];";
            var (_, diagnostics) = Generate("\"Text\"", Template, lex, options: KeepWhitespace);
            Assert.Equal(new[] { "PG018: SkipWhitespace does nothing, since the generator doesn't write Lex: DemoLexer writes it" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>The problems after the tokens, for a test that reads them apart.</summary>
        private static string Reorder(string shown)
        {
            var parts = shown.Split(" | ");
            return string.Join(" | ", parts.Where(p => !p.Contains(": ")).Concat(parts.Where(p => p.Contains(": "))));
        }

        /// <summary>What the generated lexer reads in <paramref name="text"/>: its tokens, then its problems.</summary>
        private static string Show(string text, string terminals = Terminals, string grammar = Grammar, string lex = "", string brackets = "", string options = "") =>
            Reorder(Run(terminals, grammar, lex, text, brackets, options));

        private static string Run(string terminals, string grammar, string lex, string text, string brackets, string options)
        {
            var (compilation, diagnostics) = Generate(terminals, grammar, lex, brackets: brackets, options: options);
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

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string terminals, string grammar, string lex, string parser = "", string brackets = "", string options = "")
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "Lexer",
                new[] { CSharpSyntaxTree.ParseText(Lexer.Replace("TERMINALS", terminals).Replace("LEX", lex).Replace("PARSER", parser).Replace("BRACKETS", brackets.Length == 0 ? "" : $", Brackets = new[] {{ {brackets} }}").Replace("OPTIONS", options), parse) },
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
