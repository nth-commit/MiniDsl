using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using MiniDsl.LanguageServer.Features;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;

namespace MiniDsl.LanguageServer.Server
{
    /// <summary>Keeps each open document's text, whole on every change, and publishes its diagnostics.</summary>
    internal sealed class TextSync : TextDocumentSyncHandlerBase
    {
        private readonly Workspace _workspace;
        private readonly ILanguageServerFacade _server;

        public TextSync(Workspace workspace, ILanguageServerFacade server)
        {
            _workspace = workspace;
            _server = server;
        }

        public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri) => new(uri, _workspace.Language.Id);

        public override Task<Unit> Handle(DidOpenTextDocumentParams request, CancellationToken cancellationToken)
        {
            Update(request.TextDocument.Uri, request.TextDocument.Version, request.TextDocument.Text);
            return Unit.Task;
        }

        public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken cancellationToken)
        {
            // Full sync: the last change holds the whole text.
            if (request.ContentChanges.LastOrDefault() is { } change)
            {
                Update(request.TextDocument.Uri, request.TextDocument.Version, change.Text);
            }

            return Unit.Task;
        }

        public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken cancellationToken) => Unit.Task;

        public override Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken cancellationToken)
        {
            _workspace.Close(request.TextDocument.Uri);
            _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams { Uri = request.TextDocument.Uri, Diagnostics = new Container<Diagnostic>() });
            return Unit.Task;
        }

        protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(TextSynchronizationCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
            Change = TextDocumentSyncKind.Full,
            Save = new SaveOptions { IncludeText = false },
        };

        /// <summary>Compiles the new text and publishes its problems, then starts a check of it when the language has one.</summary>
        private void Update(DocumentUri uri, int? version, string text)
        {
            var (document, check) = _workspace.Update(uri, text);
            Publish(uri, version, document);
            if (_workspace.Language.Check is { } run)
            {
                _ = Task.Run(() => CheckAsync(uri, version, document, run, check));
            }
        }

        private async Task CheckAsync(DocumentUri uri, int? version, Document document, Func<string, string, CancellationToken, Task<ImmutableArray<TextProblem>>> run, CancellationToken check)
        {
            ImmutableArray<TextProblem> problems;
            try
            {
                await Task.Delay(_workspace.Language.CheckDelay, check).ConfigureAwait(false);
                problems = await run(uri.GetFileSystemPath(), document.Text, check).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (check.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                problems = ImmutableArray.Create(new TextProblem("Check", new TextSpan(0, 0), $"The {_workspace.Language.Id} check failed: {exception.GetBaseException().Message}", true, null));
            }

            if (!check.IsCancellationRequested && _workspace.Checked(uri, document, problems))
            {
                Publish(uri, version, document);
            }
        }

        /// <summary>The compile's problems, then the latest check's.</summary>
        private void Publish(DocumentUri uri, int? version, Document document) =>
            _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
            {
                Uri = uri,
                Version = version,
                Diagnostics = new Container<Diagnostic>(Diagnostics.Of(document).Concat(_workspace.CheckedProblems(uri).Select(p => Diagnostics.Of(document, p)))),
            });
    }

    internal sealed class Symbols : DocumentSymbolHandlerBase
    {
        private readonly Workspace _workspace;

        public Symbols(Workspace workspace) => _workspace = workspace;

        public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(DocumentSymbolParams request, CancellationToken cancellationToken) =>
            Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(_workspace.Get(request.TextDocument.Uri) is { } document
                ? new SymbolInformationOrDocumentSymbolContainer(Outline.Of(document).Select(s => new SymbolInformationOrDocumentSymbol(s)))
                : null);

        protected override DocumentSymbolRegistrationOptions CreateRegistrationOptions(DocumentSymbolCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
        };
    }

    internal sealed class Tokens : SemanticTokensHandlerBase
    {
        private readonly Workspace _workspace;

        public Tokens(Workspace workspace) => _workspace = workspace;

        protected override Task Tokenize(SemanticTokensBuilder builder, ITextDocumentIdentifierParams identifier, CancellationToken cancellationToken)
        {
            if (_workspace.Get(identifier.TextDocument.Uri) is { } document)
            {
                foreach (var highlight in Highlighting.Of(document))
                {
                    builder.Push(highlight.Line, highlight.Character, highlight.Length, highlight.Class.Type, highlight.Class.Modifiers);
                }
            }

            return Task.CompletedTask;
        }

        protected override Task<SemanticTokensDocument> GetSemanticTokensDocument(ITextDocumentIdentifierParams @params, CancellationToken cancellationToken) =>
            Task.FromResult(new SemanticTokensDocument(Highlighting.Legend));

        protected override SemanticTokensRegistrationOptions CreateRegistrationOptions(SemanticTokensCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
            Legend = Highlighting.Legend,
            Full = new SemanticTokensCapabilityRequestFull { Delta = true },
            Range = true,
        };
    }

    internal sealed class Completion : CompletionHandlerBase
    {
        private readonly Workspace _workspace;

        public Completion(Workspace workspace) => _workspace = workspace;

        public override Task<CompletionList> Handle(CompletionParams request, CancellationToken cancellationToken) =>
            Task.FromResult(_workspace.Get(request.TextDocument.Uri) is { } document
                ? new CompletionList(Completions.At(document, document.Lines.OffsetOf(request.Position)))
                : new CompletionList());

        public override Task<CompletionItem> Handle(CompletionItem request, CancellationToken cancellationToken) => Task.FromResult(request);

        protected override CompletionRegistrationOptions CreateRegistrationOptions(CompletionCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
            ResolveProvider = false,
        };
    }

    internal sealed class Definition : DefinitionHandlerBase
    {
        private readonly Workspace _workspace;

        public Definition(Workspace workspace) => _workspace = workspace;

        public override Task<LocationOrLocationLinks?> Handle(DefinitionParams request, CancellationToken cancellationToken)
        {
            if (_workspace.Get(request.TextDocument.Uri) is not { } document
                || Navigation.DefinitionAt(document.Analysis, document.Lines.OffsetOf(request.Position)) is not { } target)
            {
                return Task.FromResult<LocationOrLocationLinks?>(null);
            }

            return Task.FromResult<LocationOrLocationLinks?>(new LocationOrLocationLinks(new LocationOrLocationLink(new Location
            {
                Uri = request.TextDocument.Uri,
                Range = document.Lines.RangeOf(Navigation.NameSpanOf(target)),
            })));
        }

        protected override DefinitionRegistrationOptions CreateRegistrationOptions(DefinitionCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
        };
    }

    internal sealed class References : ReferencesHandlerBase
    {
        private readonly Workspace _workspace;

        public References(Workspace workspace) => _workspace = workspace;

        public override Task<LocationContainer?> Handle(ReferenceParams request, CancellationToken cancellationToken)
        {
            if (_workspace.Get(request.TextDocument.Uri) is not { } document)
            {
                return Task.FromResult<LocationContainer?>(null);
            }

            var (target, references) = Navigation.ReferencesAt(document.Analysis, document.Lines.OffsetOf(request.Position));
            var spans = references.Select(r => r.Span);
            if (target != null && request.Context.IncludeDeclaration)
            {
                spans = spans.Prepend(Navigation.NameSpanOf(target));
            }

            return Task.FromResult<LocationContainer?>(new LocationContainer(spans.Select(span => new Location
            {
                Uri = request.TextDocument.Uri,
                Range = document.Lines.RangeOf(span),
            })));
        }

        protected override ReferenceRegistrationOptions CreateRegistrationOptions(ReferenceCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
        };
    }
}
