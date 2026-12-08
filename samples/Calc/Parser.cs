using MiniDsl;

namespace Calc
{
    /// <summary>
    /// The calculator's parser, for <see cref="CalcLexer"/>'s grammar. <see cref="CalcCompiler"/>
    /// binds the trees it makes.
    /// </summary>
    [GeneratedParser(typeof(CalcLexer))]
    public static partial class CalcParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(CalcLexer.Token token) => null;
    }
}
