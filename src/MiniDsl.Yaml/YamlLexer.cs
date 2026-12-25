using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpYaml;
using SharpYaml.Events;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// Reads YAML with SharpYaml and gives it as a MiniDsl language's tokens, which a parser
    /// generated from a JSON Schema reads. SharpYaml reads block scalars, quoting, anchors and flow
    /// collections. The tokens are those of an indented language:
    /// <list type="bullet">
    /// <item>A mapping or a sequence inside another is a block, INDENT to DEDENT. The document's own is not.</item>
    /// <item>NEWLINE comes between two entries of a mapping, and between two items of a sequence.</item>
    /// <item>Each key of a mapping has a KEY before it, empty, at its start, which tells a mapping from a sequence.</item>
    /// <item>A scalar, a key included, is one Scalar token. What it holds depends on its place in the schema, so the parser reads that, with <see cref="LexScalar"/>.</item>
    /// <item>A key a mapping already has, by its value, quoted or not, is an error at the second, "The key 'x' appears more than once here". The second key and its value have no tokens, so the parser and the binder see the first only.</item>
    /// <item>Each error's Detail is a <see cref="YamlError"/>: <see cref="YamlError.DuplicateKey"/>, <see cref="YamlError.Unreadable"/> or a case of it, by SharpYaml's reason, <see cref="YamlError.ManyDocuments"/> or <see cref="YamlError.Alias"/>. A problem LexRange reports keeps its own.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// Every span is in the YAML text. A Scalar's extent takes in its quotes, or a block's <c>|</c> or
    /// <c>&gt;</c>, and its span leaves them out. An alias, a second document, and YAML SharpYaml can't
    /// read are errors, each with an Error token. An anchor or a tag on a scalar is left out of its token.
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
                            if (isKey)
                            {
                                tokens.Add(language.Layout(YamlLayout.Key, new YamlSpan(span.Start, 0)));
                            }

                            tokens.Add(Scalar(text, scalar, span, language));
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

        /// <summary>A scalar's token, in <paramref name="node"/>, without its anchor and tag.</summary>
        private static TToken Scalar<TToken>(string text, Scalar scalar, YamlSpan node, IYamlTokens<TToken> language)
        {
            var whole = Content(text, node);
            var quoted = scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted;
            var span = InPlace(text, whole, scalar.Value, quoted)
                ? new YamlSpan(quoted ? whole.Start + 1 : whole.Start, scalar.Value.Length)
                : ScalarPositions.Move(new YamlSpan(0, scalar.Value.Length), ScalarPositions.Map(text, whole, scalar.Value, quoted && text[whole.Start] == '"'), whole.Start);
            var extent = quoted ? whole
                : scalar.Style is ScalarStyle.Literal or ScalarStyle.Folded ? YamlSpan.FromBounds(whole.Start, span.End)
                : span;
            return language.Scalar(scalar.Value, span, extent);
        }

        /// <summary>Whether a scalar's <paramref name="value"/> is in the YAML as it stands, after its quote.</summary>
        private static bool InPlace(string text, YamlSpan whole, string value, bool quoted)
        {
            var offset = quoted ? whole.Start + 1 : whole.Start;
            return offset + value.Length <= text.Length && string.CompareOrdinal(text, offset, value, 0, value.Length) == 0;
        }

        /// <summary>
        /// The tokens LexRange reads in one scalar's <paramref name="value"/>, with spans in
        /// <paramref name="text"/>, where the scalar is <paramref name="whole"/>, its quotes included.
        /// Its problems go to the language. A value in the YAML as it stands, such as a plain scalar or
        /// a quoted one without escapes, is read in place. Another, such as a folded block or a
        /// double-quoted one with escapes, is read on its own, and each token and problem is moved to
        /// where its characters are in the YAML. In a quoted scalar, the first and last tokens'
        /// extents take in the quotes, so a node covers the whole scalar while the tokens'
        /// highlights leave the quotes out.
        /// </summary>
        public static IReadOnlyList<TToken> LexScalar<TToken>(string text, YamlSpan whole, string value, bool quoted, IYamlTokens<TToken> language)
        {
            var offset = quoted ? whole.Start + 1 : whole.Start;
            var problems = new List<YamlProblem>();
            List<TToken> read;
            if (InPlace(text, whole, value, quoted))
            {
                read = language.LexRange(text, offset, value.Length, problems).ToList();
            }
            else
            {
                var map = ScalarPositions.Map(text, whole, value, quoted && text[whole.Start] == '"');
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

            return read;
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
