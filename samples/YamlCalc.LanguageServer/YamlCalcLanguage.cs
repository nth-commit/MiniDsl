using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using MiniDsl.LanguageServer;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace YamlCalc.LanguageServer
{
    /// <summary>
    /// YamlCalc for the language server: the generated compiler, read by
    /// <see cref="GeneratedLanguage"/>, with what only the calculation knows. A param and a let
    /// declare a name, a name in an expression can be a param or a let above the cursor, and a run
    /// prints what the calculation prints.
    /// </summary>
    public static class YamlCalcLanguage
    {
        public static DslLanguage Create() =>
            GeneratedLanguage.Create(typeof(CalcCompiler), "yaml", text => CalcCompiler.Compile<BoundCalc>(text, sweep: true)) with
            {
                SymbolKindOf = node => node.Kind switch
                {
                    "ParamEntry" => SymbolKind.Constant,
                    "LetEntry" => SymbolKind.Variable,
                    _ => null,
                },
                Classify = (token, path) => token.Terminal == "Name" && path[^1].Kind is "ParamEntry" or "LetEntry"
                    ? ((TokenClass)SemanticTokenType.Variable).With(SemanticTokenModifier.Declaration)
                    : token.Terminal == "Name" && path[^1].Kind == "Atom"
                    ? (TokenClass)SemanticTokenType.Variable
                    // A param's default, which the schema has as a number or text.
                    : token.Terminal == "Scalar"
                    ? (TokenClass)(double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? SemanticTokenType.Number : SemanticTokenType.String)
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

        /// <summary>The params, and the lets above <paramref name="offset"/>, each once: in a let, the lets before it, and in print, every let.</summary>
        private static IEnumerable<CompletionItem> Names(DocumentAnalysis analysis, int offset)
        {
            var nodes = Descendants(analysis.Root).ToList();
            var parameters = nodes.Where(n => n.Kind == "ParamEntry").Select(n => (Node: n, Kind: CompletionItemKind.Constant));
            var inLet = analysis.Root.Children.OfType<SyntaxNode>().LastOrDefault(n => n.Span.Start < offset)?.Kind == "CalcLet";
            var above = nodes.Where(n => n.Kind == "LetEntry" && n.Span.Start < offset);
            var lets = (inLet ? above.SkipLast(1) : above).Select(n => (Node: n, Kind: CompletionItemKind.Variable));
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
