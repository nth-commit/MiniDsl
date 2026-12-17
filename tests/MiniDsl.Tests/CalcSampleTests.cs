namespace MiniDsl.Tests
{
    /// <summary>
    /// The calculator in samples/Calc: a processor whose prints bind from the program, and whose lets
    /// bind when a print uses them, each seeing only the lets above it.
    /// </summary>
    public class CalcSampleTests
    {
        [Fact]
        public void Prints_each_print()
        {
            Assert.Equal("45\n3", Run("let y = 2 + 40", "print 1 + 2 + y", "print 3"));
        }

        [Fact]
        public void Multiplies()
        {
            Assert.Equal("80\n24", Run("let width = 40", "let height = 2", "print width * height", "print 2 * 3 * 4"));
        }

        /// <summary>A product is inside a sum, so * comes before +.</summary>
        [Fact]
        public void Multiplies_before_adding()
        {
            Assert.Equal("11\n10", Run("print 1 + 2 * 3 + 4", "print 2 * 3 + 4"));
        }

        /// <summary>A let sees the lets above it, the last of a name winning: `let x = x + 1` uses the x above.</summary>
        [Fact]
        public void A_let_sees_the_lets_above_it()
        {
            Assert.Equal("7", Run("let x = 5", "let x = x + 1", "let y = 1", "print x + y"));
        }

        [Fact]
        public void A_name_used_above_its_let_is_an_error()
        {
            Assert.Equal("Semantic 6: 'y' is assigned below; assign it before using it", Run("print y", "let y = 1"));
        }

        /// <summary>A let that fails fails the statements that use it, with no error of their own.</summary>
        [Fact]
        public void A_failed_let_reports_once()
        {
            Assert.Equal("Semantic 8: No variable is named 'a'", Run("let x = a", "print x", "print x + 1"));
        }

        /// <summary>A let nothing uses isn't checked, unless the compile sweeps.</summary>
        [Fact]
        public void An_unused_let_is_checked_only_by_a_sweep()
        {
            Assert.Equal("1", Run("let y = a", "print 1"));
            Assert.Equal("Semantic 8: No variable is named 'a'", Sweep("let y = a", "print 1"));
        }

        /// <summary>A line's errors are those of the first stage that has one.</summary>
        [Fact]
        public void Reports_each_stage()
        {
            Assert.Equal(
                "Semantic 6: No variable is named 'a'\nSyntax 17: Expected Number or Name, found the end of the line\nLexical 24: Can't read '?'",
                Run("print a", "print 1 +", "print ? + b"));
        }

        /// <summary>A line no earlier stage found an error in gets each of its semantic errors.</summary>
        [Fact]
        public void Reports_every_semantic_error_of_a_line()
        {
            Assert.Equal(
                "Semantic 6: No variable is named 'a'\nSemantic 10: No variable is named 'b'",
                Run("print a + b"));
        }

        /// <summary>Blank lines, extra spaces and \r are skipped, as an editor's file has them.</summary>
        [Fact]
        public void Skips_blank_lines_and_extra_spaces()
        {
            Assert.Equal("3", Run("let x =  1", "", "print x + 2\r", ""));
        }

        /// <summary>What the grammar lets stand at a token: the terminals the parser tests there, as the grammar writes them.</summary>
        [Theory]
        [InlineData("x", 0, "'let' 'print'")]
        [InlineData("let x = y", 8, "Number Name")]
        [InlineData("print 1 x", 8, "'*' '+' NEWLINE")]
        [InlineData("print 1 * x", 10, "Number Name")]
        [InlineData("print 1\nlet", 8, "'let' 'print'")]
        public void Expects_the_terminals_the_parser_tests_at_a_token(string text, int offset, string expected)
        {
            Assert.Equal(expected, string.Join(" ", Calc.CalcCompiler.ExpectedAt(text, offset)));
        }

        /// <summary>A name that reads its let is a reference to the let's statement.</summary>
        [Fact]
        public void Keeps_each_name_that_reads_a_let_as_a_reference()
        {
            var result = Calc.CalcCompiler.Compile<Calc.BoundProgram>("let x = 1\nprint x + x", sweep: true);

            Assert.Equal(
                "[16..17) -> Statement [0..9), [20..21) -> Statement [0..9)",
                string.Join(", ", result.References));
        }

        private static string Run(params string[] lines) => Calc.Program.Run(string.Join("\n", lines), sweep: false);

        private static string Sweep(params string[] lines) => Calc.Program.Run(string.Join("\n", lines), sweep: true);
    }
}
