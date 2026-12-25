using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MiniDsl.Yaml;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>A token of <see cref="Words"/>: its kind, text, span and extent.</summary>
    public sealed record WordToken(string Kind, string Text, YamlSpan Span, YamlSpan Extent)
    {
        public override string ToString() =>
            (Kind is "Word" or "Keyword" ? $"{Kind} '{Text}'" : Kind) + $" {Span}" + (Extent != Span ? $" in {Extent}" : "");
    }

    /// <summary>
    /// A language of words, for testing YamlLexer on its own: its LexRange reads each run of
    /// characters that aren't spaces as a Word, and reports a run with a '?' in it, which it
    /// gives as an Error token. Its keywords are given.
    /// </summary>
    public sealed class Words : IYamlTokens<WordToken>
    {
        private readonly HashSet<string> _keywords;

        public Words(params string[] keywords) => _keywords = new HashSet<string>(keywords);

        public List<string> Problems { get; } = new List<string>();

        /// <summary>The Detail of each problem, in the order of <see cref="Problems"/>.</summary>
        public List<object?> Details { get; } = new List<object?>();

        public WordToken Layout(YamlLayout layout, YamlSpan span) => new WordToken(layout.ToString(), "", span, span);

        /// <summary>Whether the language has KEY, as a grammar with KEY among its terminals does.</summary>
        public bool MarksKeys { get; init; }

        public bool IsKeyword(string text) => _keywords.Contains(text);

        public WordToken Keyword(string text, YamlSpan span) => new WordToken("Keyword", text, span, span);

        public IReadOnlyList<WordToken> LexRange(string text, int start, int length, IList<YamlProblem> problems)
        {
            var tokens = new List<WordToken>();
            foreach (Match word in Regex.Matches(text.Substring(start, length), @"\S+"))
            {
                var span = new YamlSpan(start + word.Index, word.Length);
                if (word.Value.Contains('?'))
                {
                    problems.Add(new YamlProblem(span, $"Can't read '{word.Value}'"));
                    tokens.Add(new WordToken("Error", word.Value, span, span));
                }
                else
                {
                    tokens.Add(new WordToken("Word", word.Value, span, span));
                }
            }

            return tokens;
        }

        public YamlSpan SpanOf(WordToken token) => token.Span;

        public YamlSpan ExtentOf(WordToken token) => token.Extent;

        public WordToken Moved(WordToken token, YamlSpan span, YamlSpan extent) => token with { Span = span, Extent = extent };

        public void Error(YamlSpan span, string message, object? detail)
        {
            Problems.Add($"{span}: {message}");
            Details.Add(detail);
        }

        /// <summary>The tokens of <paramref name="text"/>, then its problems, a line each.</summary>
        public static string Show(string text, params string[] keywords) => Show(new Words(keywords), text);

        public static string Show(Words words, string text)
        {
            var tokens = YamlLexer.Lex(text, words);
            return string.Join("\n", tokens.Select(t => t.ToString()).Concat(words.Problems));
        }
    }
}
