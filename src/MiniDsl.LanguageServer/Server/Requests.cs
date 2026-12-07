using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniDsl.LanguageServer.Features;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Server
{
    /// <summary>The answer to each request the server handles, for a document, whatever carries the messages.</summary>
    internal static class Requests
    {
        /// <summary>The request that runs a document (<see cref="DslLanguage.Run"/>): params <see cref="RunParams"/>, result <see cref="RunResult"/>.</summary>
        public const string RunMethod = "minidsl/run";

        /// <summary>The experimental capability that says the server answers <see cref="RunMethod"/>.</summary>
        public const string RunCapability = "run";

        public static ImmutableArray<DocumentSymbol> Symbols(Document document) => Outline.Of(document);

        public static int[] Tokens(Document document) => Highlighting.Encode(Highlighting.Of(document));

        public static CompletionList Completion(Document document, Position position) =>
            new(Completions.At(document, document.Lines.OffsetOf(position)));

        public static Location? Definition(Document document, DocumentUri uri, Position position) =>
            Navigation.DefinitionAt(document.Analysis, document.Lines.OffsetOf(position)) is { } target
                ? new Location { Uri = uri, Range = document.Lines.RangeOf(Navigation.NameSpanOf(target)) }
                : null;

        public static ImmutableArray<Location> References(Document document, DocumentUri uri, Position position, bool includeDeclaration)
        {
            var (target, references) = Navigation.ReferencesAt(document.Analysis, document.Lines.OffsetOf(position));
            var spans = references.Select(r => r.Span);
            if (target != null && includeDeclaration)
            {
                spans = spans.Prepend(Navigation.NameSpanOf(target));
            }

            return spans.Select(span => new Location { Uri = uri, Range = document.Lines.RangeOf(span) }).ToImmutableArray();
        }

        /// <summary>The document's run; null when the language has no run or the document isn't open. A run that throws gives its message, as a failure.</summary>
        public static async Task<RunResult?> RunAsync(Workspace workspace, DocumentUri uri, DslClient client, CancellationToken cancellationToken)
        {
            if (workspace.Language.Run is not { } run || workspace.Get(uri) is not { } document)
            {
                return null;
            }

            try
            {
                return await run(new RunRequest(uri.GetFileSystemPath(), document.Text, client) { OtherFiles = workspace.OtherFiles() }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                return new RunResult($"The {workspace.Language.Id} run failed: {exception.GetBaseException().Message}", false);
            }
        }
    }

    /// <summary>The params of <see cref="Requests.RunMethod"/>: the document to run.</summary>
    internal sealed record RunParams(TextDocumentIdentifier TextDocument);
}
