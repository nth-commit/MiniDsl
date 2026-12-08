using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Features
{
    /// <summary>
    /// Document symbols: a symbol for each node of a production the language names in
    /// <see cref="DslLanguage.BindingUnits"/>, nested as the nodes are. A unit inside a Misplaced
    /// node is still a symbol.
    /// </summary>
    public static class Outline
    {
        private const int LongestName = 60;

        public static ImmutableArray<DocumentSymbol> Of(Document document) =>
            SymbolsUnder(document, document.Analysis.Root, isRoot: true).ToImmutableArray();

        private static IEnumerable<DocumentSymbol> SymbolsUnder(Document document, SyntaxNode node, bool isRoot)
        {
            if (document.Language.BindingUnits.Contains(node.Kind))
            {
                yield return Symbol(document, node, isRoot);
                yield break;
            }

            foreach (var child in node.Children.OfType<SyntaxNode>())
            {
                foreach (var symbol in SymbolsUnder(document, child, isRoot: false))
                {
                    yield return symbol;
                }
            }
        }

        private static DocumentSymbol Symbol(Document document, SyntaxNode node, bool isRoot)
        {
            var children = node.Children.OfType<SyntaxNode>().SelectMany(c => SymbolsUnder(document, c, isRoot: false)).ToArray();
            var range = document.Lines.RangeOf(node.Span);
            return new DocumentSymbol
            {
                Name = isRoot ? node.Kind : NameOf(document, node),
                Detail = isRoot ? null : node.Kind,
                Kind = document.Language.SymbolKindOf(node) ?? (isRoot ? SymbolKind.File : SymbolKind.Object),
                Range = range,
                SelectionRange = isRoot ? document.Lines.RangeOf(node.Span.Start, 0) : document.Lines.RangeOf(Navigation.NameSpanOf(node)),
                Children = children,
            };
        }

        /// <summary>The node's text on its first line, its spaces closed up; the node's kind when that is empty.</summary>
        public static string NameOf(Document document, SyntaxNode node)
        {
            var start = node.Span.Start;
            var line = document.Lines.LineOf(start);
            var end = System.Math.Min(document.Lines.LineEnd(line), node.Span.End);
            var text = string.Join(" ", document.Text.Substring(start, System.Math.Max(end - start, 0)).Split(' ', System.StringSplitOptions.RemoveEmptyEntries));
            return text.Length == 0 ? node.Kind : text.Length > LongestName ? text.Substring(0, LongestName - 1) + "…" : text;
        }
    }
}
