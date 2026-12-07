using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MiniDsl.Playground;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var languages = Languages.From(app.Configuration);
foreach (var language in languages.Where(l => l.Unavailable is not null))
{
    app.Logger.LogWarning("{Name} is unavailable: {Reason}", language.Name, language.Unavailable);
}

app.UseWebSockets();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/languages", () => languages.Select(l => new
{
    l.Id,
    l.Name,
    l.Extension,
    l.Unavailable,
    Examples = l.Examples.Select(e => new { Name = Path.GetFileName(e), Text = File.Exists(e) ? File.ReadAllText(e) : "" }),
}));

app.Map("/lsp/{id}", async (HttpContext context, string id) =>
{
    var language = languages.FirstOrDefault(l => l.Id == id);
    if (!context.WebSockets.IsWebSocketRequest || language is not { Unavailable: null })
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    // A page on another site could reach this port too: only this app's own pages may start a server.
    if (!Bridge.IsLocalOrigin(context.Request.Headers.Origin))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await Bridge.RelayAsync(socket, language, app.Logger, context.RequestAborted);
});

app.Run();

namespace MiniDsl.Playground
{
    /// <summary>A language the page can edit: the server's assembly, run with dotnet, and example files.</summary>
    public sealed record Language(string Id, string Name, string Extension, string Server, ImmutableArray<string> Examples)
    {
        /// <summary>Why the server can't start, or null when it can.</summary>
        public string? Unavailable => File.Exists(Server) ? null : $"No server at {Server}. Build it first.";
    }

    public static class Languages
    {
        /// <summary>
        /// Calc, whose server this app builds, and Nosfy when `NosfyRoot` names a Nosfy checkout
        /// with a built `src/Nosfy.LanguageServer`.
        /// </summary>
        public static ImmutableArray<Language> From(IConfiguration configuration)
        {
            var examples = Path.Combine(AppContext.BaseDirectory, "examples");
            var calc = new Language(
                "calc",
                "Calc",
                ".calc",
                typeof(Languages).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CalcServer").Value!,
                ImmutableArray.Create(Path.Combine(examples, "broken.calc"), Path.Combine(examples, "tour.calc")));

            var root = configuration["NosfyRoot"];
            if (string.IsNullOrEmpty(root))
            {
                return ImmutableArray.Create(calc);
            }

            root = Path.GetFullPath(root);
            var nosfy = new Language(
                "nosfy",
                "Nosfy",
                ".nosfy",
                Path.Combine(root, "src", "Nosfy.LanguageServer", "bin", "Debug", "net10.0", "Nosfy.LanguageServer.dll"),
                ImmutableArray.Create(
                    Path.Combine(root, "src", "Nosfy.LanguageServer", "examples", "broken.nosfy"),
                    Path.Combine(root, "samples", "Style.nosfy"),
                    Path.Combine(root, "samples", "Architecture.nosfy")));
            return ImmutableArray.Create(calc, nosfy);
        }
    }
}
