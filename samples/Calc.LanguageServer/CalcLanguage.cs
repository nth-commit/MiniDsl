using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MiniDsl.LanguageServer;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Calc.LanguageServer
{
    /// <summary>
    /// Calc for the language server: the generated compiler, read by <see cref="GeneratedLanguage"/>,
    /// with what only Calc knows: a let declares a variable, a print prints, a name can be any
    /// variable a let above the cursor assigns, and a run prints what each print prints.
    /// </summary>
    public static class CalcLanguage
    {
        public static DslLanguage Create() =>
            GeneratedLanguage.Create(typeof(CalcCompiler), "calc", text => CalcCompiler.Compile<BoundProgram>(text, sweep: true)) with
            {
                SymbolKindOf = node => node.Kind == "Statement" ? IsLet(node) ? SymbolKind.Variable : SymbolKind.Function : null,
                Classify = (token, path) => token.Terminal == "Name" && path[^1].Kind == "Statement"
                    ? ((TokenClass)SemanticTokenType.Variable).With(SemanticTokenModifier.Declaration)
                    : null,
                CompleteTerminal = (terminal, analysis, offset) => terminal == "Name" ? Variables(analysis, offset) : Enumerable.Empty<CompletionItem>(),
                Run = (request, _) => Task.FromResult(Run(request.Text)),
            };

        /// <summary>What each print prints, a line each; or, for a program with problems, each problem and its line, since it can't run.</summary>
        public static RunResult Run(string text)
        {
            var result = CalcCompiler.Compile<BoundProgram>(text, sweep: true);
            if (result.Problems.Count == 0 && result.Value is { } program)
            {
                return new RunResult(string.Join("\n", program.Printed), true);
            }

            var problems = result.Problems.Select(p => $"Line {text.Take(p.Span.Start).Count(c => c == '\n') + 1}: {p.Message}");
            return new RunResult(string.Join("\n", problems.Prepend("The program has problems, so it can't run.")), false);
        }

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
