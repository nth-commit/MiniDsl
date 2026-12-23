using System.Collections.Generic;
using MiniDsl;
using MiniDsl.Yaml;

namespace YamlPlus
{
    /// <summary>
    /// The query's lexer. MiniDsl.Yaml reads the YAML with SharpYaml and gives it as an indented
    /// language: a nested mapping is a block, INDENT to DEDENT, with NEWLINE between its entries.
    /// A key the grammar quotes, such as <c>fields</c>, is that keyword. Any other scalar is an
    /// expression, which <see cref="LexRange"/> reads with the grammar's own terminals. Spans are
    /// offsets in the YAML.
    /// </summary>
    [GeneratedLexer("query.ebnf", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Name", "Number" })]
    public static partial class QueryLexer
    {
        public static partial IReadOnlyList<Token> Lex(string text, Problems problems) =>
            YamlLexer.Lex(text, new YamlTokens(problems));

        /// <summary>The query's tokens, keywords, LexRange and problems, for YamlLexer.</summary>
        private sealed class YamlTokens : IYamlTokens<Token>
        {
            private readonly Problems _problems;

            public YamlTokens(Problems problems) => _problems = problems;

            public Token Layout(YamlLayout layout, YamlSpan span) => new Token(layout switch
            {
                YamlLayout.Newline => TokenKind.Newline,
                YamlLayout.Indent => TokenKind.Indent,
                YamlLayout.Dedent => TokenKind.Dedent,
                YamlLayout.Error => TokenKind.Error,
                _ => TokenKind.EndOfFile,
            }, layout == YamlLayout.Newline ? "\n" : "", Of(span));

            public bool IsKeyword(string text) => QueryLexer.IsKeyword(text);

            public Token Keyword(string text, YamlSpan span) => new Token(TokenKind.Keyword, text, Of(span));

            public IReadOnlyList<Token> LexRange(string text, int start, int length, IList<YamlProblem> problems)
            {
                var own = new Problems { Stage = _problems.Stage };
                var tokens = QueryLexer.LexRange(text, start, length, own);
                foreach (var problem in own.Reported)
                {
                    problems.Add(new YamlProblem(new YamlSpan(problem.Span.Start, problem.Span.Length), problem.Message));
                }

                return tokens;
            }

            public YamlSpan SpanOf(Token token) => new YamlSpan(token.Span.Start, token.Span.Length);

            public YamlSpan ExtentOf(Token token) => new YamlSpan(token.Extent.Start, token.Extent.Length);

            public Token Moved(Token token, YamlSpan span, YamlSpan extent) => new Token(token.Kind, token.Text, Of(span), Of(extent));

            public void Error(YamlSpan span, string message) => _problems.Error(Of(span), message);

            private static Span Of(YamlSpan span) => new Span(span.Start, span.Length);
        }
    }
}
