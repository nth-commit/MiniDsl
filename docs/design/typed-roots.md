# Typed roots: a root value picks the production and the result type

Status: built. `GeneratedCompilerRootAttribute` in SharedTypes, `RootsHold` in ParserGenerator,
`RootMembers` in Emitter; tests in `RootsTests`. Where it differs from the draft below:

- The overload for an `AnyRoot` is `CompileAny`. As `Compile`, it was ambiguous with
  `Compile<T>(text, Root<T>, …)`, because each root type converts to `AnyRoot`.
- `RootOf` is `RootFor`, because the compiler already has a private `RootOf(node)`.
- The tree-only `Compile(text, start)` and `Compile(text, fileName)` stay. They give the tree, with
  no result type to pair.
- A root named twice is PG032.
- Later, file names left MiniDsl. `Extension`, PG029, PG031, `ExtensionOf`, `StartOf`, `Extensions`,
  `RootFor` and every compile by a file name are gone. A language server host maps each `AnyRoot`
  to its ending, and `GeneratedLanguage.Create` picks the root by a document's name. The sections
  below that mention them describe the draft.
- Later, the parser took the word too: its `Starts` is `Roots`, and its `Start` enum is `Root`. Its
  list is `AllRoots`, because the compiler has `Roots`, and code can have a `using static` of both.

## Problem

A grammar with several whole-input productions lists them in `Starts`. The parser gets a `Start`
enum, and the compiler gets `Compile<T>(text, start, …)`. `T` and `start` are independent, so a
wrong pair compiles and fails only when it runs:

```csharp
AutomationCompiler.Compile<CompiledQuery>(yaml, Start.WorkflowDoc, input);   // builds, fails at run time
```

The class also writes `ExtensionOf(Start)`. That switch needs `#pragma warning disable CS8524`,
because a switch over an enum warns about values outside its names.

The request came from the api port (`minidsl-request-typed-starts.md` in the side-session notes). It
removes five `<T>` arguments and the pragma there.

## The word

"Start" comes from grammar theory: the start symbol. The caller of a compiler has a kind of input,
such as a query file, and wants its compiled result. This draft uses **root**: the production a
whole input is read as. The word fits a YAML document and a one-line expression alike, and the
parser already calls its tree's top node the root.

## Proposal

### One attribute per root, on the compiler class

```csharp
[GeneratedCompiler(typeof(AutomationParser), Binds = typeof(BoundNode), Context = typeof(Graph), BindingUnits = ...)]
[GeneratedCompilerRoot("QueryDoc", typeof(CompiledQuery), Extension = ".query.yaml")]
[GeneratedCompilerRoot("ReportDoc", typeof(CompiledReport), Extension = ".report.yaml")]
[GeneratedCompilerRoot("WorkflowDoc", typeof(CompiledWorkflow), Extension = ".workflow.yaml")]
public static partial class AutomationCompiler;
```

- The first argument names a production. It must be a binding unit (PG016 today), because its
  bound value is the result.
- The second argument is the result type. `Process` for that production must bind a value of that
  type. The binder checks this when it runs, as `Compile<T>` does today.
- `Extension` is optional. It replaces `ExtensionOf`, so the class writes no switch and the CS8524
  pragma goes.

`Starts` stays on `[GeneratedParser]` as the list of productions the parser reads whole. The parser
stays usable without a compiler, and `Parse(text, problems, start)` doesn't change. A `[GeneratedCompilerRoot]` for a
production that isn't in `Starts` is an error, and so is a start with no `[GeneratedCompilerRoot]`.

### Generated: a type and a value for each root

```csharp
public static partial class AutomationCompiler
{
    /// <summary>A root whose compiled result is a T. Only the generated roots exist.</summary>
    public abstract class Root<T>
        where T : notnull
    {
        private protected Root(AutomationParser.Start start) => Start = start;

        internal AutomationParser.Start Start { get; }
    }

    public sealed class QueryDocRoot : Root<CompiledQuery>
    {
        internal QueryDocRoot() : base(AutomationParser.Start.QueryDoc) { }
    }

    public sealed class ReportDocRoot : Root<CompiledReport> { … }
    public sealed class WorkflowDocRoot : Root<CompiledWorkflow> { … }

    public static class Roots
    {
        public static readonly QueryDocRoot QueryDoc = new();
        public static readonly ReportDocRoot ReportDoc = new();
        public static readonly WorkflowDocRoot WorkflowDoc = new();
    }

    public static Result<T> Compile<T>(string text, Root<T> root, …, bool sweep = false) where T : notnull;
}
```

