using System.Collections.Generic;
using System.IO;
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
        /// quoted scalar without escapes, is read in place, so each token has its own span. A
        /// value that isn't, such as a folded block or one with escapes, is read on its own, and
        /// its tokens are put at the scalar's start.
        /// </summary>
        private static void Scalar(string text, Scalar scalar, bool isKey, List<Token> tokens, Problems problems)
        {
            var value = scalar.Value;
            var start = scalar.Start.Index;
            if (isKey && IsKeyword(value))
            {
                tokens.Add(new Token(TokenKind.Keyword, value, new Span(start, scalar.End.Index - start)));
                return;
            }

            var offset = scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted ? start + 1 : start;
            if (offset + value.Length <= text.Length && string.CompareOrdinal(text, offset, value, 0, value.Length) == 0)
            {
                tokens.AddRange(LexRange(text, offset, value.Length, problems));
                return;
            }

            var own = new Problems { Stage = problems.Stage };
            foreach (var token in LexRange(value, 0, value.Length, own))
            {
                tokens.Add(new Token(token.Kind, token.Text, new Span(start, 0)));
            }

            foreach (var problem in own.Reported)
            {
                problems.Error(new Span(start, scalar.End.Index - start), problem.Message);
            }
        }
    }
}
