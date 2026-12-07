using System.Collections.Concurrent;
using OmniSharp.Extensions.LanguageServer.Protocol;

namespace MiniDsl.LanguageServer.Server
{
    /// <summary>The open documents, each compiled from its latest text.</summary>
    public sealed class Workspace
    {
        private readonly ConcurrentDictionary<DocumentUri, Document> _documents = new();

        public Workspace(DslLanguage language) => Language = language;

        public DslLanguage Language { get; }

        public Document Update(DocumentUri uri, string text)
        {
            var document = Document.Compile(Language, text);
            _documents[uri] = document;
            return document;
        }

        public Document? Get(DocumentUri uri) => _documents.TryGetValue(uri, out var document) ? document : null;

        public void Close(DocumentUri uri) => _documents.TryRemove(uri, out _);
    }
}
