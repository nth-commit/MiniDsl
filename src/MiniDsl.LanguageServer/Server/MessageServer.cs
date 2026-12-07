using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;

namespace MiniDsl.LanguageServer.Server
{
    /// <summary>
    /// The language server for a transport that carries whole JSON-RPC messages, such as a page's
    /// <c>postMessage</c> to a Web Worker. It answers the same requests as <see cref="DslServer"/>,
    /// with the same code, but runs on one thread with no host: it needs no threads of its own,
    /// so it runs in .NET on WebAssembly. Each message is one JSON-RPC message, with no
    /// Content-Length header.
    /// </summary>
    public sealed class MessageServer
    {
        private readonly Action<string> _send;
        private readonly JsonSerializer _serializer = new LspSerializer().JsonSerializer;
        private readonly DocumentSync _sync;
        private readonly DslClient _client;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JToken?>> _pending = new();
        private JObject? _experimental;
        private int _nextId;

        /// <param name="send">Sends the client one message.</param>
        public MessageServer(DslLanguage language, Action<string> send)
        {
            _send = send;
            _client = new DslClient(() => _experimental, SendRequestAsync);
            _sync = new DocumentSync(new Workspace(language), _client, p => Notify("textDocument/publishDiagnostics", p));
        }

        /// <summary>Whether the client sent <c>exit</c>.</summary>
        public bool Exited { get; private set; }

        private Workspace Workspace => _sync.Workspace;

        /// <summary>Handles one message from the client: a request, which it answers, a notification, or the answer to a request of the server's.</summary>
        public void Receive(string json)
        {
            var message = JObject.Parse(json);
            var id = message["id"];
            if (message["method"]?.Value<string>() is not { } method)
            {
                Answered(id, message);
                return;
            }

            var parameters = message["params"];
            if (id is null)
            {
                Notified(method, parameters);
                return;
            }

            if (method == Requests.RunMethod && Workspace.Language.Run != null)
            {
                // A run can take a while, and ask the client: it answers when it finishes.
                _ = RunAsync(id, parameters);
                return;
            }

            try
            {
                Respond(id, new JObject { ["result"] = Answer(method, parameters) ?? JValue.CreateNull() });
            }
            catch (MethodNotFound)
            {
                Respond(id, Error(-32601, $"Unhandled method {method}"));
            }
            catch (Exception exception)
            {
                Respond(id, Error(-32603, exception.GetBaseException().Message));
            }
        }

        private JToken? Answer(string method, JToken? parameters)
        {
            switch (method)
            {
                case "initialize":
                    _experimental = parameters?["capabilities"]?["experimental"] as JObject;
                    return Serialize(new
                    {
                        capabilities = new
                        {
                            // Change 1 is full sync: each change holds the whole text.
                            textDocumentSync = new { openClose = true, change = 1, save = new { includeText = false } },
                            documentSymbolProvider = true,
                            semanticTokensProvider = new { legend = Features.Highlighting.Legend, full = true },
                            completionProvider = new { resolveProvider = false },
                            definitionProvider = true,
                            referencesProvider = true,
                            experimental = new JObject { [Requests.RunCapability] = Workspace.Language.Run != null },
                        },
                        serverInfo = new { name = "MiniDsl", version = typeof(MessageServer).Assembly.GetName().Version?.ToString() },
                    });
                case "shutdown":
                    return null;
                case "textDocument/documentSymbol":
                    return Read<DocumentSymbolParams>(parameters) is var symbols && Workspace.Get(symbols.TextDocument.Uri) is { } a
                        ? Serialize(Requests.Symbols(a))
                        : null;
                case "textDocument/semanticTokens/full":
                    return Read<SemanticTokensParams>(parameters) is var tokens && Workspace.Get(tokens.TextDocument.Uri) is { } b
                        ? new JObject { ["data"] = new JArray(Requests.Tokens(b)) }
                        : null;
                case "textDocument/completion":
                    return Read<CompletionParams>(parameters) is var completion && Workspace.Get(completion.TextDocument.Uri) is { } c
                        ? Serialize(Requests.Completion(c, completion.Position))
                        : Serialize(new CompletionList());
                case "textDocument/definition":
                    return Read<DefinitionParams>(parameters) is var definition && Workspace.Get(definition.TextDocument.Uri) is { } d
                        && Requests.Definition(d, definition.TextDocument.Uri, definition.Position) is { } location
                        ? Serialize(location)
                        : null;
                case "textDocument/references":
                    return Read<ReferenceParams>(parameters) is var references && Workspace.Get(references.TextDocument.Uri) is { } e
                        ? Serialize(Requests.References(e, references.TextDocument.Uri, references.Position, references.Context?.IncludeDeclaration ?? false))
                        : null;
                default:
                    throw new MethodNotFound();
            }
        }

