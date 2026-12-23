using MiniDsl;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>A shop in YAML: a lexer whose Lex MiniDsl.Yaml's generator writes over YamlLexer.</summary>
    [GeneratedYamlLexer("shop.ebnf", ExtraTerminals = new[] { "Word", "Number" })]
    public static partial class ShopLexer
    {
    }

    // An item may be named for a keyword of the shop, such as name.
    [GeneratedParser(typeof(ShopLexer), KeywordsAllowedAs = new[] { "Word" })]
    public static partial class ShopParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(ShopLexer.Token token) => null;
    }
}
