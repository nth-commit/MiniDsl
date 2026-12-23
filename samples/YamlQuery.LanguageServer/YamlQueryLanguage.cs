using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MiniDsl.LanguageServer;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace YamlQuery.LanguageServer
{
    /// <summary>
    /// The YAML query for the language server: the generated compiler, read by
    /// <see cref="GeneratedLanguage"/>, with what only the query knows. A field declares a name, a
    /// section is a part of the query, a name can be a field above the cursor or the source, and a
    /// run gives the query's fields and their types.
    /// </summary>
    public static class YamlQueryLanguage
    {
        public static DslLanguage Create() =>
            GeneratedLanguage.Create(typeof(QueryCompiler), "yaml", text => QueryCompiler.Compile<BoundQuery>(text, sweep: true)) with
            {
                SymbolKindOf = node => node.Kind switch
                {
                    "Field" => SymbolKind.Field,
                    "Section" => SymbolKind.Namespace,
                    _ => null,
                },
                Classify = (token, path) => token.Terminal == "Name" && path[^1].Kind == "Field"
                    ? ((TokenClass)SemanticTokenType.Property).With(SemanticTokenModifier.Declaration)
                    : token.Terminal == "Name" && path[^1].Kind == "Section"
                    ? (TokenClass)SemanticTokenType.Namespace
                    : null,
                CompleteTerminal = (terminal, analysis, offset) => terminal == "Name" ? Names(analysis, offset) : Enumerable.Empty<CompletionItem>(),
                Run = (request, _) => Task.FromResult(Run(request.Text)),
            };

        /// <summary>The query's source and fields, with their types; or, for a query with problems, each problem and its line.</summary>
        public static RunResult Run(string text)
        {
            var result = QueryCompiler.Compile<BoundQuery>(text, sweep: true);
            if (result.Problems.Count == 0 && result.Value is { } query)
            {
                var lines = query.Fields.Select(f => $"  {f.Name}: {f.Type}")
                    .Prepend($"from {query.Source}{(query.Filters ? ", filtered by where" : "")}");
                return new RunResult(string.Join("\n", lines), true);
            }

            var problems = result.Problems.Select(p => $"Line {text.Take(p.Span.Start).Count(c => c == '\n') + 1}: {p.Message}");
            return new RunResult(string.Join("\n", problems.Prepend("The query has problems, so it can't run.")), false);
        }

        /// <summary>The fields defined above <paramref name="offset"/>, each once, and the query's source.</summary>
        private static IEnumerable<CompletionItem> Names(DocumentAnalysis analysis, int offset)
        {
            var fields = Descendants(analysis.Root)
                .Where(n => n.Kind == "Field" && n.Span.End < offset)
                .Select(n => n.Tokens().FirstOrDefault(t => t.Terminal == "Name")?.Text)
                .OfType<string>()
                .Distinct()
                .Select(name => new CompletionItem { Label = name, Kind = CompletionItemKind.Field });
            var sources = Schema.Sources.Keys.Select(name => new CompletionItem { Label = name, Kind = CompletionItemKind.Module });
            return fields.Concat(sources);
        }

        private static IEnumerable<SyntaxNode> Descendants(SyntaxNode node) =>
            node.Children.OfType<SyntaxNode>().SelectMany(child => Descendants(child).Prepend(child));
    }
}
