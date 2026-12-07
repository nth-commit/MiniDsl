namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>A full-sync change as one replaced region, and where an old span stands after it.</summary>
    public class TextChangeTests
    {
        [Theory]
        [InlineData("print x", "print xy", 7, 0, 1)]
        [InlineData("let x = 1", "let y = 1", 4, 1, 1)]
        [InlineData("abc", "abc", 3, 0, 0)]
        [InlineData("aaa", "aaaa", 3, 0, 1)]
        [InlineData("ab", "", 0, 2, 0)]
        public void A_change_is_what_lies_between_the_common_start_and_end(string oldText, string newText, int start, int oldLength, int newLength)
        {
            Assert.Equal(new TextChange(start, oldLength, newLength), TextChange.Between(oldText, newText));
        }

        [Fact]
        public void A_span_before_the_change_stays_and_one_after_it_moves()
        {
            // "let x = 1\nprint x" with a line put in front of the print.
            var change = TextChange.Between("let x = 1\nprint x", "let x = 1\nlet w = 2\nprint x");

            Assert.Equal(new TextSpan(4, 1), change.Map(new TextSpan(4, 1)));
            Assert.Equal(new TextSpan(20, 5), change.Map(new TextSpan(10, 5)));
        }

        [Fact]
        public void A_span_over_the_change_is_gone()
        {
            var change = TextChange.Between("let x = 1", "let y = 1");

            Assert.Null(change.Map(new TextSpan(4, 1)));
            Assert.Null(change.Map(new TextSpan(0, 9)));
        }
    }
}
