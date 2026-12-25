using System;
using System.Collections.Generic;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// The case of <see cref="YamlError.Unreadable"/> for a reason SharpYaml gives. SharpYaml's
    /// scanner and parser say what stopped them in a fixed set of messages and nothing else, so
    /// the case is found by the message, word for word, as SharpYaml writes it (with its double
    /// space and its spelling). A reason not here is a plain Unreadable. YamlReasonsTests checks
    /// that SharpYaml still has each message.
    /// </summary>
    internal static class YamlReasons
    {
        /// <summary>The case for each reason, from the reason, the text and the span SharpYaml gives.</summary>
        internal static readonly IReadOnlyDictionary<string, Func<string, string, YamlSpan, YamlError.Unreadable>> Cases =
            new Dictionary<string, Func<string, string, YamlSpan, YamlError.Unreadable>>(StringComparer.Ordinal)
            {
                ["Tabs cannot be used for indentation."] = (r, _, _) => new YamlError.TabIndentation(r),
                ["Tabs cannot be used to indent a block collection."] = (r, _, _) => new YamlError.TabIndentation(r),
                ["While scanning a block scalar, find a tab character where an intendation space is expected."] = (r, _, _) => new YamlError.TabIndentation(r),

                ["While parsing a flow mapping,  did not find expected ',' or '}'."] = (r, t, s) => new YamlError.UnclosedFlow(r, YamlError.Flow.Mapping, OpenFlow(t, s.Start, '{')),
                ["While parsing a flow sequence, did not find expected ',' or ']'."] = (r, t, s) => new YamlError.UnclosedFlow(r, YamlError.Flow.Sequence, OpenFlow(t, s.Start, '[')),

                ["While scanning a quoted scalar, find unexpected end of stream."] = Quote,
                ["While scanning a quoted scalar, find unexpected document indicator."] = Quote,

                ["While parsing a quoted scalar, find unknown escape character."] = (r, _, _) => new YamlError.BadEscape(r),
                ["While parsing a quoted scalar, did not find expected hexdecimal number."] = (r, _, _) => new YamlError.BadEscape(r),
                ["While parsing a quoted scalar, find invalid Unicode character escape code."] = (r, _, _) => new YamlError.BadEscape(r),
                ["Invalid Unicode character escape code."] = (r, _, _) => new YamlError.BadEscape(r),

                ["Mapping values are not allowed in this context."] = (r, _, _) => new YamlError.MisplacedIndicator(r, ':'),
                ["Block sequence entries are not allowed in this context."] = (r, _, _) => new YamlError.MisplacedIndicator(r, '-'),
                ["Mapping keys are not allowed in this context."] = (r, _, _) => new YamlError.MisplacedIndicator(r, '?'),

                ["While parsing a block collection, did not find expected '-' indicator."] = (r, _, _) => new YamlError.ExpectedItem(r),
                ["While parsing a block mapping, did not find expected key."] = (r, _, _) => new YamlError.ExpectedKey(r),
                ["While scanning a simple key, could not find expected ':'."] = (r, _, _) => new YamlError.MissingColon(r),
                ["While scanning for the next token, find character that cannot start any token."] = (r, t, s) => new YamlError.InvalidCharacter(r, s.Start < t.Length ? t[s.Start] : '\0'),
                ["A comment must be separated from the preceding token by whitespace."] = (r, _, _) => new YamlError.CommentWithoutSpace(r),

                ["Flow collection content and closing indicators must be indented more than the containing block."] = (r, _, _) => new YamlError.NotIndented(r),
                ["A quoted scalar continuation must be indented."] = (r, _, _) => new YamlError.NotIndented(r),
            };

        /// <summary>The case of <paramref name="reason"/>, SharpYaml's, at <paramref name="span"/> of <paramref name="text"/>.</summary>
        internal static YamlError.Unreadable Of(string reason, string text, YamlSpan span) =>
            Cases.TryGetValue(reason, out var make) ? make(reason, text, span) : new YamlError.Unreadable(reason);

        /// <summary>A quoted scalar that doesn't close: SharpYaml's span starts at its quote.</summary>
        private static YamlError.Unreadable Quote(string reason, string text, YamlSpan span) =>
            span.Start < text.Length && text[span.Start] is '"' or '\''
                ? new YamlError.UnclosedQuote(reason, text[span.Start], new YamlSpan(span.Start, 1))
                : new YamlError.Unreadable(reason);

        /// <summary>
        /// The <paramref name="open"/> that opened the flow collection still open at
        /// <paramref name="end"/>, which SharpYaml reports where it gave up. It reads the text from
        /// the start: a bracket opens a flow where a node can start, after a key's <c>:</c>, an item's
        /// <c>-</c>, the indentation, or inside another flow, and not inside a plain scalar, a quoted
        /// one, a comment or a block scalar. Null when the innermost open flow isn't <paramref name="open"/>.
        /// </summary>
        internal static YamlSpan? OpenFlow(string text, int end, char open)
        {
            var flows = new Stack<int>();
            var lineIndent = 0;
            var blockIndent = -1;
            for (var i = 0; i < Math.Min(end, text.Length); i++)
            {
                var c = text[i];
                if (i == 0 || text[i - 1] == '\n')
                {
                    lineIndent = Indent(text, i);
                    if (blockIndent >= 0 && flows.Count == 0)
                    {
                        // A block scalar's lines are its text, more indented than its key, or blank.
                        if (lineIndent > blockIndent || IsBlank(text, i))
                        {
                            i = LineEnd(text, i) - 1;
                            continue;
                        }

                        blockIndent = -1;
                    }
                }

                if (c is '"' or '\'' && StartsNode(text, i, flows.Count > 0))
                {
                    i = QuoteEnd(text, i);
                    continue;
                }

                if (c == '#' && (i == 0 || char.IsWhiteSpace(text[i - 1])))
                {
                    i = LineEnd(text, i) - 1;
                    continue;
                }

                if (c is '[' or '{' && StartsNode(text, i, flows.Count > 0))
                {
                    flows.Push(i);
                }
                else if (c is ']' or '}' && flows.Count > 0)
                {
                    flows.Pop();
                }
                else if (c is '|' or '>' && flows.Count == 0 && StartsNode(text, i, false))
                {
                    blockIndent = lineIndent;
                    i = LineEnd(text, i) - 1;
                }
            }

            return flows.Count > 0 && text[flows.Peek()] == open ? new YamlSpan(flows.Peek(), 1) : (YamlSpan?)null;
        }

        /// <summary>Whether a node can start at <paramref name="at"/>: after the indentation, a <c>: </c>, a <c>- </c> or a <c>? </c>, or inside a flow after an opener, a comma or a <c>:</c>.</summary>
        private static bool StartsNode(string text, int at, bool inFlow)
        {
            var i = at - 1;
            while (i >= 0 && text[i] is ' ' or '\t')
            {
                i--;
            }

            if (i < 0 || text[i] == '\n')
            {
                return true;
            }

            if (inFlow)
            {
                return text[i] is '[' or '{' or ',' or ':';
            }

            return text[i] is ':' or '-' or '?' && i < at - 1 && (i == 0 || text[i - 1] is ' ' or '\t' or '\n' || text[i] == ':');
        }

        /// <summary>Where the quoted scalar that starts at <paramref name="at"/> ends: its closing quote, or the end of the text.</summary>
        private static int QuoteEnd(string text, int at)
        {
            var quote = text[at];
            for (var i = at + 1; i < text.Length; i++)
            {
                if (quote == '"' && text[i] == '\\')
                {
                    i++;
                }
                else if (text[i] == quote)
                {
                    if (quote == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
                    {
                        i++;
                        continue;
                    }

                    return i;
                }
            }

            return text.Length;
        }

        private static int Indent(string text, int lineStart)
        {
            var i = lineStart;
            while (i < text.Length && text[i] == ' ')
            {
                i++;
            }

            return i - lineStart;
        }

        private static bool IsBlank(string text, int lineStart)
        {
            var i = lineStart;
            while (i < text.Length && text[i] is ' ' or '\t' or '\r')
            {
                i++;
            }

            return i >= text.Length || text[i] == '\n';
        }

        private static int LineEnd(string text, int at)
        {
            var end = text.IndexOf('\n', at);
            return end < 0 ? text.Length : end;
        }
    }
}
