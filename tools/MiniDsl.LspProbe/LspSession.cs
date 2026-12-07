using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Client;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.General;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace MiniDsl.LspProbe
{
    /// <summary>
    /// An LSP client talking to a language server, as an editor does: a server process over its
    /// standard input and output, or a server on a pair of streams.
    /// </summary>
    public sealed class LspSession : IAsyncDisposable
    {
        private readonly Process? _process;
        private readonly ConcurrentDictionary<DocumentUri, TaskCompletionSource<PublishDiagnosticsParams>> _diagnostics = new();
        private readonly object _publishedLock = new();
        private readonly Dictionary<DocumentUri, PublishDiagnosticsParams> _latest = new();
        private TaskCompletionSource _published = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private LspSession(Process? process)
        {
            _process = process;
        }

        public LanguageClient Client { get; private set; } = null!;

        /// <summary>What the server wrote to its standard error.</summary>
        public string Errors { get; private set; } = "";

        /// <summary>Starts <paramref name="command"/> with <paramref name="arguments"/>, and initializes it as a client that supports what the server gives.</summary>
        public static async Task<LspSession> StartAsync(string command, IEnumerable<string> arguments, CancellationToken cancellationToken = default)
        {
            var start = new ProcessStartInfo(command)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            var process = Process.Start(start) ?? throw new InvalidOperationException($"Couldn't start {command}");
            var session = new LspSession(process);
            _ = Task.Run(async () => session.Errors = await process.StandardError.ReadToEndAsync(), cancellationToken);
            await session.InitializeAsync(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, cancellationToken).ConfigureAwait(false);
            return session;
        }

        /// <summary>Initializes a server that reads <paramref name="serverInput"/> and writes <paramref name="serverOutput"/>, such as one in this process.</summary>
        /// <param name="configure">More for the client, such as an experimental capability and a handler for the request it allows.</param>
        public static async Task<LspSession> ConnectAsync(System.IO.Stream serverOutput, System.IO.Stream serverInput, Action<LanguageClientOptions>? configure = null, CancellationToken cancellationToken = default)
        {
            var session = new LspSession(null);
            await session.InitializeAsync(serverOutput, serverInput, cancellationToken, configure).ConfigureAwait(false);
            return session;
        }

        private async Task InitializeAsync(System.IO.Stream input, System.IO.Stream output, CancellationToken cancellationToken, Action<LanguageClientOptions>? configure = null)
        {
            Client = LanguageClient.Create(options => Configure(options, input, output, configure));
            await Client.Initialize(cancellationToken).ConfigureAwait(false);
        }

        private void Configure(LanguageClientOptions options, System.IO.Stream input, System.IO.Stream output, Action<LanguageClientOptions>? configure)
        {
            configure?.Invoke(options);
            options
                .WithInput(input)
                .WithOutput(output)
                .WithRootUri(DocumentUri.FromFileSystemPath(Environment.CurrentDirectory))
                .WithCapability(new DocumentSymbolCapability { HierarchicalDocumentSymbolSupport = true })
                .WithCapability(new CompletionCapability())
                .WithCapability(new DefinitionCapability())
                .WithCapability(new ReferenceCapability())
                .WithCapability(new SemanticTokensCapability
                {
                    Requests = new SemanticTokensCapabilityRequests { Full = new SemanticTokensCapabilityRequestFull() },
                    TokenTypes = new Container<SemanticTokenType>(SemanticTokenType.Defaults),
                    TokenModifiers = new Container<SemanticTokenModifier>(SemanticTokenModifier.Defaults),
                    Formats = new Container<SemanticTokenFormat>(SemanticTokenFormat.Relative),
                })
                .WithCapability(new PublishDiagnosticsCapability())
                .OnPublishDiagnostics(Published);
        }

        private void Published(PublishDiagnosticsParams published)
        {
            _diagnostics.GetOrAdd(published.Uri, _ => new TaskCompletionSource<PublishDiagnosticsParams>()).TrySetResult(published);
            lock (_publishedLock)
            {
                _latest[published.Uri] = published;
                _published.TrySetResult();
                _published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        /// <summary>
        /// Waits until the latest diagnostics the server published for a document pass
        /// <paramref name="until"/>, as a server that publishes again after a slower check does.
        /// </summary>
        public async Task<PublishDiagnosticsParams> DiagnosticsAsync(DocumentUri uri, Func<PublishDiagnosticsParams, bool> until, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
            while (true)
            {
                Task next;
                lock (_publishedLock)
                {
                    if (_latest.TryGetValue(uri, out var latest) && until(latest))
                    {
                        return latest;
                    }

                    next = _published.Task;
                }

                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                {
                    throw new TimeoutException($"The server published no diagnostics for {uri} that passed the test");
                }

                await next.WaitAsync(left, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Opens a document, and gives the diagnostics the server publishes for it.</summary>
        public async Task<PublishDiagnosticsParams> OpenAsync(DocumentUri uri, string languageId, string text, CancellationToken cancellationToken = default)
        {
            var published = Expect(uri);
            Client.TextDocument.DidOpenTextDocument(new DidOpenTextDocumentParams
            {
                TextDocument = new TextDocumentItem { Uri = uri, LanguageId = languageId, Version = 1, Text = text },
            });
            return await published.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Changes a document's whole text, and gives the diagnostics the server publishes for it.</summary>
        public async Task<PublishDiagnosticsParams> ChangeAsync(DocumentUri uri, int version, string text, CancellationToken cancellationToken = default)
        {
            var published = Expect(uri);
            Client.TextDocument.DidChangeTextDocument(new DidChangeTextDocumentParams
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = uri, Version = version },
                ContentChanges = new Container<TextDocumentContentChangeEvent>(new TextDocumentContentChangeEvent { Text = text }),
            });
            return await published.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        }

        private Task<PublishDiagnosticsParams> Expect(DocumentUri uri)
        {
            var source = new TaskCompletionSource<PublishDiagnosticsParams>();
            _diagnostics[uri] = source;
            return source.Task;
        }

        public async Task<IReadOnlyList<DocumentSymbol>> SymbolsAsync(DocumentUri uri, CancellationToken cancellationToken = default)
        {
            var symbols = await Client.TextDocument.RequestDocumentSymbol(new DocumentSymbolParams { TextDocument = uri }, cancellationToken);
            return (symbols ?? Enumerable.Empty<SymbolInformationOrDocumentSymbol>()).Where(s => s.IsDocumentSymbol).Select(s => s.DocumentSymbol!).ToList();
        }

        public async Task<IReadOnlyList<CompletionItem>> CompleteAsync(DocumentUri uri, Position position, CancellationToken cancellationToken = default)
        {
            var items = await Client.TextDocument.RequestCompletion(new CompletionParams { TextDocument = uri, Position = position }, cancellationToken);
            return items.ToList();
        }

        public async Task<IReadOnlyList<Location>> DefinitionAsync(DocumentUri uri, Position position, CancellationToken cancellationToken = default)
        {
            var locations = await Client.TextDocument.RequestDefinition(new DefinitionParams { TextDocument = uri, Position = position }, cancellationToken);
            return (locations ?? Enumerable.Empty<LocationOrLocationLink>()).Where(l => l.IsLocation).Select(l => l.Location!).ToList();
        }

        public async Task<IReadOnlyList<Location>> ReferencesAsync(DocumentUri uri, Position position, CancellationToken cancellationToken = default)
        {
            var locations = await Client.TextDocument.RequestReferences(
                new ReferenceParams { TextDocument = uri, Position = position, Context = new ReferenceContext { IncludeDeclaration = true } },
                cancellationToken);
            return locations?.ToList() ?? new List<Location>();
        }

        /// <summary>Whether the server runs documents: it says <c>run</c> in the experimental capabilities of its initialize result.</summary>
        public bool CanRun =>
            Client.ServerSettings.Capabilities.Experimental.TryGetValue("run", out var run) && run.Type == JTokenType.Boolean && run.Value<bool>();

        /// <summary>Runs the document with MiniDsl's <c>minidsl/run</c> request: its output, and whether it succeeded.</summary>
        public async Task<(string Output, bool Succeeded)> RunAsync(DocumentUri uri, CancellationToken cancellationToken = default)
        {
            var result = await Client.SendRequest("minidsl/run", new { textDocument = new { uri = uri.ToString() } }).Returning<JObject>(cancellationToken);
            return (result["output"]?.Value<string>() ?? "", result["succeeded"]?.Value<bool>() ?? false);
        }

        /// <summary>The semantic tokens, decoded: each one's range, type and modifiers.</summary>
        public async Task<IReadOnlyList<(Range Range, string Type, IReadOnlyList<string> Modifiers)>> TokensAsync(DocumentUri uri, CancellationToken cancellationToken = default)
        {
            // The server registers semantic tokens when it starts, or, with a client that allows it, after.
            var legend = Client.ServerSettings.Capabilities.SemanticTokensProvider?.Legend
                ?? Client.RegistrationManager.CurrentRegistrations
                    .Select(r => r.RegisterOptions)
                    .OfType<SemanticTokensRegistrationOptions>()
                    .Select(o => o.Legend)
                    .FirstOrDefault()
                ?? throw new InvalidOperationException("The server gives no semantic tokens: " + string.Join(", ", Client.RegistrationManager.CurrentRegistrations.Select(r => $"{r.Method} {r.RegisterOptions?.GetType().Name}")));
            var tokens = await Client.TextDocument.RequestSemanticTokensFull(new SemanticTokensParams { TextDocument = uri }, cancellationToken);
            var decoded = new List<(Range, string, IReadOnlyList<string>)>();
            var data = tokens?.Data ?? default;
            var (line, character) = (0, 0);
            for (var i = 0; i + 4 < data.Length; i += 5)
            {
                line += data[i];
                character = data[i] == 0 ? character + data[i + 1] : data[i + 1];
                var type = legend.TokenTypes.ElementAt(data[i + 3]).ToString();
                var modifiers = legend.TokenModifiers.Where((_, bit) => (data[i + 4] & (1 << bit)) != 0).Select(m => m.ToString()).ToList();
                decoded.Add((new Range(line, character, line, character + data[i + 2]), type, modifiers));
            }

            return decoded;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Client.Shutdown().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                Client.SendExit();
                if (_process != null)
                {
                    await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // A server that doesn't exit is stopped.
            }
            finally
            {
                if (_process is { HasExited: false })
                {
                    _process.Kill(entireProcessTree: true);
                }

                Client.Dispose();
                _process?.Dispose();
            }
        }
    }
}
