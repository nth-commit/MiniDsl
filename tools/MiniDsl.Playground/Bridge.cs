using System;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace MiniDsl.Playground
{
    /// <summary>
    /// Relays LSP between a WebSocket and a language server process. A WebSocket message is one
    /// JSON-RPC message. On the server's stdin and stdout each message has a Content-Length header.
    /// </summary>
    public static class Bridge
    {
        public static bool IsLocalOrigin(StringValues origin) =>
            Uri.TryCreate(origin.ToString(), UriKind.Absolute, out var uri) && (uri.IsLoopback || uri.Host == "localhost");

        public static async Task RelayAsync(WebSocket socket, Language language, ILogger log, CancellationToken aborted)
        {
            var start = new ProcessStartInfo(Dotnet())
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(language.Server);

            using var process = Process.Start(start) ?? throw new InvalidOperationException($"Can't start {language.Server}");
            log.LogInformation("Started the {Name} server, process {Id}", language.Name, process.Id);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(aborted);

            var stderr = DrainAsync(process.StandardError, language, log);
            var toPage = ToPageAsync(process.StandardOutput.BaseStream, socket, stop.Token);
            var toServer = ToServerAsync(socket, process.StandardInput.BaseStream, stop.Token);

            await Task.WhenAny(toPage, toServer);
            stop.Cancel();
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            if (socket.State == WebSocketState.Open)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "The server stopped", CancellationToken.None);
            }

            await Task.WhenAll(Quietly(toPage), Quietly(toServer), Quietly(stderr));
            log.LogInformation("Stopped the {Name} server, process {Id}", language.Name, process.Id);
        }

        /// <summary>Each message the server writes, as one text message to the page.</summary>
        private static async Task ToPageAsync(Stream stdout, WebSocket socket, CancellationToken stop)
        {
            while (await ReadMessageAsync(stdout, stop) is { } body)
            {
                await socket.SendAsync(body, WebSocketMessageType.Text, endOfMessage: true, stop);
            }
        }

        /// <summary>Each message the page sends, with a Content-Length header, to the server.</summary>
        private static async Task ToServerAsync(WebSocket socket, Stream stdin, CancellationToken stop)
        {
            var buffer = new byte[64 * 1024];
            using var message = new MemoryStream();
            while (socket.State == WebSocketState.Open)
            {
                message.SetLength(0);
                WebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(buffer, stop);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    message.Write(buffer, 0, received.Count);
                }
                while (!received.EndOfMessage);

                var header = Encoding.ASCII.GetBytes($"Content-Length: {message.Length}\r\n\r\n");
                await stdin.WriteAsync(header, stop);
                await stdin.WriteAsync(message.GetBuffer().AsMemory(0, (int)message.Length), stop);
                await stdin.FlushAsync(stop);
            }
        }

        /// <summary>Reads the headers up to a blank line, then as many bytes as Content-Length says; null at the end of the stream.</summary>
        private static async Task<byte[]?> ReadMessageAsync(Stream stream, CancellationToken stop)
        {
            var length = -1;
            while (true)
            {
                var line = await ReadLineAsync(stream, stop);
                if (line is null)
                {
                    return null;
                }

                if (line.Length == 0)
                {
                    break;
                }

                const string name = "Content-Length:";
                if (line.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                {
                    length = int.Parse(line.AsSpan(name.Length).Trim());
                }
            }

            if (length < 0)
            {
                throw new InvalidDataException("A message from the server has no Content-Length.");
            }

            var body = new byte[length];
            await stream.ReadExactlyAsync(body, stop);
            return body;
        }

        /// <summary>A header line without its \r\n. Headers are short, so this reads a byte at a time.</summary>
        private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken stop)
        {
            var line = new StringBuilder();
            var one = new byte[1];
            while (true)
            {
                if (await stream.ReadAsync(one, stop) == 0)
                {
                    return null;
                }

                if (one[0] == '\n')
                {
                    return line.ToString().TrimEnd('\r');
                }

                line.Append((char)one[0]);
            }
        }

        private static async Task DrainAsync(StreamReader stderr, Language language, ILogger log)
        {
            while (await stderr.ReadLineAsync() is { } line)
            {
                log.LogInformation("{Name} server: {Line}", language.Name, line);
            }
        }

        private static async Task Quietly(Task task)
        {
            try
            {
                await task;
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or WebSocketException or ObjectDisposedException)
            {
            }
        }

        /// <summary>The dotnet that runs this app, so the server runs on the same runtime.</summary>
        private static string Dotnet()
        {
            var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            if (Path.GetFileName(Environment.ProcessPath) == name)
            {
                return Environment.ProcessPath!;
            }

            // The runtime lives in <root>/shared/Microsoft.NETCore.App/<version>/.
            var runtime = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
            var root = runtime.Parent?.Parent?.Parent?.FullName;
            var dotnet = root is null ? null : Path.Combine(root, name);
            return dotnet is not null && File.Exists(dotnet) ? dotnet : name;
        }
    }
}
