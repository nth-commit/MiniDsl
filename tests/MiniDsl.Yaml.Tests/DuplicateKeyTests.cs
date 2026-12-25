using System.Linq;
using Xunit;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>YamlLexer reports a key a mapping already has, at the repeat, in any mapping at any depth.</summary>
    public class DuplicateKeyTests
    {
        private static string[] Problems(string text)
        {
            var words = new Words();
            YamlLexer.Lex(text, words);
            return words.Problems.ToArray();
        }

        [Fact]
        public void Reports_a_key_repeated_at_the_top()
        {
            Assert.Equal(new[] { "[16..20): The key 'name' appears more than once here" }, Problems("name: a\nnote: b\nname: c\n"));
        }

        [Fact]
        public void Reports_a_key_repeated_in_a_nested_mapping_and_in_a_flow_mapping()
        {
            Assert.Equal(
                new[] { "[34..38): The key 'from' appears more than once here", "[64..65): The key 'x' appears more than once here" },
                Problems("range:\n  - from: a\n  - { from: b, from: c }\nnote: { x: a, y: b, x: c }\n"));
        }

        [Fact]
        public void Reports_a_quoted_repeat_of_a_plain_key()
        {
            Assert.Equal(new[] { "[8..14): The key 'name' appears more than once here" }, Problems("name: a\n'name': b\n"));
        }

        [Fact]
        public void Gives_the_key_as_the_errors_detail()
        {
            var words = new Words();
            YamlLexer.Lex("name: a\n'name': b\n", words);
            Assert.Equal("name", Assert.IsType<YamlError.DuplicateKey>(Assert.Single(words.Details)).Name);
        }

        [Fact]
        public void Leaves_out_the_repeated_key_and_its_value()
        {
            var once = YamlLexer.Lex("name: a\nnote: b\n", new Words());
            var twice = YamlLexer.Lex("name: a\nnote: b\nname:\n  - from: c\n  - d\n", new Words());
            Assert.Equal(once.Select(t => t.Kind).Take(once.Count - 1), twice.Select(t => t.Kind).Take(twice.Count - 1));
        }

        [Fact]
        public void Allows_one_key_in_two_mappings()
        {
            Assert.Empty(Problems("range:\n  - from: a\n  - from: b\nnote:\n  from: c\n"));
        }
    }
}
