using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Features
{
    /// <summary>
    /// Completion from what the grammar expects at the cursor. The server cuts the text at the
    /// start of the word being typed, puts the language's <see cref="DslLanguage.CompletionWord"/>
    /// there, and asks the generated <c>ExpectedAt</c> what the parser tests at that word. A
    /// quoted literal is a keyword or punctuation to insert; a named terminal, such as Name, goes
    /// to the language's <see cref="DslLanguage.CompleteTerminal"/>.
    /// </summary>
    /// <remarks>
    /// The word stands in for whatever the user types, so the line keeps its indentation and the
    /// lexer reads the text as far as the cursor as the user wrote it. <c>ExpectedAt</c> reads the
    /// word as a token the lexer couldn't read, so it matches no option and every choice there
    /// tests each one.
    /// </remarks>
    public static class Completions
    {
        public static ImmutableArray<CompletionItem> At(Document document, int offset)
        {
            var text = document.Text;
            var start = WordStart(text, offset);
            var lineStart = start;
            while (lineStart > 0 && text[lineStart - 1] is ' ' or '\t')
            {
                lineStart--;
            }

            var word = (lineStart == 0 || text[lineStart - 1] is '\n' or '\r') && document.Language.LineStartCompletionWord is { } key
                ? key
                : document.Language.CompletionWord;
            var probe = Probe(text.Substring(0, start), word, out var at);
            var replace = document.Lines.RangeOf(start, offset - start);
            var items = ImmutableArray.CreateBuilder<CompletionItem>();
            var expected = document.FileName != null && document.Language.ExpectedAtFile is { } file
                ? file(probe, at, document.FileName)
                : document.Language.ExpectedAt(probe, at);
            foreach (var terminal in expected)
            {
                if (terminal.Length > 2 && terminal[0] == '\'')
                {
                    items.Add(Literal(terminal.Substring(1, terminal.Length - 2), replace));
                }
                else if (!IsLayout(terminal))
                {
                    items.AddRange(document.Language.CompleteTerminal(terminal, document.Analysis, offset)
                        .Select(item => item with { TextEdit = item.TextEdit ?? new TextEdit { Range = replace, NewText = item.InsertText ?? item.Label } }));
                }
            }

            return items.ToImmutable();
        }

        /// <summary>
        /// The text to ask about: <paramref name="before"/>, then the word, after a space when the
        /// text before ends in something other than a space. <paramref name="at"/> is where the
        /// word starts.
        /// </summary>
        public static string Probe(string before, string word, out int at)
        {
            var space = before.Length > 0 && !char.IsWhiteSpace(before[before.Length - 1]) ? " " : "";
            at = before.Length + space.Length;
            return before + space + word;
        }

        /// <summary>Where the word that ends at <paramref name="offset"/> starts: letters, digits and underscores.</summary>
        public static int WordStart(string text, int offset)
        {
            var start = System.Math.Clamp(offset, 0, text.Length);
            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
            {
                start--;
            }

            return start;
        }

        private static CompletionItem Literal(string text, Range replace) => new()
        {
            Label = text,
            Kind = text.All(c => char.IsLetter(c) || c == '_') ? CompletionItemKind.Keyword : CompletionItemKind.Operator,
            // Keywords first, then punctuation.
            SortText = (char.IsLetter(text[0]) ? "0" : "1") + text,
            TextEdit = new TextEdit { Range = replace, NewText = text },
        };

        private static bool IsLayout(string terminal) => terminal is "NEWLINE" or "INDENT" or "DEDENT" or "end of file";
    }
}
