using MiniDsl;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>A shop in YAML: a lexer whose Lex the generator writes over YamlLexer, with Format = "yaml".</summary>
    [GeneratedLexer("shop.ebnf", Format = "yaml", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Word", "Number" })]
    public static partial class ShopLexer
    {
    }

    [GeneratedParser(typeof(ShopLexer))]
    public static partial class ShopParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(ShopLexer.Token token) => null;
    }
}
