using System.Linq;
using Calc.LanguageServer;
using MiniDsl.LanguageServer.Features;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>The server's features on Calc files, without a client: what the server sends for each request.</summary>
    public class CalcFeatureTests
    {
        /// <summary>A Calc file with an error from each stage, and a print with no sum at the end.</summary>
        public const string Broken = "let x = 1 + 2\nlet y = x + z\nprint x + y\nprint 1 +\nlet ? = 3\n\nprint \n";

        private static readonly DslLanguage Calc = CalcLanguage.Create();

        private static Document Compile(string text) => Document.Compile(Calc, text);

        [Fact]
        public void A_broken_file_has_a_diagnostic_for_each_broken_line()
        {
            var diagnostics = Diagnostics.Of(Compile(Broken));

            Assert.Equal(
                new[]
                {
                    "1:12-1:13 Error calc semantic: No variable is named 'z'",
                    "3:9-3:9 Error calc syntax: Expected '-', Number, Name or '(', found the end of the line",
                    "4:4-4:5 Error calc lexical: Can't read '?'",
                    "6:5-6:5 Error calc syntax: Expected '-', Number, Name or '(', found the end of the input",
                },
                diagnostics.Select(d => $"{Show(d.Range)} {d.Severity} {d.Source}: {d.Message}"));
        }

        /// <summary>The server finds [GeneratedCompiler] by name, since each assembly has its own; another class doesn't have it.</summary>
        [Fact]
        public void A_language_comes_from_a_compiler_class()
        {
            Assert.Equal(new[] { "Program", "Statement" }, Calc.BindingUnits.OrderBy(u => u));

            var error = Assert.Throws<System.ArgumentException>(() => GeneratedLanguage.Create(typeof(global::Calc.CalcParser), "calc", text => global::Calc.CalcCompiler.Compile(text)));
            Assert.StartsWith("Calc.CalcParser has no [GeneratedCompiler]", error.Message);
        }

        [Fact]
        public void A_diagnostic_carries_the_problems_code()
        {
            var problem = new TextProblem("Semantic", new TextSpan(0, 3), "Unused", false, "CALC001");

            var diagnostic = Diagnostics.Of(Compile("let x = 1"), problem);

            Assert.Equal(("CALC001", DiagnosticSeverity.Warning), (diagnostic.Code?.String, diagnostic.Severity));
        }

        [Fact]
        public void A_file_without_errors_has_no_diagnostics()
        {
            Assert.Empty(Diagnostics.Of(Compile("let x = 1\nprint x\n")));
        }

        [Fact]
        public void The_program_and_each_statement_are_symbols()
        {
            var symbols = Outline.Of(Compile("let x = 1 + 2\nprint x\nlet ? = 1\n"));

            var program = Assert.Single(symbols);
            Assert.Equal(("Program", SymbolKind.File), (program.Name, program.Kind));
            Assert.Equal(
                new[] { "Variable let x = 1 + 2 0:4-0:5", "Function print x 1:6-1:7", "Variable let ? = 1 2:0-2:9" },
                program.Children!.Select(s => $"{s.Kind} {s.Name} {Show(s.SelectionRange)}"));
        }

        [Theory]
        [InlineData("|", "let print")]
        [InlineData("let x = 1\n|", "let print")]
        [InlineData("let x = 1\npr|", "let print")]
        [InlineData("let x = 1\nlet y = 2\nprint |", "- ( x y")]
        [InlineData("let x = 1\nprint x |", "* / + -")]
        [InlineData("let x = 1\nprint x +|", "- ( x")]
        [InlineData("let x = |", "- (")]
        [InlineData("let x = 1\nlet |", "x")]
        public void Completes_what_the_grammar_expects_at_the_cursor(string marked, string expected)
        {
            var offset = marked.IndexOf('|');
            var document = Compile(marked.Remove(offset, 1));

            var items = Completions.At(document, offset);

            Assert.Equal(expected, string.Join(" ", items.Select(i => i.Label)));
        }

        [Fact]
        public void A_completion_replaces_the_word_at_the_cursor()
        {
            var document = Compile("let x = 1\npri");

            var item = Completions.At(document, document.Text.Length).Single(i => i.Label == "print");

            Assert.Equal("1:0-1:3 print", $"{Show(item.TextEdit!.TextEdit!.Range)} {item.TextEdit.TextEdit.NewText}");
        }

        [Fact]
        public void A_name_goes_to_the_let_it_reads()
        {
            var document = Compile("let x = 1\nlet x = x + 1\nprint x");

            var target = Navigation.DefinitionAt(document.Analysis, document.Text.LastIndexOf('x'));

            Assert.Equal("1:4-1:5", Show(document.Lines.RangeOf(Navigation.NameSpanOf(target!))));
        }

        [Fact]
        public void A_let_is_found_from_each_name_that_reads_it()
        {
            var document = Compile("let x = 1\nprint x\nprint x + x\nlet y = 2");

            var (target, references) = Navigation.ReferencesAt(document.Analysis, 4);

            Assert.Equal("Statement [0..9)", target?.ToString());
            Assert.Equal(new[] { "1:6-1:7", "2:6-2:7", "2:10-2:11" }, references.Select(r => Show(document.Lines.RangeOf(r.Span))));
        }

        [Fact]
        public void Highlights_keywords_operators_numbers_and_variables()
        {
            var highlights = Highlighting.Of(Compile("let x = 1\nprint x + 2"));

            Assert.Equal(
                new[]
                {
                    "0:0 keyword", "0:4 variable declaration", "0:6 operator", "0:8 number",
                    "1:0 keyword", "1:6 variable", "1:8 operator", "1:10 number",
                },
                highlights.Select(h => $"{h.Line}:{h.Character} {h.Class.Type}{string.Concat(h.Class.Modifiers.Select(m => " " + m))}"));
        }

        [Fact]
        public void Encodes_highlights_relative_to_the_one_before()
        {
            var data = Highlighting.Encode(Highlighting.Of(Compile("let x = 1\nprint x")));

            // keyword 0, operator 1, number 2, variable 4; declaration is modifier bit 0.
            Assert.Equal(new[] { 0, 0, 3, 0, 0, 0, 4, 1, 4, 1, 0, 2, 1, 1, 0, 0, 2, 1, 2, 0, 1, 0, 5, 0, 0, 0, 6, 1, 4, 0 }, data);
        }

        private static string Show(Range range) => $"{range.Start.Line}:{range.Start.Character}-{range.End.Line}:{range.End.Character}";
    }
}
