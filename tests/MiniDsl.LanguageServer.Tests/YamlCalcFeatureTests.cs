using System.Linq;
using MiniDsl.LanguageServer.Features;
using YamlCalc.LanguageServer;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>The server's features on YamlCalc files: a language written schema-first, from a JSON Schema and a grammar.</summary>
    public class YamlCalcFeatureTests
    {
        private const string Rate = "params:\n  rate:\n    type: number\n    default: 0.05\nlet:\n  monthly: rate / 12\nprint:\n  - monthly\n";

        private static readonly DslLanguage YamlCalc = YamlCalcLanguage.Create();

        private static Document Compile(string text) => Document.Compile(YamlCalc, text);

        [Fact]
        public void Errors_of_the_schema_the_grammar_and_the_binder_are_diagnostics()
        {
            var diagnostics = Diagnostics.Of(Compile("params:\n  rate:\n    type: nunber\nlet:\n  a: 1 +\n  b: 1 ? 2\nprint:\n  - c\n"));

            Assert.Equal(
                new[]
                {
                    "2:10 yaml semantic: Unknown type 'nunber'. Did you mean 'number'?",
                    "4:8 yaml syntax: Expected '-', Number, Text, Name or '(', found the end of the value",
                    "5:7 yaml lexical: Can't read '?'",
                    "7:4 yaml semantic: There is no param or value 'c'. Did you mean 'a'?",
                },
                diagnostics.Select(d => $"{d.Range.Start.Line}:{d.Range.Start.Character} {d.Source}: {d.Message}"));
        }

        [Fact]
        public void Each_param_and_let_is_a_symbol()
        {
            var calc = Assert.Single(Outline.Of(Compile(Rate)));

            Assert.Equal("Calc", calc.Name);
            Assert.Equal(new[] { "Constant rate:", "Variable monthly: rate / 12" }, calc.Children!.Select(s => $"{s.Kind} {s.Name}"));
        }

        [Theory]
        [InlineData("|", "params let print")]
        [InlineData("let:\n  b: 1\n|", "params print")]
        [InlineData("params:\n  a:\n    |", "type default")]
        [InlineData("params:\n  a:\n    type: |", "number integer text")]
        [InlineData("params:\n  a:\n    type: nu|", "number integer text")]
        [InlineData("params:\n  a:\n    type: number\nlet:\n  b: 1\n  c: |\n  d: 2\n", "- ( a b")]
        [InlineData("params:\n  a:\n    type: number\nlet:\n  b: 1\n  c: a + |", "- ( a b")]
        [InlineData("params:\n  a:\n    type: number\nlet:\n  b: a |", "( * / + -")]
        [InlineData("let:\n  b: 1\n  c: 2\nprint:\n  - |", "- ( b c")]
        public void Completes_what_the_schema_and_the_grammar_expect_at_the_cursor(string marked, string expected)
        {
            var offset = marked.IndexOf('|');
            var document = Compile(marked.Remove(offset, 1));

            Assert.Equal(expected, string.Join(" ", Completions.At(document, offset).Select(i => i.Label)));
        }

        [Fact]
        public void A_key_with_no_value_is_highlighted_and_has_no_error()
        {
            var document = Compile("params:\n  a:\n    type: number\nlet:\nprint:\n  - a\n");

            Assert.Empty(Diagnostics.Of(document));
            Assert.Contains(Highlighting.Of(document), h => (h.Line, h.Character, h.Length) == (3, 0, 3) && h.Class.Type == "keyword");
        }

        [Fact]
        public void A_name_goes_to_the_param_it_reads()
        {
            var document = Compile(Rate);

            var target = Navigation.DefinitionAt(document.Analysis, Rate.IndexOf("rate / 12", System.StringComparison.Ordinal));

            Assert.Equal(Rate.IndexOf("rate:", System.StringComparison.Ordinal), target?.Span.Start);
        }

        [Fact]
        public void Highlights_the_schemas_keys_and_the_grammars_expressions()
        {
            Assert.Equal(
                new[]
                {
                    "0:0 keyword", "1:2 variable declaration", "2:4 keyword", "2:10 variable", "3:4 keyword", "3:13 number",
                    "4:0 keyword", "5:2 variable declaration", "5:11 variable", "5:16 operator", "5:18 number",
                    "6:0 keyword", "7:4 variable",
                },
                Highlighting.Of(Compile(Rate)).Select(h => $"{h.Line}:{h.Character} {h.Class.Type}{string.Concat(h.Class.Modifiers.Select(m => " " + m))}"));
        }
    }
}
