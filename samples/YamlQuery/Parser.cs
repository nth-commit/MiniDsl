using MiniDsl;

namespace YamlQuery
{
    /// <summary>The query's parser, for <see cref="QueryLexer"/>'s grammar.</summary>
    [GeneratedParser(typeof(QueryLexer))]
    public static partial class QueryParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(QueryLexer.Token token) => token.Kind switch
        {
            QueryLexer.TokenKind.Newline => "the next entry",
            QueryLexer.TokenKind.Indent => "a mapping or a sequence",
            QueryLexer.TokenKind.Dedent => "the end of the mapping",
            _ => null,
        };
    }
}
