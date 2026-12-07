# MiniDsl.Playground

A playground for one MiniDsl language: a static site with a Monaco editor, an outline, a problems list and a log of the LSP traffic. For a language with a run (`DslLanguage.Run`), it has a Run button, also Ctrl+Enter or Cmd+Enter, and an output panel. The language's server runs in the browser, in .NET on WebAssembly, so the site needs no server of its own. GitHub Pages can host it.

## Host a playground

A language's playground is a WebAssembly app that names the language. It needs no code: the build writes its `Main`. [samples/Calc.Playground](../../samples/Calc.Playground) is Calc's:

```xml
<Project Sdk="Microsoft.NET.Sdk.WebAssembly">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <PlaygroundLanguage>calc</PlaygroundLanguage>
    <PlaygroundName>Calc</PlaygroundName>
    <PlaygroundCreate>Calc.LanguageServer.CalcLanguage.Create</PlaygroundCreate>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="../Calc.LanguageServer/Calc.LanguageServer.csproj" />
    <PlaygroundExample Include="../Calc.LanguageServer/examples/tour.calc" />
    <PlaygroundExample Include="../Calc.LanguageServer/examples/broken.calc" />
  </ItemGroup>

  <Import Project="../../src/MiniDsl.Playground/build/MiniDsl.Playground.targets" />

</Project>
```

- `PlaygroundLanguage` is the LSP language ID. It is required.
- `PlaygroundCreate` is a static method that makes the language's `DslLanguage`. The build writes a `Main` that hands it to `PlaygroundHost.Use`. An app that leaves it out writes that `Main` itself.
- `PlaygroundFileExtension` is the extension of the language's files: `.` and the ID by default.
- `PlaygroundName` is the language's name on the page: the ID by default.
- `PlaygroundTitle` is the page's title: the name and "playground" by default.
- `PlaygroundExample` items are the example files, listed on the page in their order. The first opens when the page loads, unless the address names another, as in `#broken.calc`.
- `PlaygroundCompanion` items are files in other languages that go with an example, which their `Example` metadata names by its file name, as in `<PlaygroundCompanion Include="Architecture.cs" Example="Architecture.nosfy" />`. The page shows each in a tab of its own, and a run gets them (see Companions below).

`dotnet run` serves the playground. `dotnet publish -c Release` writes the site to `bin/Release/net10.0/publish/wwwroot`, ready to copy to any static host. It holds a `.nojekyll` file, which keeps GitHub Pages from dropping the `_framework` folder. Calc's site is 23 MB, or 4 MB with Brotli.

## From a package

The playground is [MiniDsl.Playground on NuGet](https://www.nuget.org/packages/MiniDsl.Playground). A playground references the package in place of the `Import`. The package depends on MiniDsl.LanguageServer, so it brings the server too:

```xml
<PackageReference Include="MiniDsl.Playground" Version="1.0.0-beta.*" />
```

NuGet imports the package's `build/MiniDsl.Playground.props` before the app's own properties, and `build/MiniDsl.Playground.targets` after them. In a checkout, the app imports the targets, which import the props and add a project reference to MiniDsl.Playground.

## How it works

- **The library.** MiniDsl.Playground is a Razor class library, so its page files (`app.js`, `lsp.js`, `worker.js`, `style.css`) reach the app under `_content/MiniDsl.Playground/`, from a project reference or a package alike.
- **The build.** `build/MiniDsl.Playground.targets` writes the site's own files to a folder under `obj` and adds them as static web assets: `index.html` with the title in it and a hash of the page files in their URLs (`app.js?v=…`), so a browser loads them anew after a deploy that changes them, `playground.json` with the title, the language, the examples' names and their companions' names, each example as `examples/<name>.txt` and each companion beside it, and `.nojekyll`. `build/MiniDsl.Playground.props` sets the WebAssembly properties the server needs, which the app can change: only the framework and the packages marked trimmable trimmed, and the other libraries kept whole, since Newtonsoft, OmniSharp's models, Roslyn and `GeneratedLanguage` find members by reflection, and the framework's own exception messages kept.
- **The worker.** The page starts `worker.js` as a module worker. The worker starts .NET, runs `Main`, which names the language, and calls `PlaygroundHost.Start`. That makes a `MessageServer` (see [MiniDsl.LanguageServer](../MiniDsl.LanguageServer)). The page and the worker pass each LSP message as a string.
- **Companions.** Each example opens on the server as a document of its own name, `/playground/<name>`, so a language that reads the name sees the example's: Nosfy names a rule set's class after its file. An example's companions open with it, each with the LSP language ID that Monaco gives its extension, such as `csharp`. The server keeps them apart from the language's documents, and a run gets them as `RunRequest.OtherFiles`. The build writes each as `examples/<example>/<name>.txt`. Monaco only colors a companion's text; nothing checks it until a run.
- **Runs.** The page shows Run when the server's `initialize` result says `run` in its experimental capabilities. Run sends `minidsl/run` for the document and shows the output, in red when the run failed. The server has the latest text, since each change went before the request.
- **Packages.** The page tells the server, in its `initialize` capabilities, that it answers `nuget/download` and `nuget/versions`. A language whose check needs NuGet packages, such as Nosfy, asks the page for them, and the page downloads them from nuget.org, which lets any page read its API.

## `dotnet run`

`dotnet run` serves the app with WasmAppHost. That server reads its own list of the app's files, not the app's, so it serves each file by its extension, and answers 404 for an extension it has no type for. The build works around it in two ways. It serves each example as `.txt`. It leaves symbols (`.pdb` files) out of the runtime's boot list, since a Debug build's runtime stops when one fails to download. A published site has neither problem, on any static host.

A clean publish (`rm -rf bin obj`) is needed after a change to the trim settings: a publish can otherwise keep assemblies trimmed under the old ones.
