using System;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// Marks a static partial class that gives the JSON Schema of a MiniDsl.Yaml language, from the
    /// grammar of <see cref="Parser"/>, whose lexer is marked [GeneratedYamlLexer] with KEY among
    /// its ExtraTerminals. MiniDsl.Yaml's generator writes the class's <c>Of</c>, a <c>Place</c> enum
    /// with a value for each production and each option of a choice, and <c>Hooks</c>, which adds
    /// what the grammar doesn't hold: descriptions, required keys, value types and runtime values.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GeneratedYamlSchemaAttribute : Attribute
    {
        public GeneratedYamlSchemaAttribute(Type parser) => Parser = parser;

        /// <summary>The parser, marked [GeneratedParser], whose grammar the schema describes.</summary>
        public Type Parser { get; }
    }
}
