using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Server;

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
            var workspace = new Workspace(language);
            var serializer = new LspSerializer().JsonSerializer;
            // The server, once it has started: a run may send it requests for the client.
            ILanguageServerFacade? started = null;
            var server = await OmniSharp.Extensions.LanguageServer.Server.LanguageServer.From(
                options => options
                    .WithInput(input)
                    .WithOutput(output)
                    .WithServices(services => services.AddSingleton(workspace))
                    .OnInitialized((languageServer, _, result, _) =>
                    {
                        started = languageServer;
                        if (language.Run != null)
                        {
                            result.Capabilities.Experimental[Requests.RunCapability] = true;
                        }

                        return Task.CompletedTask;
                    })
                    .OnJsonRequest(Requests.RunMethod, async (parameters, token) =>
                    {
                        var document = parameters.ToObject<RunParams>(serializer) ?? throw new ArgumentException("The request has no params");
                        var client = new DslClient(started ?? throw new InvalidOperationException("The server hasn't started"));
                        var result = await Requests.RunAsync(workspace, document.TextDocument.Uri, client, token).ConfigureAwait(false);
                        return result == null ? JValue.CreateNull() : JToken.FromObject(result, serializer);
                    })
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
