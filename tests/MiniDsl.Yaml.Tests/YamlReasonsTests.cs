using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>YAML SharpYaml can't read is a case of YamlError.Unreadable, by SharpYaml's reason.</summary>
    public class YamlReasonsTests
    {
        [Theory]
        [InlineData("a:\n\tb: 1\n", "TabIndentation")]
        [InlineData("a: |\n  b\n\t c\n", "TabIndentation")]
        [InlineData("source: { id: orders", "UnclosedFlow Mapping at 8")]
        [InlineData("source: [a, b", "UnclosedFlow Sequence at 8")]
        [InlineData("a: [1,\n  b: 2\n", "UnclosedFlow Sequence at 3")]
        [InlineData("name: \"abc\n", "UnclosedQuote \" at 6")]
        [InlineData("name: 'abc\n", "UnclosedQuote ' at 6")]
        [InlineData("a: \"\\q\"\n", "BadEscape")]
        [InlineData("a: b: c\n", "MisplacedIndicator :")]
        [InlineData("a: 1\nb: 2\n c: 3\n", "MisplacedIndicator :")]
        [InlineData("a\nb\nc: d\n", "MisplacedIndicator :")]
        [InlineData("a: - b\n", "MisplacedIndicator -")]
        [InlineData("- a\nb: 1\n", "ExpectedItem")]
        [InlineData("steps:\n  - id: a\n   key: b\n", "ExpectedItem")]
        [InlineData("a: [1, 2]]\n", "ExpectedKey")]
        [InlineData("a: @x\n", "InvalidCharacter @")]
        [InlineData("a: \"b\"# c\n", "CommentWithoutSpace")]
        [InlineData("[, a]\n", "Unreadable")]
        [InlineData("a: & x\n", "Unreadable")]
        [InlineData("a: !<x\n", "Unreadable")]
        [InlineData("%YAML 1.1\n%YAML 1.1\n---\na: 1\n", "Unreadable")]
        [InlineData("a: |0\n  b\n", "Unreadable")]
        [InlineData("a: 1\n... x\n", "Unreadable")]
        [InlineData("a:\n  b: [1,\n2]\n", "NotIndented")]
        [InlineData("a:\n  b: \"x\ny\"\n", "NotIndented")]
        public void Gives_a_case_for_what_the_reader_names(string text, string expected)
        {
            var words = new Words();
            YamlLexer.Lex(text, words);

            var error = Assert.IsAssignableFrom<YamlError.Unreadable>(Assert.Single(words.Details));
            Assert.Equal(expected, Describe(error));
        }

        [Fact]
        public void Keeps_the_readers_reason_as_the_message()
        {
            var words = new Words();
            YamlLexer.Lex("source: { id: orders", words);

            Assert.Equal("[20..20): While parsing a flow mapping,  did not find expected ',' or '}'.", Assert.Single(words.Problems));
        }

        [Theory]
        [InlineData("a: x[1]\nb: { c", "{ c")]
        [InlineData("a: '['\nb: [c", "[c")]
        [InlineData("a: \"{\" # [\nb: [c, d", "[c, d")]
        [InlineData("a: 'it''s ['\nb: [c", "[c")]
        [InlineData("a: |\n  [x\n  {y\nb: {c", "{c")]
        [InlineData("a: [b, {c: d}\n", "[b, {c")]
        [InlineData("a: {b: [c", "[c")]
        [InlineData("- [a\n", "[a")]
        public void Finds_the_bracket_an_unclosed_flow_opened_with(string text, string from)
        {
            var words = new Words();
            YamlLexer.Lex(text, words);

            var flow = Assert.IsType<YamlError.UnclosedFlow>(Assert.Single(words.Details));
            Assert.Equal(new YamlSpan(text.LastIndexOf(from), 1), flow.Open);
        }

        [Fact]
        public void Gives_no_bracket_where_the_innermost_open_flow_is_another_kind()
        {
            Assert.Null(YamlReasons.OpenFlow("a: [b", 5, '{'));
        }

        [Fact]
        public void Gives_a_reason_it_doesnt_know_as_a_plain_unreadable()
        {
            var error = YamlReasons.Of("Something new.", "a", new YamlSpan(0, 0));
            Assert.Equal(typeof(YamlError.Unreadable), error.GetType());
            Assert.Equal("Something new.", error.Reason);
        }

        /// <summary>A SharpYaml that rewords a message fails here, so the case it named isn't lost without notice.</summary>
        [Fact]
        public void Knows_only_reasons_the_reader_has()
        {
            using var reader = new PEReader(File.OpenRead(typeof(SharpYaml.YamlException).Assembly.Location));
            var metadata = reader.GetMetadataReader();
            var strings = new System.Collections.Generic.HashSet<string>();
            for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
            {
                strings.Add(metadata.GetUserString(handle));
            }

            Assert.DoesNotContain(YamlReasons.Cases.Keys, reason => !strings.Contains(reason));
        }

        private static string Describe(YamlError.Unreadable error) => error switch
        {
            YamlError.UnclosedFlow flow => $"UnclosedFlow {flow.Kind} at {flow.Open?.Start}",
            YamlError.UnclosedQuote quote => $"UnclosedQuote {quote.Quote} at {quote.Open.Start}",
            YamlError.MisplacedIndicator indicator => $"MisplacedIndicator {indicator.Indicator}",
            YamlError.InvalidCharacter character => $"InvalidCharacter {character.Character}",
            _ => error.GetType().Name,
        };
    }
}
