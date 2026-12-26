using System;

namespace MiniDsl
{
    /// <summary>
    /// Says that an attribute marks a lexer whose Lex a format's generator writes, as
    /// <see cref="Yaml.GeneratedYamlLexerAttribute"/> does. MiniDsl finds the attribute by this
    /// one's full name, so a format package carries its own copy. The attribute's first argument is a
    /// JSON Schema of the format's text, and its other settings are those of <see cref="ILexerFormatOptions"/>.
    /// MiniDsl writes the lexer's tokens and LexRange, for the terminals <see cref="Layout"/>, KEY,
    /// Scalar, and the attribute's ExtraTerminals.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GeneratedLexerFormatAttribute : Attribute
    {
        /// <summary>The terminals the format's Lex makes from its structure, such as NEWLINE, INDENT and DEDENT.</summary>
        public string[] Layout { get; set; } = new string[0];
    }
}
