using System.Collections.Generic;
using MiniDsl;

namespace Calc
{
    /// <summary>
    /// The calculator's lexer: the token types for calc.ebnf, and Lex, which splits a text into
    /// words by spaces. <see cref="CalcGrammar"/> parses its tokens.
    /// </summary>
    [GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
    public static partial class CalcLexer
    {
        /// <summary>
        /// Words split by spaces, a line per statement; blank lines and extra spaces are skipped. A
        /// word that isn't a keyword, a number, a name, =, + or * can't be read.
        /// </summary>
        public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
        {
            var tokens = new List<Token>();
            var at = 0;
            foreach (var line in text.Split('\n'))
            {
                // A line ends with the \n before the next; the first word of a line after another starts a new statement.
                var newline = at - 1;
                var first = true;
                foreach (var word in line.Split(' ', '\r'))
                {
                    if (word.Length > 0)
                    {
                        if (first && tokens.Count > 0)
                        {
                            tokens.Add(new Token(TokenKind.Newline, "\n", new Span(newline, 1)));
                        }

                        first = false;
                        var span = new Span(at, word.Length);
                        var kind = word is "let" or "print" ? TokenKind.Keyword
                            : word is "=" or "+" or "*" ? TokenKind.Punctuation
                            : char.IsDigit(word[0]) ? TokenKind.Number
                            : char.IsLetter(word[0]) ? TokenKind.Name
                            : TokenKind.Error;
                        if (kind == TokenKind.Error)
                        {
                            problems.Error(span, $"Can't read '{word}'");
                        }

                        tokens.Add(new Token(kind, word, span));
                    }

                    at += word.Length + 1;
                }
            }

            tokens.Add(new Token(TokenKind.EndOfFile, "", new Span(text.Length, 0)));
            return tokens;
        }
    }
}
