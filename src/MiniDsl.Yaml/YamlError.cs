using System.Collections.Generic;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// What MiniDsl.Yaml finds wrong in a YAML document: the <c>Detail</c> of a problem it reports,
    /// one case for each mistake, so a language can word each its own way. The lexer reports
    /// <see cref="Unreadable"/>, <see cref="ManyDocuments"/>, <see cref="DuplicateKey"/> and
    /// <see cref="Alias"/>; the generated <c>CheckKeys</c> reports <see cref="UnknownKey"/>,
    /// <see cref="TooManyKeys"/> and <see cref="MissingKey"/>.
    /// </summary>
    public abstract class YamlError
    {
        private protected YamlError()
        {
        }

        /// <summary>The words MiniDsl.Yaml says the error in, the message of the problem it reports.</summary>
        public abstract string Message { get; }

        public override string ToString() => Message;

        /// <summary>YAML the reader can't read, such as a tab for indentation, with the reader's reason.</summary>
        public sealed class Unreadable : YamlError
        {
            public Unreadable(string reason) => Reason = reason;

            /// <summary>Why the reader stopped, in its words.</summary>
            public string Reason { get; }

            public override string Message => Reason;
        }

        /// <summary>A second document in the text, after <c>---</c>. Nothing after it is read.</summary>
        public sealed class ManyDocuments : YamlError
        {
            public override string Message => "A file holds one YAML document";
        }

        /// <summary>A key its mapping already has. The second key and its value have no tokens.</summary>
        public sealed class DuplicateKey : YamlError
        {
            public DuplicateKey(string name) => Name = name;

            /// <summary>The key, by its value, without quotes.</summary>
            public string Name { get; }

            public override string Message => $"The key '{Name}' appears more than once here";
        }

        /// <summary>An alias, <c>*name</c>, which no grammar reads.</summary>
        public sealed class Alias : YamlError
        {
            public Alias(string name) => Name = name;

            /// <summary>The anchor the alias names.</summary>
            public string Name { get; }

            public override string Message => $"An alias, *{Name}, can't stand here";
        }

        /// <summary>
        /// A key a syntax error is at, which its mapping doesn't allow: a key the grammar doesn't
        /// know there, or one of another mapping. <see cref="Facts"/> says what it could have meant.
        /// </summary>
        public sealed class UnknownKey : YamlError
        {
            public UnknownKey(string keyPath, IReadOnlyList<string> present, UnknownName facts, object? syntax)
            {
                KeyPath = keyPath;
                Present = present;
                Facts = facts;
                Syntax = syntax;
            }

            /// <summary>The key's path, such as <c>steps[1].join.right.key</c>.</summary>
            public string KeyPath { get; }

            /// <summary>The other keys its mapping has, in the text's order.</summary>
            public IReadOnlyList<string> Present { get; }

            /// <summary>
            /// The keys its mapping allows, the one it most likely meant, and the other places it is
            /// allowed, from the grammar. <c>YamlKeys.Unknown(KeyPath, Present, allowed)</c> gives
            /// them again where a language knows a mapping's keys better.
            /// </summary>
            public UnknownName Facts { get; }

            /// <summary>What the syntax error's reporter knew, such as the parser's <c>Diagnostic</c>; null for none.</summary>
            public object? Syntax { get; }

            /// <summary>The key.</summary>
            public string Name => Facts.Name;

            public override string Message => $"The key '{Name}' can't stand here";
        }

        /// <summary>A mapping that breaks an exclusive group of keys its place has, by [ExclusiveKeys].</summary>
        public abstract class KeyGroup : YamlError
        {
            private protected KeyGroup(string mappingPath, IReadOnlyList<string> group, YamlSpan span)
            {
                MappingPath = mappingPath;
                Group = group;
                Span = span;
            }

            /// <summary>The mapping's path, such as <c>steps[1]</c>, or <c>""</c> for the top.</summary>
            public string MappingPath { get; }

            /// <summary>The group's keys, as [ExclusiveKeys] lists them.</summary>
            public IReadOnlyList<string> Group { get; }

            /// <summary>Where the problem is in the text.</summary>
            public YamlSpan Span { get; }

            /// <summary>The group's keys, quoted, as a message lists them.</summary>
            private protected string Keys => "'" + string.Join("', '", Group) + "'";
        }

        /// <summary>A mapping with two or more keys of a group it can have only one of. Its span is the second key's.</summary>
        public sealed class TooManyKeys : KeyGroup
        {
            public TooManyKeys(string mappingPath, IReadOnlyList<string> group, IReadOnlyList<string> present, YamlSpan span)
                : base(mappingPath, group, span) =>
                Present = present;

            /// <summary>The group's keys the mapping has, in the text's order.</summary>
            public IReadOnlyList<string> Present { get; }

            public override string Message => $"The key '{Present[1]}' can't go with '{Present[0]}': this mapping has one of {Keys}";

            public override string ToString() => $"{MappingPath}: {string.Join(", ", Present)} of {string.Join(", ", Group)} at {Span}";
        }

        /// <summary>A mapping with none of the keys of a group it must have one of. Its span is the mapping's.</summary>
        public sealed class MissingKey : KeyGroup
        {
            public MissingKey(string mappingPath, IReadOnlyList<string> group, YamlSpan span)
                : base(mappingPath, group, span)
            {
            }

            public override string Message => $"This mapping needs one of {Keys}";

            public override string ToString() => $"{MappingPath}: none of {string.Join(", ", Group)} at {Span}";
        }
    }
}
