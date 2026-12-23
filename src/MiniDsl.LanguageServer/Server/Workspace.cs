using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;

namespace MiniDsl.LanguageServer.Server
{
    /// <summary>
    /// The open documents, each compiled from its latest text, with the problems of each one's
    /// latest check (<see cref="DslLanguage.Check"/>), moved to the latest text. It also keeps the
    /// open files in other languages, uncompiled, for runs (<see cref="RunRequest.OtherFiles"/>).
    /// </summary>
    public sealed class Workspace
    {
        private readonly object _lock = new();
        private readonly Dictionary<DocumentUri, Entry> _entries = new();
        private readonly Dictionary<DocumentUri, OpenFile> _others = new();

        public Workspace(DslLanguage language) => Language = language;

        public DslLanguage Language { get; }

        /// <summary>
        /// Compiles the document's new text. The last check's problems move with the change, and
        /// those in the changed text drop. A check that is running is cancelled.
        /// </summary>
        /// <returns>The document, and a token that a check of this text should stop on.</returns>
        public (Document Document, CancellationToken Check) Update(DocumentUri uri, string text)
        {
            var document = Document.Compile(Language, text, uri.Path);
            lock (_lock)
            {
                var problems = ImmutableArray<TextProblem>.Empty;
                if (_entries.TryGetValue(uri, out var previous))
                {
                    previous.Check.Cancel();
                    var change = TextChange.Between(previous.Document.Text, text);
                    problems = previous.Checked
                        .Select(p => change.Map(p.Span) is { } span ? p with { Span = span } : null)
                        .OfType<TextProblem>()
                        .ToImmutableArray();
                }

                var entry = new Entry(document, problems, new CancellationTokenSource());
                _entries[uri] = entry;
                return (document, entry.Check.Token);
            }
        }

        /// <summary>Keeps a check's problems, if the document is still the one checked.</summary>
        /// <returns>Whether it was.</returns>
        public bool Checked(DocumentUri uri, Document document, ImmutableArray<TextProblem> problems)
        {
            lock (_lock)
            {
                if (!_entries.TryGetValue(uri, out var entry) || entry.Document != document)
                {
                    return false;
                }

                _entries[uri] = entry with { Checked = problems };
                return true;
            }
        }

        public Document? Get(DocumentUri uri)
        {
            lock (_lock)
            {
                return _entries.TryGetValue(uri, out var entry) ? entry.Document : null;
            }
        }

        /// <summary>The problems of the document's latest check, placed in its latest text.</summary>
        public ImmutableArray<TextProblem> CheckedProblems(DocumentUri uri)
        {
            lock (_lock)
            {
                return _entries.TryGetValue(uri, out var entry) ? entry.Checked : ImmutableArray<TextProblem>.Empty;
            }
        }

        /// <summary>Keeps a file in another language that opened.</summary>
        public void OpenOther(DocumentUri uri, string languageId, string text)
        {
            lock (_lock)
            {
                _others[uri] = new OpenFile(uri.GetFileSystemPath(), languageId, text);
            }
        }

        /// <summary>Keeps the new text of a file in another language.</summary>
        /// <returns>Whether the file is one, open.</returns>
        public bool ChangeOther(DocumentUri uri, string text)
        {
            lock (_lock)
            {
                if (!_others.TryGetValue(uri, out var file))
                {
                    return false;
                }

                _others[uri] = file with { Text = text };
                return true;
            }
        }

        /// <summary>The open files in other languages, in order of their paths.</summary>
        public ImmutableArray<OpenFile> OtherFiles()
        {
            lock (_lock)
            {
                return _others.Values.OrderBy(f => f.Path, System.StringComparer.Ordinal).ToImmutableArray();
            }
        }

        /// <returns>Whether it was a document of the language.</returns>
        public bool Close(DocumentUri uri)
        {
            lock (_lock)
            {
                _others.Remove(uri);
                if (_entries.Remove(uri, out var entry))
                {
                    entry.Check.Cancel();
                    return true;
                }

                return false;
            }
        }

        private sealed record Entry(Document Document, ImmutableArray<TextProblem> Checked, CancellationTokenSource Check);
    }
}
