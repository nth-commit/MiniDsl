using MiniDsl;

namespace Calc
{
    /// <summary>
    /// The calculator's parser, for <see cref="CalcLexer"/>'s grammar. <see cref="CalcCompiler"/>
    /// binds the trees it makes. Expression has a level of precedence for each kind of operator, so
    /// Operators names it: <c>1</c> is then not a Product and a Unary too, and one view,
    /// <see cref="ExpressionOperationSyntax"/>, reads the operators of every level.
    /// </summary>
    [GeneratedParser(typeof(CalcLexer), Operators = new[] { "Expression" })]
    public static partial class CalcParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(CalcLexer.Token token) => null;
    }
}
