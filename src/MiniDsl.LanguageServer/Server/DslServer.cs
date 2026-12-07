using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace MiniDsl.LanguageServer.Server
{
    /// <summary>Runs the language server for a language until the client asks it to exit.</summary>
    public static class DslServer
    {
        /// <summary>Speaks LSP over the process's standard input and output.</summary>
        public static Task RunOverStdioAsync(DslLanguage language, CancellationToken cancellationToken = default) =>
            RunAsync(language, Console.OpenStandardInput(), Console.OpenStandardOutput(), cancellationToken);

        public static async Task RunAsync(DslLanguage language, Stream input, Stream output, CancellationToken cancellationToken = default)
        {
            var server = await OmniSharp.Extensions.LanguageServer.Server.LanguageServer.From(
                options => options
                    .WithInput(input)
                    .WithOutput(output)
                    .WithServices(services => services.AddSingleton(new Workspace(language)))
                    .WithHandler<TextSync>()
                    .WithHandler<Symbols>()
                    .WithHandler<Tokens>()
                    .WithHandler<Completion>()
                    .WithHandler<Definition>()
                    .WithHandler<References>(),
                cancellationToken).ConfigureAwait(false);
            await server.WaitForExit.ConfigureAwait(false);
        }
    }
}