`T` is inferred from the root, and a wrong pair is a build error:

```csharp
var query = AutomationCompiler.Compile(yaml, Roots.QueryDoc, input);   // Result<CompiledQuery>
```

- **One method.** Each root type carries its result type through `Root<T>`, so the compiler needs a
  single `Compile<T>` and no method per root.
- **No foreign roots.** `Root<T>`'s constructor is `private protected` and each root's is
  `internal`, so code outside the generated class can't make a root. `Roots` holds every instance
  there is.
- **No analyzer.** The C# compiler checks the pair. Nothing throws at run time for a wrong `T`.
- **Names.** A root type is the production's name plus `Root`, which keeps it apart from
  `QueryDocSyntax` and `Kind.QueryDoc`.
- **Two roots can share a result type.** The root value says which production to read, so
  `T` doesn't need to be unique.

### Run-time choice: AnyRoot and a union of results

A caller that picks the root from a file name doesn't know the root when writing the call. The
generator writes two unions:

```csharp
public union AnyRoot(QueryDocRoot, ReportDocRoot, WorkflowDocRoot);
public union AutomationResult(CompiledQuery, CompiledReport, CompiledWorkflow);

public static AnyRoot? RootOf(string fileName);
public static IReadOnlyList<string> Extensions { get; }
public static Result<AutomationResult> Compile(string text, AnyRoot root, …);
public static Result<AutomationResult> Compile(string text, string fileName, …);
```

A switch on either union is exhaustive:

```csharp
switch (AutomationCompiler.Compile(text, path, input).Value)
{
    case CompiledQuery query: …
    case CompiledReport report: …
    case CompiledWorkflow workflow: …
}
```

- `RootOf` gives the root whose `Extension` a name ends with, the longest where several match.
- `Compile(text, fileName)` reports one problem at the start of the text for a name that matches no
  ending, as it does today.
- When two roots share a result type, the result union lists that type once.
- The result union's name is the compiler's name without `Compiler`, plus `Result`.

A class that still wants its own mapping can switch on `AnyRoot` with no discard arm and no pragma.

### What goes

- From the compiler: `Compile<T>(text, start, …)`, `Compile(text, start)` and
  `Compile<T>(text, fileName, …)`. `Compile<T>(text, root, …)` and `Compile(text, fileName, …)`
  replace them.
- The `ExtensionOf` partial and its pragma, and `StartOf`, which `RootOf` replaces.
- The parser keeps `Start`. It is no longer part of the compiler's public API.

A grammar with one root and no `[GeneratedCompilerRoot]` keeps today's `Compile<T>(text, …)`, with `T` checked when
it runs.

## Diagnostics

| Code | When |
| --- | --- |
| PG016 (exists) | A `[GeneratedCompilerRoot]` production isn't a binding unit. |
| PG027 | `[GeneratedCompilerRoot]` names a production that isn't in the parser's `Starts`. |
| PG028 | A start has no `[GeneratedCompilerRoot]`. |
| PG029 | Two `[GeneratedCompilerRoot]`s have the same `Extension`. |
| PG031 | Some roots have an `Extension` and some don't. |
| PG032 | A production has two `[GeneratedCompilerRoot]`s. |
| PG030 | `[GeneratedCompilerRoot]` on a compiler without `Binds`, which has no bound results. |

## Effect in the api

```csharp
// Before
AutomationCompiler.Compile<CompiledQuery>(yaml, AutomationParser.Start.QueryDoc, input);

// After
AutomationCompiler.Compile(yaml, Roots.QueryDoc, input);
```

Five calls lose their `<T>`, and `AutomationParser.cs` loses `ExtensionOf` and its pragma.

## Open questions

1. Should the parser read the roots from the compiler, so `Starts` goes away entirely? That needs a
   lookup across classes that the generator doesn't do today.
2. Does a generated union need MiniDsl's polyfill on older language versions, as the JSON Schema
   generator's `IUnion` does? If unions aren't available, `AnyRoot` can be an abstract class over
   the root types. The typing stays, but the C# compiler then doesn't check a switch on it for
   exhaustiveness.
3. Should `Root<T>` and the roots be nested in the compiler, as here, or sit beside it in the
   namespace?
