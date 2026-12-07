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

        /// <summary>One error per line, from the first stage that has one.</summary>
        [Fact]
        public void Reports_each_stage()
        {
            Assert.Equal(
                "Semantic 6: No variable is named 'a'\nSyntax 17: Expected Number or Name, found the end of the line\nLexical 24: Can't read '?'",
                Run("print a", "print 1 +", "print ? + b"));
        }

        private static string Run(params string[] lines) => Calc.Program.Run(string.Join("\n", lines), sweep: false);

        private static string Sweep(params string[] lines) => Calc.Program.Run(string.Join("\n", lines), sweep: true);
    }
}
