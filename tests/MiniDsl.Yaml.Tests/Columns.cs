using MiniDsl;

namespace MiniDsl.Yaml.Tests
{
    [GeneratedYamlLexer("columns.ebnf", ExtraTerminals = new[] { "KEY", "Word" })]
    public static partial class ColumnLexer
    {
    }

    [GeneratedParser(typeof(ColumnLexer), KeywordsAllowedAs = new[] { "Name", "Scalar", "MapKey" }, Starts = new[] { "Doc", "LooseDoc" })]
    public static partial class ColumnParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(ColumnLexer.Token token) => null;

        private static partial string ExtensionOf(Start start) => start == Start.Doc ? ".columns.yaml" : ".loose.yaml";
    }
}
