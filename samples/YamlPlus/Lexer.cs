using MiniDsl;

namespace YamlPlus
{
    /// <summary>
    /// The query's lexer. With <c>Format = "yaml"</c>, MiniDsl.Yaml's generator writes Lex over YamlLexer,
    /// which reads the YAML with SharpYaml and gives it as an indented language: a nested mapping
    /// is a block, INDENT to DEDENT, with NEWLINE between its entries. A key the grammar quotes,
    /// such as <c>fields</c>, is that keyword. Any other scalar is an expression, which LexRange
    /// reads with the grammar's own terminals. Spans are offsets in the YAML.
    /// </summary>
    [GeneratedLexer("query.ebnf", Format = "yaml", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Name", "Number" })]
    public static partial class QueryLexer
    {
    }
}
