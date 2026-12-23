using MiniDsl;

namespace YamlPlus
{
    /// <summary>
    /// The query's parser, for <see cref="QueryLexer"/>'s grammar. A keyword is a Name where
    /// Field or Path reads one, so a field or a column can be called <c>limit</c>. With
    /// <c>"Name"</c> instead, a keyword would be a Name everywhere, and Unknown, which reads any
    /// Name as a key, would start like <c>'limit' Number</c>: PG003.
    /// </summary>
    [GeneratedParser(typeof(QueryLexer), KeywordsAllowedAs = new[] { "Field", "Path" })]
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
