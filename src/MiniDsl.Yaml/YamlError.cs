namespace MiniDsl.Yaml
{
    /// <summary>
    /// What MiniDsl.Yaml finds wrong in a YAML document: the <c>Detail</c> of a problem it reports,
    /// one case for each mistake, so a language can word each its own way. The lexer reports
    /// <see cref="Unreadable"/>, or one of the cases that derive from it, <see cref="ManyDocuments"/>, <see cref="DuplicateKey"/> and
    /// <see cref="Alias"/>. What a document's schema doesn't allow is the parser's <c>SchemaError</c>.
    /// </summary>
    public abstract class YamlError
    {
        private protected YamlError()
        {
        }

        /// <summary>The words MiniDsl.Yaml says the error in, the message of the problem it reports.</summary>
        public abstract string Message { get; }

        public override string ToString() => Message;

        /// <summary>
        /// YAML the reader can't read, with the reader's reason. A mistake the reader names is one
        /// of the cases below, which derive from this one, so a language can word each, and words
        /// the rest from this. An Unreadable that is none of them is a reason MiniDsl.Yaml doesn't know.
        /// </summary>
        public class Unreadable : YamlError
        {
            public Unreadable(string reason) => Reason = reason;

            /// <summary>Why the reader stopped, in its words.</summary>
            public string Reason { get; }

            public override string Message => Reason;
        }

        /// <summary>Which collection a flow is, <c>{ }</c> or <c>[ ]</c>.</summary>
        public enum Flow
        {
            /// <summary><c>{ a: 1 }</c></summary>
            Mapping,

            /// <summary><c>[ a, b ]</c></summary>
            Sequence,
        }

        /// <summary>A tab where YAML wants spaces: indenting a line, a block collection or a block scalar.</summary>
        public sealed class TabIndentation : Unreadable
        {
            public TabIndentation(string reason)
                : base(reason)
            {
            }
        }

        /// <summary>A flow collection, <c>{</c> or <c>[</c>, that doesn't close before the text ends or the block it is in does.</summary>
        public sealed class UnclosedFlow : Unreadable
        {
            public UnclosedFlow(string reason, Flow kind, YamlSpan? open)
                : base(reason)
            {
                Kind = kind;
                Open = open;
            }

            public Flow Kind { get; }

            /// <summary>The <c>{</c> or <c>[</c> that opened it; null where the text doesn't show which.</summary>
            public YamlSpan? Open { get; }
        }

        /// <summary>A quoted scalar whose closing quote doesn't come before the text, or the document, ends.</summary>
        public sealed class UnclosedQuote : Unreadable
        {
            public UnclosedQuote(string reason, char quote, YamlSpan open)
                : base(reason)
            {
                Quote = quote;
                Open = open;
            }

            /// <summary><c>"</c> or <c>'</c>.</summary>
            public char Quote { get; }

            /// <summary>The opening quote.</summary>
            public YamlSpan Open { get; }
        }

        /// <summary>An escape in a double-quoted scalar that YAML doesn't have, such as <c>\q</c>, or a bad <c>\x</c> or <c>\u</c>.</summary>
        public sealed class BadEscape : Unreadable
        {
            public BadEscape(string reason)
                : base(reason)
            {
            }
        }

        /// <summary>
        /// An indicator where none can be: a <c>:</c> after a value, as in <c>a: b: c</c>, after a
        /// line without one, or on a line indented deeper than its siblings; a <c>-</c> after a key
        /// on its line; or a <c>?</c>. The problem is at the indicator.
        /// </summary>
        public sealed class MisplacedIndicator : Unreadable
        {
            public MisplacedIndicator(string reason, char indicator)
                : base(reason) =>
                Indicator = indicator;

            /// <summary><c>:</c>, <c>-</c> or <c>?</c>.</summary>
            public char Indicator { get; }
        }

        /// <summary>A line in a block sequence that isn't an item, usually one indented less than the items, or a key after them.</summary>
        public sealed class ExpectedItem : Unreadable
        {
            public ExpectedItem(string reason)
                : base(reason)
            {
            }
        }

        /// <summary>Something in a block mapping that isn't a key, such as a stray <c>]</c> or <c>}</c>, or a line indented less than the keys.</summary>
        public sealed class ExpectedKey : Unreadable
        {
            public ExpectedKey(string reason)
                : base(reason)
            {
            }
        }

        /// <summary>A key whose <c>:</c> doesn't come on its line, or within the length YAML allows a key.</summary>
        public sealed class MissingColon : Unreadable
        {
            public MissingColon(string reason)
                : base(reason)
            {
            }
        }

        /// <summary>A character no YAML token starts with, <c>@</c> or a backquote, which a plain scalar can't start with either.</summary>
        public sealed class InvalidCharacter : Unreadable
        {
            public InvalidCharacter(string reason, char character)
                : base(reason) =>
                Character = character;

            public char Character { get; }
        }

        /// <summary>A <c>#</c> right after a token, such as a closing quote, with no space between.</summary>
        public sealed class CommentWithoutSpace : Unreadable
        {
            public CommentWithoutSpace(string reason)
                : base(reason)
            {
            }
        }

        /// <summary>A line of a flow collection, or of a quoted scalar, indented no deeper than the block that holds it.</summary>
        public sealed class NotIndented : Unreadable
        {
            public NotIndented(string reason)
                : base(reason)
            {
            }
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

        /// <summary>An alias, <c>*name</c>, which no document can have.</summary>
        public sealed class Alias : YamlError
        {
            public Alias(string name) => Name = name;

            /// <summary>The anchor the alias names.</summary>
            public string Name { get; }

            public override string Message => $"An alias, *{Name}, can't stand here";
        }
    }
}
