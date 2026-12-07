using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LspProbe
{
    /// <summary>
    /// <c>LspProbe FILE LANGUAGE [--complete LINE:COL]... [--definition LINE:COL]... -- SERVER [ARGS]</c>:
    /// starts the server, opens the file as LANGUAGE, and prints what the server gives for it. Lines
    /// and columns count from 1, as an editor shows them.
    /// </summary>
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            var split = Array.IndexOf(args, "--");
            if (split < 2 || split == args.Length - 1)
            {
                Console.Error.WriteLine("Usage: LspProbe FILE LANGUAGE [--complete LINE:COL]... [--definition LINE:COL]... -- SERVER [ARGS]");
                return 2;
            }

            var options = args[..split];
            var path = Path.GetFullPath(options[0]);
            var language = options[1];
            var completions = Positions(options, "--complete");
            var definitions = Positions(options, "--definition");
            var uri = DocumentUri.FromFileSystemPath(path);
            var text = await File.ReadAllTextAsync(path);

            await using var session = await LspSession.StartAsync(args[split + 1], args[(split + 2)..]);
            var diagnostics = await session.OpenAsync(uri, language, text);
            Console.WriteLine($"Diagnostics ({diagnostics.Diagnostics.Count()}):");
            foreach (var diagnostic in diagnostics.Diagnostics)
            {
                Console.WriteLine($"  {Show(diagnostic.Range)} {diagnostic.Severity} [{diagnostic.Source}{(diagnostic.Code is { } code ? " " + code.String : "")}] {diagnostic.Message}");
            }

            Console.WriteLine("Symbols:");
            foreach (var symbol in await session.SymbolsAsync(uri))
            {
                Print(symbol, "  ");
            }

            var tokens = await session.TokensAsync(uri);
            Console.WriteLine($"Semantic tokens ({tokens.Count}): " + string.Join(", ", tokens.GroupBy(t => t.Type).Select(g => $"{g.Key} {g.Count()}")));

            foreach (var position in completions)
            {
                var items = await session.CompleteAsync(uri, position);
                Console.WriteLine($"Completion at {Show(position)}: {string.Join(" ", items.Select(i => i.Label))}");
            }

            foreach (var position in definitions)
            {
                var targets = await session.DefinitionAsync(uri, position);
                var references = await session.ReferencesAsync(uri, position);
                Console.WriteLine($"Definition at {Show(position)}: {string.Join(" ", targets.Select(t => Show(t.Range)))}; references: {string.Join(" ", references.Select(r => Show(r.Range)))}");
            }

            return 0;
        }

        private static List<Position> Positions(string[] options, string flag) =>
            options.Select((option, i) => (option, i))
                .Where(o => o.option == flag && o.i + 1 < options.Length)
                .Select(o => options[o.i + 1].Split(':'))
                .Select(p => new Position(int.Parse(p[0]) - 1, int.Parse(p[1]) - 1))
                .ToList();

        private static void Print(DocumentSymbol symbol, string indent)
        {
            Console.WriteLine($"{indent}{symbol.Kind} {symbol.Name} {Show(symbol.Range)}");
            foreach (var child in symbol.Children ?? Enumerable.Empty<DocumentSymbol>())
            {
                Print(child, indent + "  ");
            }
        }

        private static string Show(Position position) => $"{position.Line + 1}:{position.Character + 1}";

        private static string Show(OmniSharp.Extensions.LanguageServer.Protocol.Models.Range range) => $"{Show(range.Start)}-{Show(range.End)}";
    }
}
