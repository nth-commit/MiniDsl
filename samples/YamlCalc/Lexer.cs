using MiniDsl.Yaml;

namespace YamlCalc
{
    /// <summary>
    /// Reads a calculation's YAML: MiniDsl.Yaml's generator writes Lex over YamlLexer, and MiniDsl
    /// writes LexRange, which reads each scalar's expression with calc.ebnf's terminals. KEY marks
    /// each key of a mapping, so the grammar tells a let from a print.
    /// </summary>
    [GeneratedYamlLexer("calc.ebnf", ExtraTerminals = new[] { "KEY", "Name", "Number", "Text" })]
    public static partial class CalcLexer
    {
    }
}
