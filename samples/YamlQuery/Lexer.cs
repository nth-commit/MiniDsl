using System.Collections.Generic;
using System.IO;
using System.Linq;
using MiniDsl;
using SharpYaml;
using SharpYaml.Events;

namespace YamlQuery
{
    /// <summary>
    /// The query's lexer. SharpYaml reads the YAML, so block scalars, quoting, anchors and flow
    /// collections are its work. The tokens are those of an indented language: a mapping or a
    /// sequence inside another is a block, INDENT to DEDENT, and NEWLINE comes between the
    /// entries of a mapping and the items of a sequence. The generated parser then recovers from
    /// an error entry by entry, as it does line by line. A key that the grammar quotes, such as
    /// <c>fields</c>, becomes that keyword. Any other scalar is an expression, which
    /// <see cref="LexRange"/> reads with the grammar's own terminals. Spans are offsets in the YAML.
    /// </summary>
    [GeneratedLexer("query.ebnf", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Name", "Number" })]
    public static partial class QueryLexer
    {
        /// <summary>An open mapping or sequence: how many nodes it holds so far.</summary>
        private sealed class Collection
        {
            public Collection(bool isMapping) => IsMapping = isMapping;

            public bool IsMapping { get; }

            public int Nodes { get; set; }

            /// <summary>Whether the next node is a key: in a mapping, every other node is.</summary>
            public bool AtKey => IsMapping && Nodes % 2 == 0;
        }

        public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
        {
            var tokens = new List<Token>();
            var parser = Parser.CreateParser(new StringReader(text));
            var open = new Stack<Collection>();
            try
            {
                while (parser.MoveNext())
                {
                    var current = parser.Current!;
                    var start = current.Start.Index;
                    switch (current)
                    {
                        case MappingStart or SequenceStart:
                            Node(open, tokens, start);
                            if (open.Count > 0)
                            {
                                tokens.Add(new Token(TokenKind.Indent, "", new Span(start, 0)));
                            }

                            open.Push(new Collection(current is MappingStart));
                            break;
                        case MappingEnd or SequenceEnd:
                            open.Pop();
                            if (open.Count > 0)
                            {
                                tokens.Add(new Token(TokenKind.Dedent, "", new Span(current.End.Index, 0)));
                            }

                            break;
                        case Scalar scalar:
                            var isKey = open.Count > 0 && open.Peek().AtKey;
                            Node(open, tokens, start);
                            Scalar(text, scalar, isKey, tokens, problems);
                            break;
                        case AnchorAlias alias:
                            Node(open, tokens, start);
                            problems.Error(new Span(start, current.End.Index - start), $"An alias, *{alias.Value}, can't stand in a query");
                            tokens.Add(new Token(TokenKind.Error, "", new Span(start, 0)));
                            break;
                    }
                }
            }
            catch (YamlException e)
            {
                var at = System.Math.Min(e.Start.Index, text.Length);
                problems.Error(new Span(at, System.Math.Max(0, System.Math.Min(e.End.Index, text.Length) - at)), e.Reason ?? e.Message);
                tokens.Add(new Token(TokenKind.Error, "", new Span(at, 0)));
            }

            tokens.Add(new Token(TokenKind.EndOfFile, "", new Span(text.Length, 0)));
            return tokens;
        }

        /// <summary>
        /// A node starts in the open collection: a key of a mapping, or an item of a sequence,
        /// after the first gets a NEWLINE before it.
        /// </summary>
        private static void Node(Stack<Collection> open, List<Token> tokens, int start)
        {
            if (open.Count == 0)
            {
                return;
            }

            var collection = open.Peek();
            if ((collection.AtKey || !collection.IsMapping) && collection.Nodes > 0)
            {
                tokens.Add(new Token(TokenKind.Newline, "\n", new Span(start, 0)));
            }

            collection.Nodes++;
        }

        /// <summary>
        /// A scalar's tokens: a keyword for a key the grammar quotes, and otherwise what LexRange
        /// reads in its value. A value whose text is in the YAML as it stands, such as a plain or
        /// quoted scalar without escapes, is read in place. A value that isn't, such as a block or
        /// one with escapes, is read on its own, and each token and problem is moved to where its
        /// characters are in the YAML. In a quoted scalar, the first and last tokens' extents take
        /// in the quotes, so the nodes that hold them cover the whole scalar.
        /// </summary>
        private static void Scalar(string text, Scalar scalar, bool isKey, List<Token> tokens, Problems problems)
        {
            var value = scalar.Value;
            var start = scalar.Start.Index;
            var whole = new Span(start, scalar.End.Index - start);
            if (isKey && IsKeyword(value))
            {
                tokens.Add(new Token(TokenKind.Keyword, value, whole));
                return;
            }

            var quoted = scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted;
            var offset = quoted ? start + 1 : start;
            IReadOnlyList<Token> read;
            if (offset + value.Length <= text.Length && string.CompareOrdinal(text, offset, value, 0, value.Length) == 0)
            {
                read = LexRange(text, offset, value.Length, problems);
            }
            else
            {
                var map = Positions(text, whole, value, scalar.Style == ScalarStyle.DoubleQuoted);
                var own = new Problems { Stage = problems.Stage };
                read = LexRange(value, 0, value.Length, own)
                    .Select(t => new Token(t.Kind, t.Text, Moved(t.Span, map, start)))
                    .ToList();
                foreach (var problem in own.Reported)
                {
                    problems.Error(Moved(problem.Span, map, start), problem.Message);
                }
            }

            // A quoted scalar's nodes cover its quotes: its first token's extent starts at the
            // opening quote, and its last one's ends at the closing quote. Highlights and errors
            // keep the tokens' own spans.
            var list = read.ToList();
            if (quoted && list.Count > 0)
            {
                var first = list[0];
                list[0] = first.WithExtent(Span.FromBounds(whole.Start, first.Extent.End));
                var last = list[^1];
                list[^1] = last.WithExtent(Span.FromBounds(last.Extent.Start, whole.End));
            }

            tokens.AddRange(list);
        }

        /// <summary>
        /// Where each character of <paramref name="value"/> is in the YAML, within the scalar at
        /// <paramref name="scalar"/>; null when they can't be matched. Each character is matched to
        /// the next one in the YAML that is the same, or, for a space or a line break, to a line
        /// break, which is how a block folds its lines. Indentation, quotes, escapes and block
        /// indicators are what is skipped. In a double-quoted scalar, an escape gives one character,
        /// at its backslash.
        /// </summary>
        private static int[]? Positions(string text, Span scalar, string value, bool escapes)
        {
            var map = new int[value.Length];
            var at = scalar.Start;
            var end = System.Math.Min(scalar.End, text.Length);
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                while (at < end && text[at] != c && !(c is ' ' or '\n' && text[at] == '\n') && !(escapes && text[at] == '\\'))
                {
                    at++;
                }

                if (at >= end)
                {
                    return null;
                }

                map[i] = at;
                at += escapes && text[at] == '\\' ? EscapeLength(text, at) : 1;
            }

            return map;
        }

        /// <summary>How long the escape at <paramref name="at"/> is: a backslash, a letter, and the hex digits of \\x, \\u or \\U.</summary>
        private static int EscapeLength(string text, int at) =>
            at + 1 >= text.Length ? 1 : text[at + 1] switch
            {
                'x' => 4,
                'u' => 6,
                'U' => 10,
                _ => 2,
            };

        /// <summary>A span of the value, as a span of the YAML: from its first character to its last.</summary>
        private static Span Moved(Span span, int[]? map, int fallback)
        {
            if (map == null || map.Length == 0)
            {
                return new Span(fallback, 0);
            }

            var first = map[System.Math.Min(span.Start, map.Length - 1)];
            if (span.Length == 0)
            {
                return new Span(span.Start < map.Length ? first : map[map.Length - 1] + 1, 0);
            }

            return Span.FromBounds(first, map[System.Math.Min(span.End, map.Length) - 1] + 1);
        }
    }
}
