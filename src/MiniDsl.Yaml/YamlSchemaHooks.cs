using System;
using System.Text.Json.Nodes;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// What a language adds to the JSON Schema its grammar gives. Each method takes a place of the
    /// grammar: a production, or an option of a choice. A language's schema class has a Hooks class
    /// over its own Place enum; override what the language knows, and build it with any runtime
    /// values its schema needs.
    /// </summary>
    public abstract class YamlSchemaHooks<TPlace> where TPlace : struct, Enum
    {
        /// <summary>The description of a place's value, or null for none.</summary>
        public virtual string? Describe(TPlace place) => null;

        /// <summary>Whether an object must have this keyed option's key.</summary>
        public virtual bool IsRequired(TPlace place) => false;

        /// <summary>
        /// Whether the place is in the schema: false for one that only reads errors, such as a
        /// sequence where a mapping goes.
        /// </summary>
        public virtual bool Includes(TPlace place) => true;

        /// <summary>
        /// Whether an option whose key is a terminal, such as <c>KEY Name Expr?</c>, is a catch-all
        /// that reads unknown keys for the binder to report. A catch-all allows no other keys;
        /// otherwise the option allows any key, with its value. Null keeps the rule: an option with a
        /// terminal key is a catch-all when its choice has options with quoted keys too.
        /// </summary>
        public virtual bool? IsCatchAll(TPlace place) => null;

        /// <summary>
        /// The schema of a place's value: <paramref name="schema"/>, as the grammar gives it, or a
        /// replacement, such as a type, an enum, or values known only at runtime.
        /// </summary>
        public virtual JsonObject Value(TPlace place, JsonObject schema) => schema;
    }
}
