using MiniDsl.Yaml;

namespace YamlCalc
{
    /// <summary>
    /// Reads a calculation's YAML: MiniDsl.Yaml's generator writes Lex over YamlLexer, and MiniDsl
    /// writes LexRange, which reads an expression with calc.ebnf's terminals. calc.schema.json says
    /// which scalars hold one.
    /// </summary>
    [GeneratedYamlLexer("calc.schema.json", Ebnf = "calc.ebnf", ExtraTerminals = new[] { "Name", "Number", "Text" })]
    public static partial class CalcLexer
    {
    }
}
