using System.Collections.Generic;
using System.Linq;
using MiniDsl.LanguageServer;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Calc.LanguageServer
{
    /// <summary>
    /// Calc for the language server: the generated compiler, read by <see cref="GeneratedLanguage"/>,
    /// with what only Calc knows: a let declares a variable, a print prints, and a name can be any
    /// variable a let above the cursor assigns.
    /// </summary>
    public static class CalcLanguage
    {
        public static DslLanguage Create() =>
            GeneratedLanguage.Create(typeof(CalcGrammar), "calc", text => CalcGrammar.Compile<BoundProgram>(text, sweep: true)) with
            {
                SymbolKindOf = node => node.Kind == "Statement" ? IsLet(node) ? SymbolKind.Variable : SymbolKind.Function : null,
                Classify = (token, path) => token.Terminal == "Name" && path[^1].Kind == "Statement"
                    ? ((TokenClass)SemanticTokenType.Variable).With(SemanticTokenModifier.Declaration)
                    : null,
                CompleteTerminal = (terminal, analysis, offset) => terminal == "Name" ? Variables(analysis, offset) : Enumerable.Empty<CompletionItem>(),
            };

        private static bool IsLet(SyntaxNode statement) => statement.Tokens().FirstOrDefault()?.Terminal == "'let'";

        /// <summary>The names the lets on the lines above <paramref name="offset"/> assign, each once: a let doesn't see itself.</summary>
        private static IEnumerable<CompletionItem> Variables(DocumentAnalysis analysis, int offset)
        {
            var above = new List<SyntaxNode>();
            var line = new List<SyntaxNode>();
            foreach (var child in analysis.Root.Children.TakeWhile(c => c.Span.Start < offset))
            {
                if (child is SyntaxToken { Kind: "Newline" })
                {
                    above.AddRange(line);
                    line.Clear();
                }
                else if (child is SyntaxNode { Kind: "Statement" } statement)
                {
                    line.Add(statement);
                }
            }

            return above
                .Where(IsLet)
                .Select(s => s.Tokens().FirstOrDefault(t => t.Terminal == "Name")?.Text)
                .OfType<string>()
                .Distinct()
                .Select(name => new CompletionItem { Label = name, Kind = CompletionItemKind.Variable });
        }
    }
}
