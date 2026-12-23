using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MiniDsl.LspProbe;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>
    /// Calc's language server as an editor runs it: a process, with an LSP client on its standard
    /// input and output.
    /// </summary>
    public class StdioTests
    {
        private static readonly DocumentUri Uri = DocumentUri.FromFileSystemPath(Path.Combine(Path.GetTempPath(), "broken.calc"));

        [Fact]
        public async Task Serves_a_calc_file_over_stdio()
        {
            await using var session = await StartAsync();

            var published = await session.OpenAsync(Uri, "calc", CalcFeatureTests.Broken);
            Assert.Equal(
                new[] { "No variable is named 'z'", "Expected '-', Number, Name or '(', found the end of the line", "Can't read '?'", "Expected '-', Number, Name or '(', found the end of the input" },
                published.Diagnostics.Select(d => d.Message.String));

            var program = Assert.Single(await session.SymbolsAsync(Uri));
            Assert.Equal(6, program.Children!.Count());

            var completions = await session.CompleteAsync(Uri, new Position(6, 6));
            Assert.Equal(new[] { "-", "(", "x", "y" }, completions.Select(c => c.Label));

            var definition = Assert.Single(await session.DefinitionAsync(Uri, new Position(2, 10)));
            Assert.Equal(new Range(1, 4, 1, 5), definition.Range);

            var references = await session.ReferencesAsync(Uri, new Position(0, 4));
            Assert.Equal(new[] { new Range(0, 4, 0, 5), new Range(1, 8, 1, 9), new Range(2, 6, 2, 7) }, references.Select(r => r.Range));

            var tokens = await session.TokensAsync(Uri);
            Assert.Equal(("keyword", new Range(0, 0, 0, 3)), (tokens[0].Type, tokens[0].Range));
        }

        [Fact]
        public async Task Publishes_new_diagnostics_on_each_change()
        {
            await using var session = await StartAsync();
            await session.OpenAsync(Uri, "calc", "print y");

            var fixedText = await session.ChangeAsync(Uri, 2, "let y = 1\nprint y\n");
            // The blank line at the end gives no NEWLINE: the sum ends at the end of the input.
            var broken = await session.ChangeAsync(Uri, 3, "let y = 1\nprint y +\n");

            Assert.Empty(fixedText.Diagnostics);
            Assert.Equal("1:9 Expected '-', Number, Name or '(', found the end of the input", broken.Diagnostics.Select(d => $"{d.Range.Start.Line}:{d.Range.Start.Character} {d.Message.String}").Single());
        }

        [Fact]
        public async Task Runs_a_calc_file_over_stdio()
        {
            await using var session = await StartAsync();
            await session.OpenAsync(Uri, "calc", "let x = 6\nprint x * 7");

            var (output, succeeded) = await session.RunAsync(Uri);

            Assert.True(session.CanRun);
            Assert.Equal(("42", true), (output, succeeded));
        }

        /// <summary>Starts the Calc server built beside the tests, with the dotnet that runs them.</summary>
        private static Task<LspSession> StartAsync()
        {
            var server = typeof(Calc.LanguageServer.Program).Assembly.Location;
            return LspSession.StartAsync(System.Environment.ProcessPath!, new[] { server });
        }
    }
}
