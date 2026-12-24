using System.Linq;
using MiniDsl.LanguageServer;
using MiniDsl.LanguageServer.Features;
using Xunit;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>
    /// Completion in a YAML language: at the start of a line the word being typed is a key, so the
    /// server offers the keys the mapping there allows, at any depth, and no value's keywords.
    /// </summary>
    public class CompletionTests
    {
        private static readonly DslLanguage Columns =
            GeneratedLanguage.Create(typeof(ColumnCompiler), "columns", text => ColumnCompiler.Compile(text, ColumnParser.Start.Doc));

        [Theory]
        [InlineData("label: a\nfr", new[] { "columns", "label", "from" })]
        [InlineData("columns:\n  week:\n    ", new[] { "field", "by", "where" })]
        [InlineData("columns:\n  week:\n    field: a\n    b", new[] { "field", "by", "where" })]
        public void Offers_the_keys_of_the_mapping_at_the_start_of_a_line(string text, string[] keys)
        {
            var document = Document.Compile(Columns, text);
            Assert.Equal(keys, Completions.At(document, text.Length).Select(c => c.Label));
        }

        [Fact]
        public void Offers_a_values_keywords_after_a_key()
        {
            var document = Document.Compile(Columns, "label: ");
            Assert.Contains("from", Completions.At(document, 7).Select(c => c.Label));
        }

        [Fact]
        public void Uses_a_key_at_the_start_of_a_line_only_in_a_yaml_language()
        {
            Assert.Equal("x:", Columns.LineStartCompletionWord);
        }
    }
}
