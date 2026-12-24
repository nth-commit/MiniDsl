using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MiniDsl.LanguageServer;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace YamlCalc.LanguageServer
{
    /// <summary>
    /// YamlCalc for the language server: the generated compiler, read by
    /// <see cref="GeneratedLanguage"/>, with what only the calculation knows. A param and a let
    /// declare a name, a section is a part of the calculation, a name can be a param or a let above
    /// the cursor, and a run prints what the calculation prints.
    /// </summary>
    public static class YamlCalcLanguage
    {
        public static DslLanguage Create() =>
            GeneratedLanguage.Create(typeof(CalcCompiler), "yaml", text => CalcCompiler.Compile<BoundCalc>(text, sweep: true)) with
            {
                SymbolKindOf = node => node.Kind switch
                {
                    "Param" => SymbolKind.Constant,
                    "Let" => SymbolKind.Variable,
                    "Section" => SymbolKind.Namespace,
                    _ => null,
                },
                Classify = (token, path) => token.Terminal == "Name" && path[^1].Kind is "Param" or "Let"
                    ? ((TokenClass)SemanticTokenType.Variable).With(SemanticTokenModifier.Declaration)
                    : token.Terminal == "Name" && path[^1].Kind == "Atom"
                    ? (TokenClass)SemanticTokenType.Variable
                    : null,
                CompleteTerminal = (terminal, analysis, offset) => terminal == "Name" ? Names(analysis, offset) : Enumerable.Empty<CompletionItem>(),
                Run = (request, _) => Task.FromResult(Run(request.Text)),
            };

        /// <summary>What the calculation prints with its defaults; or, for one with problems, each problem and its line.</summary>
        public static RunResult Run(string text)
        {
            var output = global::YamlCalc.Program.Run(text);
            var result = CalcCompiler.Compile<BoundCalc>(text, sweep: true);
            return result.Problems.Count == 0
                ? new RunResult(output, true)
                : new RunResult(string.Join("\n", result.Problems.Select(p => $"Line {text.Take(p.Span.Start).Count(c => c == '\n') + 1}: {p.Message}").Prepend("The calculation has problems, so it can't run.")), false);
        }

        /// <summary>The params, and the lets above <paramref name="offset"/>, each once.</summary>
        private static IEnumerable<CompletionItem> Names(DocumentAnalysis analysis, int offset)
        {
            var nodes = Descendants(analysis.Root).ToList();
            var parameters = nodes.Where(n => n.Kind == "Param").Select(n => (Node: n, Kind: CompletionItemKind.Constant));
            var lets = nodes.Where(n => n.Kind == "Let" && n.Span.End < offset).Select(n => (Node: n, Kind: CompletionItemKind.Variable));
            return parameters.Concat(lets)
                .Select(p => (Name: p.Node.Tokens().FirstOrDefault(t => t.Terminal == "Name")?.Text, p.Kind))
                .Where(p => p.Name != null)
                .DistinctBy(p => p.Name)
                .Select(p => new CompletionItem { Label = p.Name!, Kind = p.Kind });
        }

        private static IEnumerable<SyntaxNode> Descendants(SyntaxNode node) =>
            node.Children.OfType<SyntaxNode>().SelectMany(child => Descendants(child).Prepend(child));
    }
}
