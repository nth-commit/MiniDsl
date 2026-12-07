using System;
using System.Collections.Immutable;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Calc.LanguageServer;
using MiniDsl.LanguageServer.Server;
using MiniDsl.LspProbe;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>
    /// A language's slower check (<see cref="DslLanguage.Check"/>): the server runs it after the
    /// compile and publishes its problems with the compile's. Calc's server runs in this process,
    /// with a check that finds each print.
    /// </summary>
    public class CheckTests
    {
        private static readonly DocumentUri Uri = DocumentUri.FromFileSystemPath(Path.Combine(Path.GetTempPath(), "checked.calc"));

        [Fact]
        public async Task Publishes_the_checks_problems_after_the_compiles()
        {
            await using var server = await StartAsync(FindPrints);

            var compiled = await server.Session.OpenAsync(Uri, "calc", "let x = 1\nprint y");
            var checkedToo = await server.Session.DiagnosticsAsync(Uri, d => d.Diagnostics.Count() == 2);

            Assert.Equal(new[] { "calc semantic" }, compiled.Diagnostics.Select(d => d.Source));
            Assert.Equal(
                new[] { "1:6 calc semantic No variable is named 'y'", "1:0 calc check A print" },
                checkedToo.Diagnostics.Select(Show));
        }

        [Fact]
        public async Task A_change_moves_the_checks_problems_until_the_next_check()
        {
            await using var server = await StartAsync(FindPrints, delay: TimeSpan.FromMilliseconds(500));
            await server.Session.OpenAsync(Uri, "calc", "let x = 1\nprint x");
            await server.Session.DiagnosticsAsync(Uri, d => d.Diagnostics.Any());

            var moved = await server.Session.ChangeAsync(Uri, 2, "let w = 2\nlet x = 1\nprint x");

            Assert.Equal(new[] { "2:0 calc check A print" }, moved.Diagnostics.Select(Show));
        }

        [Fact]
        public async Task A_check_that_throws_is_an_error()
        {
            await using var server = await StartAsync((_, _) => throw new InvalidOperationException("no compiler"));

            await server.Session.OpenAsync(Uri, "calc", "print 1");
            var failed = await server.Session.DiagnosticsAsync(Uri, d => d.Diagnostics.Any());

            Assert.Equal("0:0 calc check The calc check failed: no compiler", Show(failed.Diagnostics.Single()));
        }

        [Fact]
        public async Task A_check_can_ask_a_client_that_says_it_answers()
        {
            // A check that asks the client how to spell each print, when the client says it knows.
            async Task<ImmutableArray<TextProblem>> Ask(CheckRequest request, CancellationToken cancellationToken)
            {
                if (!request.Client.Supports("spelling"))
                {
                    return ImmutableArray<TextProblem>.Empty;
                }

                var answer = await request.Client.RequestAsync<string>("test/spell", new { word = "print" }, cancellationToken);
                return ImmutableArray.Create(new TextProblem("Check", new TextSpan(0, 5), answer, false, null));
            }

            await using var asking = await StartAsync(Ask, configure: options =>
            {
                options.ClientCapabilities.Experimental = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken> { ["spelling"] = true };
                options.OnRequest("test/spell", (Newtonsoft.Json.Linq.JObject p, CancellationToken _) => Task.FromResult($"{p["word"]} is spelled P-R-I-N-T"));
            });
            await asking.Session.OpenAsync(Uri, "calc", "print 1");
            var answered = await asking.Session.DiagnosticsAsync(Uri, d => d.Diagnostics.Any());

            Assert.Equal("0:0 calc check print is spelled P-R-I-N-T", Show(answered.Diagnostics.Single()));
        }

        [Fact]
        public async Task A_client_that_doesnt_say_so_isnt_asked()
        {
            var supported = new TaskCompletionSource<bool>();
            await using var server = await StartAsync((request, _) =>
            {
                supported.TrySetResult(request.Client.Supports("spelling"));
                return Task.FromResult(ImmutableArray<TextProblem>.Empty);
            });

            await server.Session.OpenAsync(Uri, "calc", "print 1");

            Assert.False(await supported.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        /// <summary>A check that finds each print, as a check would find errors in embedded code.</summary>
        private static Task<ImmutableArray<TextProblem>> FindPrints(CheckRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Regex.Matches(request.Text, "print")
                .Select(m => new TextProblem("Check", new TextSpan(m.Index, m.Length), "A print", true, null))
                .ToImmutableArray());

        private static string Show(Diagnostic d) => $"{d.Range.Start.Line}:{d.Range.Start.Character} {d.Source} {d.Message.String}";

        private static async Task<Server> StartAsync(Func<CheckRequest, CancellationToken, Task<ImmutableArray<TextProblem>>> check, TimeSpan? delay = null, Action<OmniSharp.Extensions.LanguageServer.Client.LanguageClientOptions>? configure = null)
        {
            var language = CalcLanguage.Create() with { Check = check, CheckDelay = delay ?? TimeSpan.FromMilliseconds(10) };
            var toServer = new Pipe();
            var toClient = new Pipe();
            var running = DslServer.RunAsync(language, toServer.Reader.AsStream(), toClient.Writer.AsStream());
            var session = await LspSession.ConnectAsync(toClient.Reader.AsStream(), toServer.Writer.AsStream(), configure);
            return new Server(session, running);
        }

        private sealed record Server(LspSession Session, Task Running) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Session.DisposeAsync();
                await Running.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }
}
