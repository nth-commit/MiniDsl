namespace MiniDsl
{
    /// <summary>
    /// What MiniDsl reads from a format's attribute, such as [GeneratedYamlLexer], besides its schema, the first argument:
    /// the names of its settings, and the interface that has them. The generator writes the interface into
    /// every project it runs in, so the build of a format's package, which runs it, checks its attribute.
    /// </summary>
    internal static class LexerFormatOptions
    {
        public const string Ebnf = "Ebnf";

        public const string ExtraTerminals = "ExtraTerminals";

        public const string StrictEmptyValues = "StrictEmptyValues";

        public const string Interface = $$"""
            namespace MiniDsl
            {
                /// <summary>
                /// What MiniDsl reads from a format's attribute, whose class carries [GeneratedLexerFormat], besides its
                /// schema, the first argument. MiniDsl finds each setting by its name, so the attribute implements this.
                /// </summary>
                [global::Microsoft.CodeAnalysis.Embedded]
                internal interface ILexerFormatOptions
                {
                    /// <summary>The file name of the grammar the schema names productions of; null for none.</summary>
                    string? {{Ebnf}} { get; }

                    /// <summary>The grammar's terminals, which LexRange reads in a scalar.</summary>
                    string[] {{ExtraTerminals}} { get; }

                    /// <summary>Whether a key with no value has the value null, as JSON Schema reads it. Otherwise it is as if the text left out the key.</summary>
                    bool {{StrictEmptyValues}} { get; }
                }
            }
            """;
    }
}
