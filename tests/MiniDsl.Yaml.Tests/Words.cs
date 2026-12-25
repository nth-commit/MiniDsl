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
            (Kind is "Word" or "Scalar" ? $"{Kind} '{Text}'" : Kind) + $" {Span}" + (Extent != Span ? $" in {Extent}" : "");
    }

    /// <summary>
    /// A language of words, for testing YamlLexer on its own: its LexRange reads each run of
    /// characters that aren't spaces as a Word, and reports a run with a '?' in it, which it
    /// gives as an Error token.
    /// </summary>
    public sealed class Words : IYamlTokens<WordToken>
    {
        public List<string> Problems { get; } = new List<string>();

        /// <summary>The Detail of each problem, in the order of <see cref="Problems"/>.</summary>
        public List<object?> Details { get; } = new List<object?>();

        public WordToken Layout(YamlLayout layout, YamlSpan span) => new WordToken(layout.ToString(), "", span, span);

        public WordToken Scalar(string value, YamlSpan span, YamlSpan extent) => new WordToken("Scalar", value, span, extent);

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
        public static string Tokens(string text)
        {
            var words = new Words();
            return string.Join("\n", YamlLexer.Lex(text, words).Select(t => t.ToString()).Concat(words.Problems));
        }

        /// <summary>What <see cref="Tokens"/> gives, with each scalar read by LexScalar, as a parser reads one.</summary>
        public static string Show(string text)
        {
            var words = new Words();
            var tokens = YamlLexer.Lex(text, words).SelectMany(t => t.Kind == "Scalar"
                ? YamlLexer.LexScalar(text, t.Extent, t.Text, t.Extent.Length > 0 && text[t.Extent.Start] is '"' or '\'', words)
                : new[] { t }).ToList();
            return string.Join("\n", tokens.Select(t => t.ToString()).Concat(words.Problems));
        }
    }
}
