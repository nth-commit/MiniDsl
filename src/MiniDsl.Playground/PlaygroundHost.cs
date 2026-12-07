using System;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using MiniDsl.LanguageServer;
using MiniDsl.LanguageServer.Server;

namespace MiniDsl.Playground
{
    /// <summary>
    /// The language server in a playground's Web Worker. The playground's Main calls
    /// <see cref="Use"/> with its language; the build writes that Main from
    /// <c>PlaygroundCreate</c>. Then worker.js starts the server and passes it each message from the
    /// page, and the server's messages go back to the page.
    /// </summary>
    [SupportedOSPlatform("browser")]
    public static partial class PlaygroundHost
    {
        private static Func<DslLanguage>? _create;
        private static MessageServer? _server;

        /// <summary>Makes <paramref name="create"/> the language the worker's server runs.</summary>
        public static void Use(Func<DslLanguage> create) => _create = create;

        /// <summary>Starts the server; worker.js calls it once Main has run.</summary>
        [JSExport]
        public static void Start() =>
            _server = new MessageServer(
                (_create ?? throw new InvalidOperationException("No language: the playground's Main must call PlaygroundHost.Use"))(),
                Post);

        /// <summary>Handles one LSP message from the page.</summary>
        [JSExport]
        public static void Receive(string message) =>
            (_server ?? throw new InvalidOperationException("The server hasn't started")).Receive(message);

        [JSImport("post", "playground")]
        private static partial void Post(string message);
    }
}
