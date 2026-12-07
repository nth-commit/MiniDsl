using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>Offsets in a text as LSP positions, and back: lines end at \n, \r\n or \r, and a character is a UTF-16 code unit.</summary>
    public class TextLinesTests
    {
        [Theory]
        [InlineData("let x = 1", 0, 0, 0)]
        [InlineData("let x = 1", 4, 0, 4)]
        [InlineData("let x = 1", 9, 0, 9)]
        [InlineData("a\nbc\nd", 1, 0, 1)]
        [InlineData("a\nbc\nd", 2, 1, 0)]
        [InlineData("a\nbc\nd", 4, 1, 2)]
        [InlineData("a\nbc\nd", 5, 2, 0)]
        [InlineData("a\r\nbc", 1, 0, 1)]
        [InlineData("a\r\nbc", 2, 0, 2)]
        [InlineData("a\r\nbc", 3, 1, 0)]
        [InlineData("a\rbc", 2, 1, 0)]
        [InlineData("a\n", 2, 1, 0)]
        [InlineData("", 0, 0, 0)]
        // An emoji is two UTF-16 code units, and LSP counts both.
        [InlineData("😀x\ny", 2, 0, 2)]
        public void An_offset_is_a_line_and_a_character(string text, int offset, int line, int character)
        {
            Assert.Equal(new Position(line, character), TextLines.From(text).PositionOf(offset));
        }

        [Theory]
        [InlineData(-3, 0, 0)]
        [InlineData(99, 1, 2)]
        public void An_offset_outside_the_text_is_clamped(int offset, int line, int character)
        {
            Assert.Equal(new Position(line, character), TextLines.From("ab\ncd").PositionOf(offset));
        }

        [Theory]
        [InlineData("a\nbc\nd", 1, 1, 3)]
        [InlineData("a\r\nbc", 1, 2, 5)]
        [InlineData("a\r\nbc", 0, 9, 1)]
        [InlineData("a\nbc", 7, 0, 4)]
        [InlineData("a\nbc", 0, 0, 0)]
        public void A_position_is_an_offset(string text, int line, int character, int offset)
        {
            Assert.Equal(offset, TextLines.From(text).OffsetOf(new Position(line, character)));
        }

        [Fact]
        public void Every_offset_round_trips()
        {
            const string text = "let x = 1\r\nprint x\n\nprint x + 1\rlet y = 2";
            var lines = TextLines.From(text);
            for (var offset = 0; offset <= text.Length; offset++)
            {
                // An offset between \r and \n is the end of its line, before the line break.
                var expected = offset > 0 && offset < text.Length && text[offset - 1] == '\r' && text[offset] == '\n' ? offset - 1 : offset;
                Assert.Equal(expected, lines.OffsetOf(lines.PositionOf(offset)));
            }
        }

        [Fact]
        public void A_span_is_a_range()
        {
            var range = TextLines.From("let x = 1\nprint y").RangeOf(new TextSpan(16, 1));

            Assert.Equal(new Range(1, 6, 1, 7), range);
        }

        [Fact]
        public void A_span_over_lines_is_a_range_over_lines()
        {
            var range = TextLines.From("ab\ncd\nef").RangeOf(new TextSpan(1, 6));

            Assert.Equal(new Range(0, 1, 2, 1), range);
        }
    }
}
