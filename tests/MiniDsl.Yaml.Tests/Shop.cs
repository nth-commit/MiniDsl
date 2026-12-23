using System.Collections.Generic;
using MiniDsl;
using MiniDsl.Yaml;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>A shop in YAML: a generated lexer whose Lex calls YamlLexer, through the adapter MiniDsl.Yaml's README shows.</summary>
    [GeneratedLexer("shop.ebnf", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Word", "Number" })]
    public static partial class ShopLexer
    {
        public static partial IReadOnlyList<Token> Lex(string text, Problems problems) =>
            YamlLexer.Lex(text, new YamlTokens(problems));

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

            public bool IsKeyword(string text) => ShopLexer.IsKeyword(text);

            public Token Keyword(string text, YamlSpan span) => new Token(TokenKind.Keyword, text, Of(span));

            public IReadOnlyList<Token> LexRange(string text, int start, int length, IList<YamlProblem> problems)
            {
                var own = new Problems { Stage = _problems.Stage };
                var tokens = ShopLexer.LexRange(text, start, length, own);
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

    [GeneratedParser(typeof(ShopLexer))]
    public static partial class ShopParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(ShopLexer.Token token) => null;
    }
}