        private void Notified(string method, JToken? parameters)
        {
            switch (method)
            {
                case "textDocument/didOpen":
                    var open = Read<DidOpenTextDocumentParams>(parameters);
                    _sync.Open(open.TextDocument.Uri, open.TextDocument.LanguageId, open.TextDocument.Version, open.TextDocument.Text);
                    break;
                case "textDocument/didChange":
                    // Full sync: the last change holds the whole text.
                    var change = Read<DidChangeTextDocumentParams>(parameters);
                    if (change.ContentChanges is { } changes && System.Linq.Enumerable.LastOrDefault(changes) is { } last)
                    {
                        _sync.Change(change.TextDocument.Uri, change.TextDocument.Version, last.Text);
                    }

                    break;
                case "textDocument/didClose":
                    _sync.Close(Read<DidCloseTextDocumentParams>(parameters).TextDocument.Uri);
                    break;
                case "exit":
                    Exited = true;
                    break;
            }
        }

        private async Task RunAsync(JToken id, JToken? parameters)
        {
            try
            {
                var result = await Requests.RunAsync(Workspace, Read<RunParams>(parameters).TextDocument.Uri, _client, CancellationToken.None).ConfigureAwait(false);
                Respond(id, new JObject { ["result"] = result == null ? JValue.CreateNull() : Serialize(result) });
            }
            catch (Exception exception)
            {
                Respond(id, Error(-32603, exception.GetBaseException().Message));
            }
        }

        /// <summary>Completes the server's request that <paramref name="message"/> answers.</summary>
        private void Answered(JToken? id, JObject message)
        {
            if (id is null || !_pending.TryRemove(id.ToString(), out var pending))
            {
                return;
            }

            if (message["error"] is JObject error)
            {
                pending.TrySetException(new InvalidOperationException(error["message"]?.Value<string>() ?? "The client failed"));
            }
            else
            {
                pending.TrySetResult(message["result"]);
            }
        }

        private async Task<JToken?> SendRequestAsync(string method, object parameters, CancellationToken cancellationToken)
        {
            var id = $"s{Interlocked.Increment(ref _nextId)}";
            var pending = new TaskCompletionSource<JToken?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = pending;
            using var registration = cancellationToken.Register(() =>
            {
                if (_pending.TryRemove(id, out var cancelled))
                {
                    cancelled.TrySetCanceled(cancellationToken);
                }
            });
            Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = Serialize(parameters) });
            return await pending.Task.ConfigureAwait(false);
        }

        private void Notify(string method, object parameters) =>
            Send(new JObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = Serialize(parameters) });

        private void Respond(JToken id, JObject outcome)
        {
            outcome.AddFirst(new JProperty("id", id));
            outcome.AddFirst(new JProperty("jsonrpc", "2.0"));
            Send(outcome);
        }

        private static JObject Error(int code, string message) => new() { ["error"] = new JObject { ["code"] = code, ["message"] = message } };

        private void Send(JObject message) => _send(message.ToString(Formatting.None));

        private JToken Serialize(object value) => JToken.FromObject(value, _serializer);

        private T Read<T>(JToken? parameters) =>
            (parameters ?? throw new ArgumentException("The request has no params")).ToObject<T>(_serializer)
            ?? throw new ArgumentException("The request has no params");

        private sealed class MethodNotFound : Exception;
    }
}
