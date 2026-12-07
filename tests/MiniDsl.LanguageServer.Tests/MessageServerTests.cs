using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Calc.LanguageServer;
using MiniDsl.LanguageServer.Server;
using Newtonsoft.Json.Linq;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>
    /// The server for a transport of whole messages (<see cref="MessageServer"/>), as a page's
    /// Web Worker runs it: Calc's language, with messages passed as strings.
    /// </summary>
    public class MessageServerTests
    {
        private const string Uri = "file:///playground/example.calc";

        [Fact]
        public void Initialize_gives_the_legend_and_full_sync()
        {
            var client = new Client(CalcLanguage.Create());

            var result = client.Request("initialize", new JObject { ["capabilities"] = new JObject() });

            Assert.Equal(1, result["capabilities"]!["textDocumentSync"]!["change"]!.Value<int>());
            Assert.Contains("keyword", result["capabilities"]!["semanticTokensProvider"]!["legend"]!["tokenTypes"]!.Values<string>());
        }

        [Fact]
        public void An_open_document_publishes_its_problems()
        {
            var client = Opened("let x = 1\nprint y");

            var published = client.Notifications("textDocument/publishDiagnostics").Single();

            Assert.Equal(Uri, published["uri"]!.Value<string>());
            Assert.Equal("No variable is named 'y'", published["diagnostics"]!.Single()["message"]!.Value<string>());
            Assert.Equal(1, published["diagnostics"]!.Single()["range"]!["start"]!["line"]!.Value<int>());
        }

        [Fact]
        public void A_change_publishes_again()
        {
            var client = Opened("print y");

            client.Notify("textDocument/didChange", new JObject
            {
                ["textDocument"] = new JObject { ["uri"] = Uri, ["version"] = 2 },
                ["contentChanges"] = new JArray(new JObject { ["text"] = "let y = 1\nprint y" }),
            });

            Assert.Empty(client.Notifications("textDocument/publishDiagnostics").Last()["diagnostics"]!);
        }

        [Fact]
        public void Answers_symbols_tokens_completion_definition_and_references()
        {
            var client = Opened("let x = 1\nprint x");
            var at = (int line, int character) => new JObject
            {
                ["textDocument"] = new JObject { ["uri"] = Uri },
                ["position"] = new JObject { ["line"] = line, ["character"] = character },
                ["context"] = new JObject { ["includeDeclaration"] = true },
            };

            var symbols = client.Request("textDocument/documentSymbol", new JObject { ["textDocument"] = new JObject { ["uri"] = Uri } });
            var tokens = client.Request("textDocument/semanticTokens/full", new JObject { ["textDocument"] = new JObject { ["uri"] = Uri } });
            var completion = client.Request("textDocument/completion", at(1, 0));
            var definition = client.Request("textDocument/definition", at(1, 6));
            var references = client.Request("textDocument/references", at(1, 6));

            Assert.NotEmpty(symbols);
            Assert.Equal(0, tokens["data"]!.Count() % 5);
            // A complete list goes as an array of items, as from the stdio server.
            Assert.Contains("print", completion.Select(i => i["label"]!.Value<string>()));
            Assert.Equal(0, definition["range"]!["start"]!["line"]!.Value<int>());
            Assert.Equal(2, references.Count());
        }

        [Fact]
        public void Initialize_says_whether_the_language_runs()
        {
            var runs = new Client(CalcLanguage.Create()).Request("initialize", new JObject { ["capabilities"] = new JObject() });
            var doesnt = new Client(CalcLanguage.Create() with { Run = null }).Request("initialize", new JObject { ["capabilities"] = new JObject() });

            Assert.True(runs["capabilities"]!["experimental"]!["run"]!.Value<bool>());
            Assert.False(doesnt["capabilities"]!["experimental"]!["run"]!.Value<bool>());
        }

        [Fact]
        public async Task Runs_the_document()
        {
            var client = Opened("let width = 40\nlet height = 2\nprint width * height\nprint width + height");

            var result = await client.RequestAsync("minidsl/run", new JObject { ["textDocument"] = new JObject { ["uri"] = Uri } });

            Assert.Equal("80\n42", result["output"]!.Value<string>());
            Assert.True(result["succeeded"]!.Value<bool>());
        }

        [Fact]
        public async Task A_document_with_problems_doesnt_run()
        {
            var client = Opened("print 1\nprint y");

            var result = await client.RequestAsync("minidsl/run", new JObject { ["textDocument"] = new JObject { ["uri"] = Uri } });

            Assert.Equal("The program has problems, so it can't run.\nLine 2: No variable is named 'y'", result["output"]!.Value<string>());
            Assert.False(result["succeeded"]!.Value<bool>());
        }

        [Fact]
        public async Task A_run_gets_the_files_open_in_other_languages()
        {
            var client = new Client(CalcLanguage.Create() with
            {
                Run = (request, _) => Task.FromResult(new RunResult(string.Join("\n", request.OtherFiles.Select(f => $"{f.Path} {f.LanguageId} {f.Text}")), true)),
            });
            client.Request("initialize", new JObject { ["capabilities"] = new JObject() });
            client.Notify("textDocument/didOpen", Document("print 1"));
            JObject Other(string name, string text) => new()
            {
                ["textDocument"] = new JObject { ["uri"] = $"file:///playground/{name}", ["languageId"] = "csharp", ["version"] = 1, ["text"] = text },
            };
            client.Notify("textDocument/didOpen", Other("B.cs", "class B {}"));
            client.Notify("textDocument/didOpen", Other("A.cs", "class A {}"));
            client.Notify("textDocument/didOpen", Other("C.cs", "class C {}"));
            client.Notify("textDocument/didChange", new JObject
            {
                ["textDocument"] = new JObject { ["uri"] = "file:///playground/A.cs", ["version"] = 2 },
                ["contentChanges"] = new JArray(new JObject { ["text"] = "class A2 {}" }),
            });
            client.Notify("textDocument/didClose", new JObject { ["textDocument"] = new JObject { ["uri"] = "file:///playground/C.cs" } });

            var result = await client.RequestAsync("minidsl/run", new JObject { ["textDocument"] = new JObject { ["uri"] = Uri } });

            Assert.Equal("/playground/A.cs csharp class A2 {}\n/playground/B.cs csharp class B {}", result["output"]!.Value<string>());
            Assert.All(client.Notifications("textDocument/publishDiagnostics"), p => Assert.Equal(Uri, p["uri"]!.Value<string>()));
        }

        [Fact]
        public void Without_a_run_a_run_is_an_unknown_request()
        {
            var client = new Client(CalcLanguage.Create() with { Run = null });

            client.Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "minidsl/run", ["params"] = new JObject() });

            Assert.Equal(-32601, client.Sent.Single()["error"]!["code"]!.Value<int>());
        }

        [Fact]
        public void An_unknown_request_is_an_error()
        {
            var client = new Client(CalcLanguage.Create());

            client.Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "test/nothing" });

            Assert.Equal(-32601, client.Sent.Single()["error"]!["code"]!.Value<int>());
        }

        [Fact]
        public async Task A_check_asks_the_client_and_publishes_its_answer()
        {
            async Task<ImmutableArray<TextProblem>> Ask(CheckRequest request, CancellationToken cancellationToken)
            {
                if (!request.Client.Supports("spelling"))
                {
                    return ImmutableArray<TextProblem>.Empty;
                }

                var answer = await request.Client.RequestAsync<string>("test/spell", new { word = "print" }, cancellationToken);
                return ImmutableArray.Create(new TextProblem("Check", new TextSpan(0, 5), answer, false, null));
            }

            var client = new Client(CalcLanguage.Create() with { Check = Ask, CheckDelay = TimeSpan.Zero });
            client.Request("initialize", new JObject { ["capabilities"] = new JObject { ["experimental"] = new JObject { ["spelling"] = true } } });
            client.Notify("textDocument/didOpen", Document("print 1"));

            var request = await client.WaitForAsync(m => m["method"]?.Value<string>() == "test/spell");
            client.Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = request["id"], ["result"] = "prnt" });
            var published = await client.WaitForAsync(m => m["method"]?.Value<string>() == "textDocument/publishDiagnostics" && m["params"]!["diagnostics"]!.Any());

            Assert.Equal("print", request["params"]!["word"]!.Value<string>());
            Assert.Equal("prnt", published["params"]!["diagnostics"]!.Single()["message"]!.Value<string>());
        }

        private static Client Opened(string text)
        {
            var client = new Client(CalcLanguage.Create());
            client.Request("initialize", new JObject { ["capabilities"] = new JObject() });
            client.Notify("textDocument/didOpen", Document(text));
            return client;
        }

        private static JObject Document(string text) => new()
        {
            ["textDocument"] = new JObject { ["uri"] = Uri, ["languageId"] = "calc", ["version"] = 1, ["text"] = text },
        };

        /// <summary>A client that keeps every message the server sends.</summary>
        private sealed class Client
        {
            private readonly MessageServer _server;
            private readonly ConcurrentQueue<JObject> _sent = new();
            private readonly SemaphoreSlim _arrived = new(0);
            private int _nextId;

            public Client(DslLanguage language) => _server = new MessageServer(language, json =>
            {
                _sent.Enqueue(JObject.Parse(json));
                _arrived.Release();
            });

            public ImmutableArray<JObject> Sent => _sent.ToImmutableArray();

            public void Send(JObject message) => _server.Receive(message.ToString());

            public void Notify(string method, JObject parameters) =>
                Send(new JObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

            /// <summary>Sends a request; the server answers before <see cref="MessageServer.Receive"/> returns.</summary>
            public JToken Request(string method, JObject parameters)
            {
                var id = ++_nextId;
                Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
                var response = _sent.Last(m => m["id"]?.Value<int?>() == id && m["method"] is null);
                Assert.Null(response["error"]);
                return response["result"]!;
            }

            /// <summary>Sends a request the server answers later, such as a run, and waits for the answer.</summary>
            public async Task<JToken> RequestAsync(string method, JObject parameters)
            {
                var id = ++_nextId;
                Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
                var response = await WaitForAsync(m => m["id"]?.Value<int?>() == id && m["method"] is null);
                Assert.Null(response["error"]);
                return response["result"]!;
            }

            public ImmutableArray<JToken> Notifications(string method) =>
                _sent.Where(m => m["method"]?.Value<string>() == method && m["id"] is null).Select(m => m["params"]!).ToImmutableArray();

            public async Task<JObject> WaitForAsync(Func<JObject, bool> match)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (true)
                {
                    if (_sent.FirstOrDefault(match) is { } found)
                    {
                        return found;
                    }

                    await _arrived.WaitAsync(timeout.Token);
                }
            }
        }
    }
}
