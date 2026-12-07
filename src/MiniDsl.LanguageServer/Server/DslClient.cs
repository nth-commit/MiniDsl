using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;

namespace MiniDsl.LanguageServer.Server
{
    /// <summary>
    /// The editor the server talks to, for a language's check: what the client said it can do, and
    /// a way to ask it something. A request outside LSP needs a client that says it answers it, in
    /// the experimental capabilities it sends with <c>initialize</c>.
    /// </summary>
    public sealed class DslClient
    {
        private readonly Func<JObject?> _experimental;
        private readonly Func<string, object, CancellationToken, Task<JToken?>>? _send;

        /// <param name="experimental">The client's <c>capabilities.experimental</c>, once it has sent them.</param>
        /// <param name="send">Sends the client a request and gives its result.</param>
        internal DslClient(Func<JObject?> experimental, Func<string, object, CancellationToken, Task<JToken?>>? send)
        {
            _experimental = experimental;
            _send = send;
        }

        /// <summary>The client of an OmniSharp server.</summary>
        internal DslClient(ILanguageServerFacade server)
            : this(
                () => server.ClientSettings?.Capabilities?.Experimental is { } experimental ? JObject.FromObject(experimental) : null,
                (method, parameters, cancellationToken) => server.SendRequest(method, parameters).Returning<JToken?>(cancellationToken))
        {
        }

        /// <summary>A client that supports nothing beyond LSP and is never asked, for a check run outside a server.</summary>
        public static DslClient None { get; } = new(() => null, null);

        /// <summary>Whether the client's <c>capabilities.experimental</c> has <paramref name="capability"/> set to anything but false or null.</summary>
        public bool Supports(string capability) =>
            _experimental() is { } experimental
            && experimental.TryGetValue(capability, out var value)
            && value.Type is not (JTokenType.Null or JTokenType.Undefined)
            && !(value.Type == JTokenType.Boolean && !value.Value<bool>());

        /// <summary>Sends the client a request and gives its result, read as <typeparamref name="T"/>.</summary>
        public async Task<T> RequestAsync<T>(string method, object parameters, CancellationToken cancellationToken)
        {
            if (_send is not { } send)
            {
                throw new InvalidOperationException($"No client to send {method} to");
            }

            var result = await send(method, parameters, cancellationToken).ConfigureAwait(false);
            return result is null or { Type: JTokenType.Null } ? default! : result.ToObject<T>()!;
        }
    }
}
