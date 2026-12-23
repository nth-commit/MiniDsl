namespace MiniDsl.Yaml.Tests
{
    /// <summary>How a scalar's value is matched to its characters in the YAML, and how a span of the value moves.</summary>
    public class ScalarPositionsTests
    {
        [Fact]
        public void Matches_a_folded_line_break_to_the_space_it_becomes()
        {
            var text = "a: >-\n  one\n  two\n";
            Assert.Equal(new[] { 8, 9, 10, 11, 14, 15, 16 }, ScalarPositions.Map(text, YamlSpan.FromBounds(3, text.Length), "one two", escapes: false));
        }

        [Fact]
        public void Matches_an_escape_at_its_backslash()
        {
            var text = "a: \"\\u0063\\n!\"";
            Assert.Equal(new[] { 4, 10, 12 }, ScalarPositions.Map(text, YamlSpan.FromBounds(3, text.Length), "c\n!", escapes: true));
        }

        [Fact]
        public void Gives_no_map_for_a_value_it_cant_match()
        {
            Assert.Null(ScalarPositions.Map("a: b", new YamlSpan(3, 1), "z", escapes: false));
        }

        [Fact]
        public void Moves_a_span_from_its_first_character_to_its_last()
        {
            var map = new[] { 8, 9, 10, 11, 14, 15, 16 };
            Assert.Equal(YamlSpan.FromBounds(10, 15), ScalarPositions.Move(new YamlSpan(2, 3), map, 3));
        }

        [Fact]
        public void Moves_an_empty_span_to_its_place_or_after_the_value()
        {
            var map = new[] { 8, 9, 10 };
            Assert.Equal(new YamlSpan(9, 0), ScalarPositions.Move(new YamlSpan(1, 0), map, 3));
            Assert.Equal(new YamlSpan(11, 0), ScalarPositions.Move(new YamlSpan(3, 0), map, 3));
        }

        [Fact]
        public void Moves_a_span_to_the_scalars_start_without_a_map()
        {
            Assert.Equal(new YamlSpan(3, 0), ScalarPositions.Move(new YamlSpan(1, 4), null, 3));
        }

        [Theory]
        [InlineData("a: one", 3, 3)]
        [InlineData("a: &x one", 3, 6)]
        [InlineData("a: !!str &x 'one'", 3, 12)]
        public void Leaves_a_scalars_anchor_and_tag_out_of_its_content(string text, int start, int content)
        {
            Assert.Equal(YamlSpan.FromBounds(content, text.Length), YamlLexer.Content(text, YamlSpan.FromBounds(start, text.Length)));
        }
    }
}
