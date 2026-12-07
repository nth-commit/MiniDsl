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
    /// <summary>
    /// What the server does when a document opens, changes or closes, whatever carries the
    /// messages: it compiles the text, publishes its problems, and starts the language's check. A
    /// file in another language it only keeps, for runs.
    /// </summary>
    internal sealed class DocumentSync
    {
        private readonly Action<PublishDiagnosticsParams> _publish;
        private readonly DslClient _client;

        public DocumentSync(Workspace workspace, DslClient client, Action<PublishDiagnosticsParams> publish)
        {
            Workspace = workspace;
            _client = client;
            _publish = publish;
        }

        public Workspace Workspace { get; }

        /// <summary>Opens a document of the language, as <see cref="Update"/> does, or keeps a file in another language.</summary>
        public void Open(DocumentUri uri, string languageId, int? version, string text)
        {
            if (languageId == Workspace.Language.Id)
            {
                Update(uri, version, text);
            }
            else
            {
                Workspace.OpenOther(uri, languageId, text);
            }
        }

        /// <summary>The open document's new text: <see cref="Update"/> for a document of the language.</summary>
        public void Change(DocumentUri uri, int? version, string text)
        {
            if (!Workspace.ChangeOther(uri, text))
            {
                Update(uri, version, text);
            }
        }

        /// <summary>Compiles the new text and publishes its problems, then starts a check of it when the language has one.</summary>
        private void Update(DocumentUri uri, int? version, string text)
        {
            var (document, check) = Workspace.Update(uri, text);
            Publish(uri, version, document);
            if (Workspace.Language.Check is { } run)
            {
                _ = Task.Run(() => CheckAsync(uri, version, document, run, check));
            }
        }

        public void Close(DocumentUri uri)
        {
            if (Workspace.Close(uri))
            {
                _publish(new PublishDiagnosticsParams { Uri = uri, Diagnostics = new Container<Diagnostic>() });
            }
        }

        private async Task CheckAsync(DocumentUri uri, int? version, Document document, Func<CheckRequest, CancellationToken, Task<ImmutableArray<TextProblem>>> run, CancellationToken check)
        {
            ImmutableArray<TextProblem> problems;
            try
            {
                await Task.Delay(Workspace.Language.CheckDelay, check).ConfigureAwait(false);
                problems = await run(new CheckRequest(uri.GetFileSystemPath(), document.Text, _client), check).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (check.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                problems = ImmutableArray.Create(new TextProblem("Check", new TextSpan(0, 0), $"The {Workspace.Language.Id} check failed: {exception.GetBaseException().Message}", true, null));
            }

            if (!check.IsCancellationRequested && Workspace.Checked(uri, document, problems))
            {
                Publish(uri, version, document);
            }
        }

        /// <summary>The compile's problems, then the latest check's.</summary>
        private void Publish(DocumentUri uri, int? version, Document document) =>
            _publish(new PublishDiagnosticsParams
            {
                Uri = uri,
                Version = version,
                Diagnostics = new Container<Diagnostic>(Diagnostics.Of(document).Concat(Workspace.CheckedProblems(uri).Select(p => Diagnostics.Of(document, p)))),
            });
    }
}
