using System;
using System.Collections.Immutable;

namespace MiniDsl.LanguageServer
{
    /// <summary>A document's text, compiled: the server compiles the whole text on each change.</summary>
    public sealed record Document(DslLanguage Language, TextLines Lines, DocumentAnalysis Analysis)
    {
        public string Text => Lines.Text;

        /// <summary>
        /// Compiles <paramref name="text"/>. A compile that throws gives an empty tree and one
        /// error at the start of the text, with the exception's message, so the editor shows it.
        /// </summary>
        public static Document Compile(DslLanguage language, string text)
        {
            DocumentAnalysis analysis;
            try
            {
                analysis = language.Analyze(text);
            }
            catch (Exception exception)
            {
                var root = new SyntaxNode("Error", new TextSpan(0, text.Length), ImmutableArray<SyntaxElement>.Empty);
                analysis = new DocumentAnalysis(
                    root,
                    ImmutableArray.Create(new TextProblem("Semantic", new TextSpan(0, 0), $"The {language.Id} compiler failed: {exception.GetBaseException().Message}", true, null)),
                    ImmutableArray<TextReference>.Empty);
            }

            return new Document(language, TextLines.From(text), analysis);
        }
    }
}
