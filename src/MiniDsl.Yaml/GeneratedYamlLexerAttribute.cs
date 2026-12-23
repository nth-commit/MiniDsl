using System;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// Makes the class a lexer of YAML for the grammar in AdditionalFiles named
    /// <see cref="Grammar"/>. MiniDsl writes the lexer's tokens and LexRange, and MiniDsl.Yaml's
    /// generator writes its Lex over <see cref="YamlLexer"/>. A mapping or a sequence inside another
    /// is a block, INDENT to DEDENT, with NEWLINE between its entries, so the grammar's terminals
    /// are NEWLINE, INDENT and DEDENT, and <see cref="ExtraTerminals"/>. A key the grammar quotes is
    /// that keyword, and each other scalar is read with LexRange.
    /// </summary>
    [GeneratedLexerFormat(Layout = new[] { "NEWLINE", "INDENT", "DEDENT" })]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GeneratedYamlLexerAttribute : Attribute
    {
        public GeneratedYamlLexerAttribute(string grammar) => Grammar = grammar;

        /// <summary>The grammar's file name, such as <c>query.ebnf</c>.</summary>
        public string Grammar { get; }

        /// <summary>
        /// The grammar's terminals besides NEWLINE, INDENT and DEDENT: the productions LexRange
        /// reads in a scalar, such as <c>Name</c> and <c>Number</c>. With <c>KEY</c> among them, each
        /// key of a mapping has a KEY token before it, empty, at the key's start: a grammar can then
        /// write <c>Entry ::= KEY 'from' Name</c>, and tell a key from a value that starts with the
        /// same word, and a mapping from a sequence.
        /// </summary>
        public string[] ExtraTerminals { get; set; } = new string[0];
    }
}
