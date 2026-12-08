using MiniDsl;

namespace Calc
{
    /// <summary>
    /// The calculator's language: the parser for <see cref="CalcLexer"/>'s grammar, and the
    /// processor in Binder.cs that binds each node to a <see cref="BoundNode"/>.
    /// </summary>
    [GeneratedCompiler(typeof(CalcLexer), Binds = typeof(BoundNode), Context = typeof(Scopes), Sections = new[] { "Program", "Statement" })]
    public static partial class CalcGrammar
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(CalcLexer.Token token) => null;
    }
}
