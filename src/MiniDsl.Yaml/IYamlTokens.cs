using System.Collections.Generic;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// What <see cref="YamlLexer"/> needs from a language: its tokens, its LexRange,
    /// and where it reports problems. A language's Lex implements it over its generated
    /// <c>Token</c>, <c>TokenKind</c>, <c>LexRange</c> and <c>Problems</c>.
    /// </summary>
    /// <typeparam name="TToken">The language's token.</typeparam>
    public interface IYamlTokens<TToken>
    {
        /// <summary>A token of the YAML's structure, of the language's NEWLINE, INDENT, DEDENT, KEY, Error or EndOfFile kind.</summary>
        TToken Layout(YamlLayout layout, YamlSpan span);

        /// <summary>A Scalar token, a whole scalar: its value, the span of its text, and its extent, with its quotes or a block's <c>|</c> or <c>&gt;</c>.</summary>
        TToken Scalar(string value, YamlSpan span, YamlSpan extent);

        /// <summary>
        /// The language's tokens of the part of <paramref name="text"/> from <paramref name="start"/>,
        /// <paramref name="length"/> long, with spans in <paramref name="text"/>, and no EndOfFile:
        /// the generated LexRange. It adds what it can't read to <paramref name="problems"/>.
        /// </summary>
        IReadOnlyList<TToken> LexRange(string text, int start, int length, IList<YamlProblem> problems);

        /// <summary>The token's span.</summary>
        YamlSpan SpanOf(TToken token);

        /// <summary>The token's extent, the input it stands for in a node.</summary>
        YamlSpan ExtentOf(TToken token);

        /// <summary>The token, at <paramref name="span"/>, standing for <paramref name="extent"/> in its nodes.</summary>
        TToken Moved(TToken token, YamlSpan span, YamlSpan extent);

        /// <summary>
        /// Reports an error at <paramref name="span"/> of the YAML: the language's <c>problems.Error</c>,
        /// with <paramref name="detail"/>, a <see cref="YamlError"/> or the Detail of a problem LexRange reported.
        /// </summary>
        void Error(YamlSpan span, string message, object? detail);
    }
}
