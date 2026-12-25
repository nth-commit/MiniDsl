using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpYaml;
using SharpYaml.Events;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// Reads YAML with SharpYaml and gives it as a MiniDsl language's tokens, so a grammar can
    /// describe the YAML's shape and the expressions in its values. SharpYaml reads block
    /// scalars, quoting, anchors and flow collections. The tokens are those of an indented
    /// language:
    /// <list type="bullet">
    /// <item>A mapping or a sequence inside another is a block, INDENT to DEDENT. The document's own is not.</item>
    /// <item>NEWLINE comes between two entries of a mapping, and between two items of a sequence.</item>
    /// <item>A key whose text the grammar quotes is that keyword, quoted in the YAML or not.</item>
    /// <item>With KEY among the grammar's terminals, each key of a mapping has a KEY before it, empty, at its start, so a grammar can tell a key from a value and a mapping from a sequence.</item>
    /// <item>Any other scalar is what the language's LexRange reads in its value.</item>
    /// <item>A key a mapping already has, by its value, quoted or not, is an error at the second, "The key 'x' appears more than once here". The second key and its value have no tokens, so the grammar and the binder see the first only.</item>
    /// <item>Each error's Detail is a <see cref="YamlError"/>: <see cref="YamlError.DuplicateKey"/>, <see cref="YamlError.Unreadable"/> or a case of it, by SharpYaml's reason, <see cref="YamlError.ManyDocuments"/> or <see cref="YamlError.Alias"/>. A problem LexRange reports keeps its own.</item>
    /// </list>
    /// So the grammar lists NEWLINE, INDENT and DEDENT, and the generated parser recovers from a
    /// broken entry as it does from a broken line.
    /// </summary>
    /// <remarks>
    /// Every span is in the YAML text. A value whose text is in the YAML as it stands, such as a
    /// plain scalar or a quoted one without escapes, is read in place. A value that isn't, such as
    /// a folded block or a double-quoted one with escapes, is read on its own, and each token and
    /// problem is moved to where its characters are in the YAML. In a quoted scalar, the first and
    /// last tokens' extents take in the quotes, so a node covers the whole scalar while the
    /// tokens' highlights leave the quotes out. An alias, a second document, and YAML SharpYaml
    /// can't read are errors, each with an Error token. An anchor or a tag on a scalar is left
    /// out of its tokens.
    /// </remarks>
    public static class YamlLexer
    {
        /// <summary>The tokens of <paramref name="text"/>, ending with an EndOfFile token.</summary>
        public static IReadOnlyList<TToken> Lex<TToken>(string text, IYamlTokens<TToken> language)
        {
            var tokens = new List<TToken>();
            var parser = Parser.CreateParser(new StringReader(text));
            var open = new Stack<Collection>();
            var documents = 0;
            // While a repeated key's value is left out: -1 for none, 0 before its value starts,
            // and otherwise how deep in its collections the events are.
            var skipping = -1;
            try
            {
                while (parser.MoveNext())
                {
                    var current = parser.Current!;
                    var span = YamlSpan.FromBounds(current.Start.Index, current.End.Index);
                    if (skipping >= 0 && current is MappingStart or SequenceStart or MappingEnd or SequenceEnd or SharpYaml.Events.Scalar or AnchorAlias)
                    {
                        if (skipping == 0)
                        {
                            open.Peek().Nodes++;
                        }

                        skipping += current is MappingStart or SequenceStart ? 1 : current is MappingEnd or SequenceEnd ? -1 : 0;
                        if (skipping == 0)
                        {
                            skipping = -1;
                        }

                        continue;
                    }

                    switch (current)
                    {
                        case DocumentStart when ++documents > 1:
                            Report(language, new YamlSpan(span.Start, 0), new YamlError.ManyDocuments());
                            tokens.Add(language.Layout(YamlLayout.Error, new YamlSpan(span.Start, 0)));
                            return End(text, tokens, language);
                        case MappingStart or SequenceStart:
                            Node(open, tokens, language, span.Start);
                            if (open.Count > 0)
                            {
                                tokens.Add(language.Layout(YamlLayout.Indent, new YamlSpan(span.Start, 0)));
                            }

                            open.Push(new Collection(current is MappingStart));
                            break;
                        case MappingEnd or SequenceEnd:
                            open.Pop();
                            if (open.Count > 0)
                            {
                                tokens.Add(language.Layout(YamlLayout.Dedent, new YamlSpan(span.End, 0)));
                            }

                            break;
                        case Scalar scalar:
                            var isKey = open.Count > 0 && open.Peek().AtKey;
                            if (isKey && !open.Peek().Keys.Add(scalar.Value))
                            {
                                Report(language, Content(text, span), new YamlError.DuplicateKey(scalar.Value));
                                open.Peek().Nodes++;
                                skipping = 0;
                                break;
                            }

                            Node(open, tokens, language, span.Start);
                            if (isKey && language.MarksKeys)
                            {
                                tokens.Add(language.Layout(YamlLayout.Key, new YamlSpan(span.Start, 0)));
                            }

                            Scalar(text, scalar, span, isKey, tokens, language);
                            break;
                        case AnchorAlias alias:
                            Node(open, tokens, language, span.Start);
                            Report(language, span, new YamlError.Alias(alias.Value));
                            tokens.Add(language.Layout(YamlLayout.Error, new YamlSpan(span.Start, 0)));
                            break;
                    }
                }
            }
            catch (YamlException e)
            {
                var start = System.Math.Min(e.Start.Index, text.Length);
                var end = System.Math.Max(start, System.Math.Min(e.End.Index, text.Length));
                var reported = YamlSpan.FromBounds(start, end);
                Report(language, reported, YamlReasons.Of(e.Reason ?? e.Message, text, reported));
                tokens.Add(language.Layout(YamlLayout.Error, new YamlSpan(start, 0)));
            }

            return End(text, tokens, language);
        }

        /// <summary>Reports <paramref name="error"/> at <paramref name="span"/>, in its own words.</summary>
        private static void Report<TToken>(IYamlTokens<TToken> language, YamlSpan span, YamlError error) => language.Error(span, error.Message, error);

        private static IReadOnlyList<TToken> End<TToken>(string text, List<TToken> tokens, IYamlTokens<TToken> language)
        {
            tokens.Add(language.Layout(YamlLayout.EndOfFile, new YamlSpan(text.Length, 0)));
            return tokens;
        }

        /// <summary>An open mapping or sequence: how many nodes it holds so far.</summary>
        private sealed class Collection
        {
            public Collection(bool isMapping) => IsMapping = isMapping;

            public bool IsMapping { get; }

            public int Nodes { get; set; }

            /// <summary>The keys the mapping has had so far, each as its value, quotes aside.</summary>
            public HashSet<string> Keys { get; } = new HashSet<string>(System.StringComparer.Ordinal);

            /// <summary>Whether the next node is a key: in a mapping, every other node is.</summary>
            public bool AtKey => IsMapping && Nodes % 2 == 0;
        }

        /// <summary>A node starts in the open collection: a key or an item after the first gets a NEWLINE before it.</summary>
        private static void Node<TToken>(Stack<Collection> open, List<TToken> tokens, IYamlTokens<TToken> language, int start)
        {
            if (open.Count == 0)
            {
                return;
            }

            var collection = open.Peek();
            if ((collection.AtKey || !collection.IsMapping) && collection.Nodes > 0)
            {
                tokens.Add(language.Layout(YamlLayout.Newline, new YamlSpan(start, 0)));
            }

            collection.Nodes++;
        }

        /// <summary>
        /// The scalar's own text in <paramref name="node"/>, after its properties: an anchor, such
        /// as <c>&amp;base</c>, and a tag, such as <c>!!str</c>, each with the space after it.
        /// </summary>
        internal static YamlSpan Content(string text, YamlSpan node)
        {
            var at = node.Start;
            var end = System.Math.Min(node.End, text.Length);
            while (at < end && text[at] is '&' or '!')
            {
                while (at < end && !char.IsWhiteSpace(text[at]))
                {
                    at++;
                }

                while (at < end && char.IsWhiteSpace(text[at]))
                {
                    at++;
                }
            }

            return YamlSpan.FromBounds(at, System.Math.Max(at, node.End));
        }

        /// <summary>A scalar's tokens: a keyword for a key the grammar quotes, and otherwise what LexRange reads in its value.</summary>
        private static void Scalar<TToken>(string text, Scalar scalar, YamlSpan node, bool isKey, List<TToken> tokens, IYamlTokens<TToken> language)
        {
            var value = scalar.Value;
            var whole = Content(text, node);
            var quoted = scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted;
            var offset = quoted ? whole.Start + 1 : whole.Start;
            if (isKey && language.IsKeyword(value))
            {
                var keyword = language.Keyword(value, quoted ? new YamlSpan(offset, System.Math.Max(0, whole.Length - 2)) : whole);
                tokens.Add(language.Moved(keyword, language.SpanOf(keyword), whole));
                return;
            }

            var problems = new List<YamlProblem>();
            List<TToken> read;
            if (offset + value.Length <= text.Length && string.CompareOrdinal(text, offset, value, 0, value.Length) == 0)
            {
                read = language.LexRange(text, offset, value.Length, problems).ToList();
            }
            else
            {
                var map = ScalarPositions.Map(text, whole, value, scalar.Style == ScalarStyle.DoubleQuoted);
                read = language.LexRange(value, 0, value.Length, problems)
                    .Select(t => language.Moved(t, ScalarPositions.Move(language.SpanOf(t), map, whole.Start), ScalarPositions.Move(language.ExtentOf(t), map, whole.Start)))
                    .ToList();
                problems = problems.Select(p => new YamlProblem(ScalarPositions.Move(p.Span, map, whole.Start), p.Message, p.Detail)).ToList();
            }

            foreach (var problem in problems)
            {
                language.Error(problem.Span, problem.Message, problem.Detail);
            }

            // A quoted scalar's nodes cover its quotes.
            if (quoted && read.Count > 0)
            {
                var first = read[0];
                read[0] = language.Moved(first, language.SpanOf(first), YamlSpan.FromBounds(whole.Start, language.ExtentOf(first).End));
                var last = read[read.Count - 1];
                read[read.Count - 1] = language.Moved(last, language.SpanOf(last), YamlSpan.FromBounds(language.ExtentOf(last).Start, whole.End));
            }

            tokens.AddRange(read);
        }
    }

    /// <summary>Where the characters of a scalar's value are in the YAML.</summary>
    internal static class ScalarPositions
    {
        /// <summary>
        /// Where each character of <paramref name="value"/> is in the YAML, within the scalar at
        /// <paramref name="scalar"/>; null when they can't be matched. Each character is matched to
        /// the next one in the YAML that is the same, or, for a space or a line break, to a line
        /// break, which is how a block folds its lines. Indentation, quotes and block indicators
        /// are what is skipped. With <paramref name="escapes"/>, as in a double-quoted scalar, an
        /// escape gives one character, at its backslash.
        /// </summary>
        public static int[]? Map(string text, YamlSpan scalar, string value, bool escapes)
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

        /// <summary>How long the escape at <paramref name="at"/> is: a backslash, a letter, and the hex digits of \x, \u or \U.</summary>
        private static int EscapeLength(string text, int at) =>
            at + 1 >= text.Length ? 1 : text[at + 1] switch
            {
                'x' => 4,
                'u' => 6,
                'U' => 10,
                _ => 2,
            };

        /// <summary>A span of the value, as a span of the YAML: from its first character to its last. Without a map, an empty span at <paramref name="fallback"/>.</summary>
        public static YamlSpan Move(YamlSpan span, int[]? map, int fallback)
        {
            if (map == null || map.Length == 0)
            {
                return new YamlSpan(fallback, 0);
            }

            if (span.Start >= map.Length)
            {
                return new YamlSpan(map[map.Length - 1] + 1, 0);
            }

            var first = map[span.Start];
            return span.Length == 0
                ? new YamlSpan(first, 0)
                : YamlSpan.FromBounds(first, map[System.Math.Min(span.End, map.Length) - 1] + 1);
        }
    }
}
