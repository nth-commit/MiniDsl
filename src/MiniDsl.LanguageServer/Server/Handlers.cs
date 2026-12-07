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
        private readonly DocumentSync _sync;

        public TextSync(Workspace workspace, ILanguageServerFacade server) =>
            _sync = new DocumentSync(workspace, new DslClient(server), server.TextDocument.PublishDiagnostics);

        public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri) => new(uri, _sync.Workspace.Language.Id);

        public override Task<Unit> Handle(DidOpenTextDocumentParams request, CancellationToken cancellationToken)
        {
            _sync.Open(request.TextDocument.Uri, request.TextDocument.LanguageId, request.TextDocument.Version, request.TextDocument.Text);
            return Unit.Task;
        }

        public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken cancellationToken)
        {
            // Full sync: the last change holds the whole text.
            if (request.ContentChanges.LastOrDefault() is { } change)
            {
                _sync.Change(request.TextDocument.Uri, request.TextDocument.Version, change.Text);
            }

            return Unit.Task;
        }

        public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken cancellationToken) => Unit.Task;

        public override Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken cancellationToken)
        {
            _sync.Close(request.TextDocument.Uri);
            return Unit.Task;
        }

        protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(TextSynchronizationCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_sync.Workspace.Language.Id),
            Change = TextDocumentSyncKind.Full,
            Save = new SaveOptions { IncludeText = false },
        };
    }

    internal sealed class Symbols : DocumentSymbolHandlerBase
    {
        private readonly Workspace _workspace;

        public Symbols(Workspace workspace) => _workspace = workspace;

        public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(DocumentSymbolParams request, CancellationToken cancellationToken) =>
            Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(_workspace.Get(request.TextDocument.Uri) is { } document
                ? new SymbolInformationOrDocumentSymbolContainer(Requests.Symbols(document).Select(s => new SymbolInformationOrDocumentSymbol(s)))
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
                ? Requests.Completion(document, request.Position)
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

        public override Task<LocationOrLocationLinks?> Handle(DefinitionParams request, CancellationToken cancellationToken) =>
            Task.FromResult(_workspace.Get(request.TextDocument.Uri) is { } document && Requests.Definition(document, request.TextDocument.Uri, request.Position) is { } location
                ? new LocationOrLocationLinks(new LocationOrLocationLink(location))
                : null);

        protected override DefinitionRegistrationOptions CreateRegistrationOptions(DefinitionCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
        };
    }

    internal sealed class References : ReferencesHandlerBase
    {
        private readonly Workspace _workspace;

        public References(Workspace workspace) => _workspace = workspace;

        public override Task<LocationContainer?> Handle(ReferenceParams request, CancellationToken cancellationToken) =>
            Task.FromResult(_workspace.Get(request.TextDocument.Uri) is { } document
                ? new LocationContainer(Requests.References(document, request.TextDocument.Uri, request.Position, request.Context.IncludeDeclaration))
                : null);

        protected override ReferenceRegistrationOptions CreateRegistrationOptions(ReferenceCapability capability, ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForLanguage(_workspace.Language.Id),
        };
    }
}
