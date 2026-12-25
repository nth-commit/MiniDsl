using System;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// Makes the class a lexer of YAML for the JSON Schema in AdditionalFiles named
    /// <see cref="Schema"/>. MiniDsl writes the lexer's tokens and LexRange, and MiniDsl.Yaml's
    /// generator writes its Lex over <see cref="YamlLexer"/>, which gives the YAML's structure and a
    /// Scalar for each scalar. The parser reads them by the schema: a value whose schema has
    /// <c>"$ebnf": "Expression"</c> is read with that production of <see cref="Ebnf"/>.
    /// </summary>
    [GeneratedLexerFormat(Layout = new[] { "NEWLINE", "INDENT", "DEDENT" })]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GeneratedYamlLexerAttribute : Attribute
    {
        public GeneratedYamlLexerAttribute(string schema) => Schema = schema;

        /// <summary>The schema's file name, which ends with <c>.schema.json</c>, such as <c>query.schema.json</c>.</summary>
        public string Schema { get; }

        /// <summary>
        /// The file name of the grammar the schema's <c>$ebnf</c>s name productions of, such as
        /// <c>query.ebnf</c>. A schema with none needs no grammar.
        /// </summary>
        public string? Ebnf { get; set; }

        /// <summary>
        /// The grammar's terminals: the productions LexRange reads in a scalar, such as <c>Name</c>
        /// and <c>Number</c>.
        /// </summary>
        public string[] ExtraTerminals { get; set; } = new string[0];
    }
}
