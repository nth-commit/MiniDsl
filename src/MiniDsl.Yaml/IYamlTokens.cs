using System.Collections.Generic;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// What <see cref="YamlLexer"/> needs from a language: its tokens, its keywords, its LexRange,
    /// and where it reports problems. A language's Lex implements it over its generated
    /// <c>Token</c>, <c>TokenKind</c>, <c>LexRange</c> and <c>Problems</c>.
    /// </summary>
    /// <typeparam name="TToken">The language's token.</typeparam>
    public interface IYamlTokens<TToken>
    {
        /// <summary>A token of the YAML's structure, of the language's NEWLINE, INDENT, DEDENT, Error or EndOfFile kind.</summary>
        TToken Layout(YamlLayout layout, YamlSpan span);

        /// <summary>Whether the grammar has KEY, so each key of a mapping has a KEY token before it.</summary>
        bool MarksKeys { get; }

        /// <summary>Whether the grammar quotes <paramref name="text"/>, so a key with that text is a keyword.</summary>
        bool IsKeyword(string text);

        /// <summary>A keyword token for a key: its text, and the key's span, inside its quotes. <see cref="Moved"/> then gives it the quotes as extent.</summary>
        TToken Keyword(string text, YamlSpan span);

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
