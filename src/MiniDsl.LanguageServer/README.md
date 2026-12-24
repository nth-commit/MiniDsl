# MiniDsl.LanguageServer

A prototype Language Server Protocol server for any language MiniDsl compiles. It speaks LSP over stdio with [OmniSharp's library](https://github.com/OmniSharp/csharp-language-server-protocol). On each change it compiles the whole document with the language's generated `Compile<T>(text, …, sweep: true)`, which takes about a millisecond for a 300-line `.nosfy` file. There is no incremental parsing.

## Use

The server is [MiniDsl.LanguageServer on NuGet](https://www.nuget.org/packages/MiniDsl.LanguageServer). A language host references it, and is a console app that gives the server its grammar class and a call to `Compile<T>`:

```csharp
var calc = GeneratedLanguage.Create(typeof(CalcGrammar), "calc", text => CalcGrammar.Compile<BoundProgram>(text, sweep: true));
await DslServer.RunOverStdioAsync(calc);
```

A compiler with `[GeneratedCompilerRoot]`s needs no call. With one root, every document is that root:

```csharp
var queries = GeneratedLanguage.Create(typeof(QueryCompiler), "query", input);
```

With more than one, the host gives each root's file-name ending, by a switch over the compiler's `AnyRoot`. The server compiles and completes each document as the root whose ending its name has, case aside, the longest where more than one does:

```csharp
var automation = GeneratedLanguage.Create(typeof(AutomationCompiler), "automation", (AutomationCompiler.AnyRoot root) => root switch
{
    AutomationCompiler.QueryDocRoot => ".query.yaml",
    AutomationCompiler.ReportDocRoot => ".report.yaml",
    _ => "",
}, input);
```

A file name with no root's ending is one problem at the start of the text, such as `data.yaml isn't a file this server reads: its name must end in .query.yaml or .report.yaml`. Leave `input` out for a compiler without an Input.

[samples/Calc.LanguageServer](../../samples/Calc.LanguageServer) runs Calc. Nosfy's host is `src/Nosfy.LanguageServer` in the Nosfy repository. A host can set the optional hooks of `DslLanguage` with `with`: the kind of each symbol, the semantic token of a keyword or a named terminal from the nodes around it, completions for a named terminal, such as the variables a `Name` can be, a slower check of the document, and a run.

`MessageServer` is the same server for a transport that carries whole JSON-RPC messages, such as a page's `postMessage` to a Web Worker. A host passes it each message as a string, with `Receive`, and gives it a callback that sends each of the server's. It answers the same requests with the same code as the stdio server, and needs no threads of its own, so it runs in .NET on WebAssembly. [MiniDsl.Playground](../MiniDsl.Playground) runs it in a browser's Web Worker, behind a Monaco editor.

[tools/MiniDsl.LspProbe](../../tools/MiniDsl.LspProbe) is an LSP client for the command line. It starts a server, opens a file, and prints what the server gives:

```bash
dotnet run --project tools/MiniDsl.LspProbe -- samples/Calc.LanguageServer/examples/broken.calc calc --complete 7:7 --definition 3:11 -- dotnet samples/Calc.LanguageServer/bin/Debug/net10.0/Calc.LanguageServer.dll
```

`--wait SECONDS` prints the last diagnostics the server published in that time, for a server with a slower check. `--run` runs the file, for a server whose language has a run.

## What it does

- **Diagnostics.** Each `Problem` is a diagnostic. Its `Span` becomes an LSP range: lines end at `\n`, `\r\n` or `\r`, and a character counts UTF-16 code units, as LSP and .NET strings both do. An error is an Error and a warning a Warning, the `Stage` is in the source (`calc syntax`), and the `Code` is the diagnostic's code.
- **Slower checks.** A host can set `Check` for problems that take longer to find than a compile, such as errors in code the language embeds. The server runs it once the text has gone unchanged for `CheckDelay` (300 ms), off the request path, and publishes its problems after the compile's. A change cancels a check that is running. Until the next check finishes, the last check's problems move with the text: the server finds the changed region between the old and new text, keeps problems before it, moves those after it, and drops those inside it. A check gets the document's path and text and a `DslClient`. `DslClient.Supports(name)` says whether the client set `name` in the experimental capabilities it sent with `initialize`, and `RequestAsync<T>` sends the client a request. A check can then ask a client that says it answers for something the server can't get itself.
- **Runs.** A host can set `Run`, which runs a document and gives its output as text, and whether it succeeded. Calc's prints what each `print` prints, or, for a program with problems, the problems. A client asks with `minidsl/run`, whose params hold the `textDocument`, and gets `{ output, succeeded }`. The server says it answers with `run: true` in the `experimental` capabilities of its `initialize` result. A run gets the document's path and text and a `DslClient`, as a check does. It also gets `OtherFiles`: the files in other languages that the client has open on the server, such as code that a run builds with the document. The server keeps them without compiling them, and publishes nothing for them. An editor's client opens only the language's documents on the server, so a run there gets none. The playground opens an example's companion files.
- **Document symbols.** A symbol for each node of a production that `[GeneratedCompiler]`'s `Sections` names, nested as the nodes are: the file, selectors and rules in Nosfy, the program and statements in Calc. A symbol's name is its first line, and its selection is its first named terminal, such as the Name in `let x = 1`.
- **Semantic tokens.** A keyword is a keyword and punctuation an operator, unless the host classifies the keyword from the nodes around it. A named terminal is what the host says, or else a number, a string or a variable by its terminal's name. The host's `Classify` gets both, and tells them apart by the token's kind: a keyword's is `Keyword`. The legend lists every standard token type and modifier, so a host can give any of them. A token over several lines gives one token for each line.
- **Completion.** The server cuts the text at the start of the word being typed and puts a word there. It asks the generated `ExpectedAt(text, offset)` what the parser tests at that word. A quoted literal is a keyword or punctuation to insert. A named terminal goes to the host. The word keeps the line's indentation for a lexer that drops blank lines, such as Nosfy's.
- **Go to definition and find references.** A processor that reads a node with `binding.Read<T>(node, span)` records that the name at `span` refers to the node. The server goes from a name to its node's first named terminal, and from a node or a name to every name that refers to the node.

The server reads each grammar class's types by reflection (`GeneratedLanguage`). They share their shape but no interface: each `[GeneratedCompiler]` class has its own `Node`, `Token`, `Problem` and `Compilation`. `Sections` comes from the attribute, which each assembly holds as an internal class.

## What the generator would need to change

The prototype adds two things to the generator. The rest is what a language server would want next.

### Completion (item 4)

The prototype's change: `Parser.At` records each terminal it tests at a watched token, outside misplaced-line attempts, until a line fails there. `ExpectedAt(tokens, index)` reads the watched token as an `Error` token, so no option matches and every choice tests all of its options. `ExpectedAt(text, offset)` lexes the text and skips layout tokens to find the watched token. The cost when nothing is watched is one comparison per test.

Still missing:

- **The place with each terminal.** `ExpectedAt` gives `Name`, not where the Name stands. Calc offers variables after `let`, where a new name goes. Nosfy offers selectors after `rule`, where a rule ID goes. A choice tests its options' first terminals with `At`, before `Expect` gives a `Position`. The emitter knows the position of each option's first item, so `At` could take it, and `ExpectedAt` could give `(Position, Terminal)` pairs. A host would then complete names by place.
- **Keywords in sequence.** `'site' 'type'` completes as `site`, then `type`. The lookahead analysis knows the sequences an option starts with, and could offer them whole.
- **A cursor token.** An editor needs a token at the cursor. The server types a word there, so a lexer that drops a blank line keeps the line's indentation. A generated lexer (see the root README's Future section) could put a cursor token in itself.
- **A broken line before the cursor.** When the line fails before the watched token, recovery skips the line and nothing is expected. Recovery that resynchronizes inside the line would keep completion working after a typo.

### Go to definition (item 5)

The prototype's change: `Binding.Read<T>(node, span)` records a `Reference(span, node)`, and `Compilation<T>.References` holds them. Calc's `Variable` and Nosfy's `SelectorBinder.Refer` pass the name's span.

Still missing:

- **A reference without a read.** Nosfy can't read a selector that is binding, because that read is a cycle. The name that closes the loop is still a reference, but `Read` can't record it. A `binding.Refer(node, span)` would record a reference and bind nothing. A processor that only checks that a name exists would use it too.
- **The declaration's span.** A reference's target is a node, and the server guesses its name as the node's first named terminal. That guess holds for a let, a selector and a rule. A `Sections` entry could name the item that names the node, such as `"Rule:Identifier"`. Rename would follow from that span and the references.
- **Names that resolve to nothing.** A name that resolves to no node is an error message with no record. If binding recorded it as an unresolved reference, a code action could offer to declare it.
- **Problems with their syntax error.** `Compile` turns each parser `Diagnostic` into a `Problem` and drops its `At` and `Expected`. A code action could use them.
- **An interface for the generated types.** The server reads `Node`, `Token`, `Problem`, `Reference` and the `Sections` attribute by reflection. The generator could write a BCL-only view of the tree and the problems, such as a method that gives each node's kind, span and children as strings and numbers. A server could then use the generated class without reflection.
