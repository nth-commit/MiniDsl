using MiniDsl;

namespace YamlCalc
{
    /// <summary>A calculation's syntax tree. A keyword can name a param, a let, a default or a value in an expression.</summary>
    [GeneratedParser(typeof(CalcLexer), KeywordsAllowedAs = new[] { "Param", "Let", "Default", "Atom" }, Operators = new[] { "Expression" })]
    public static partial class CalcParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(CalcLexer.Token token) => token.Kind switch
        {
            CalcLexer.TokenKind.Newline => "the next entry",
            CalcLexer.TokenKind.Indent => "a mapping or a sequence",
            CalcLexer.TokenKind.Dedent => "the end of the mapping",
            _ => null,
        };
    }
}
