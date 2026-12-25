using MiniDsl;
using MiniDsl.Yaml;

namespace Playlists
{
    [GeneratedYamlLexer("playlist.schema.json", Ebnf = "playlist.ebnf", ExtraTerminals = new[] { "Name", "Number", "Text" })]
    public static partial class PlaylistLexer
    {
    }

    [GeneratedParser(typeof(PlaylistLexer), Operators = new[] { "Expression" })]
    public static partial class PlaylistParser
    {
        private static partial string? ExpectedLabel(Expectation at) => at is PlaylistLexer.TokenKind.EndOfFile ? "the end of the value" : null;

        private static partial string? FoundLabel(PlaylistLexer.Token token) => token.Kind == PlaylistLexer.TokenKind.EndOfFile ? "the end of the value" : null;

        private static partial string? ErrorMessage(SchemaError error) => error switch
        {
            NoMatch { Type: "Variable", Text: var text } => $"'{text}' isn't a range: write $ and a name, or a mapping such as {{ past: 3, unit: month }}",
            _ => null,
        };
    }
}
