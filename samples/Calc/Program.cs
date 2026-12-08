using System;
using System.Linq;

namespace Calc
{
    /// <summary>
    /// Runs a calculator program given as arguments, a statement each, and prints what each print
    /// prints. With --sweep first, it checks every statement, used or not.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            var sweep = args.FirstOrDefault() == "--sweep";
            Console.WriteLine(Run(string.Join("\n", sweep ? args.Skip(1) : args), sweep));
            return 0;
        }

        /// <summary>
        /// What the program prints, a line each; or its problems, a line each. With
        /// <paramref name="sweep"/>, a let nothing uses is checked too.
        /// </summary>
        public static string Run(string text, bool sweep) =>
            CalcCompiler.Compile<BoundProgram>(text, sweep) is var result && result.Value is { } program
                ? string.Join("\n", program.Printed)
                : string.Join("\n", result.Problems.Select(p => $"{p.Stage} {p.Span.Start}: {p.Message}"));
    }
}
