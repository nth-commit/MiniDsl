# MiniDsl.Playground

A page for trying MiniDsl's language servers in a browser editor. It runs [Monaco](https://microsoft.github.io/monaco-editor/), the editor in Visual Studio Code, with a small LSP client in `wwwroot/lsp.js`. The app starts one language server process for each page and relays LSP messages between a WebSocket and the server's stdin and stdout. The page and the server speak plain LSP, so what the page shows is what any editor would get.

## Run

```bash
dotnet run --project tools/MiniDsl.Playground
```

Open http://localhost:5288. The page loads Monaco from jsDelivr, so it needs a network connection.

Calc is always there. For Nosfy, build `src/Nosfy.LanguageServer` in a Nosfy checkout and pass the checkout's path:

```bash
dotnet run --project tools/MiniDsl.Playground -- --NosfyRoot=../AnalyzerPrototype
```

The app runs each server from its own build output with the dotnet that runs the app: `samples/Calc.LanguageServer/bin/<configuration>/net10.0` for Calc, `src/Nosfy.LanguageServer/bin/Debug/net10.0` in the Nosfy checkout for Nosfy. A language whose server isn't built shows as unavailable.

## What it shows

- **Diagnostics** as squiggles and in the Problems panel, with each problem's stage and code. Nosfy's server also publishes the C# errors in a file's code blocks and its package restore errors, about a second after typing stops.
- **Symbols** in the Outline panel and with Cmd+Shift+O. Click one to go to its name.
- **Semantic tokens** color the text. Monaco's own tokenizer only finds `//` comments.
- **Completion** with Ctrl+Space, or as you type a word.
- **Go to definition** with F12 or Cmd-click, and **find references** with Shift+F12.
- **LSP traffic** at the bottom: each message, with each request's round trip in milliseconds.

The Example list puts an example's text in the editor, and Reset puts it back. Both send the server a change. The language list starts a new server.

The app accepts a WebSocket only from a page on localhost, and listens only on localhost.
