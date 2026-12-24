# MiniDsl

[![MiniDsl](https://img.shields.io/nuget/vpre/MiniDsl?label=MiniDsl)](https://www.nuget.org/packages/MiniDsl)
[![MiniDsl.LanguageServer](https://img.shields.io/nuget/vpre/MiniDsl.LanguageServer?label=MiniDsl.LanguageServer)](https://www.nuget.org/packages/MiniDsl.LanguageServer)
[![MiniDsl.Playground](https://img.shields.io/nuget/vpre/MiniDsl.Playground?label=MiniDsl.Playground)](https://www.nuget.org/packages/MiniDsl.Playground)
[![MiniDsl.Yaml](https://img.shields.io/nuget/vpre/MiniDsl.Yaml?label=MiniDsl.Yaml)](https://www.nuget.org/packages/MiniDsl.Yaml)

MiniDsl is a C# source generator for small languages. From a W3C EBNF grammar it writes a lexer, a predictive parser with a typed syntax tree, and a compiler that binds the tree.

- ⚙️ **Source generator:** MiniDsl runs in the compiler as a Roslyn source generator. The generated code depends only on the BCL, so there is no runtime package.
- 🩹 **Errors:** the parser recovers from syntax errors line by line, and a line with a syntax error gets no semantic errors that follow from it.
- 💡 **Language server:** MiniDsl.LanguageServer serves any generated compiler over LSP: diagnostics, document symbols, semantic tokens, completion, go to definition and find references.
- 🌐 **Playground:** MiniDsl.Playground builds a static site with an editor. The language server runs in the browser, in .NET on WebAssembly. Try [Calc's playground](https://nth-commit.github.io/MiniDsl/).
- 📄 **YAML:** MiniDsl.Yaml reads YAML with SharpYaml and gives it to a language as tokens, so a grammar types the YAML's structure and the expressions in its values.

## Use

1. Write the grammar, `calc.ebnf`:

   ```ebnf
   Program    ::= Statement ( NEWLINE Statement )*
   Statement  ::= 'let' Name '=' Expression | 'print' Expression
   Expression ::= Product ( ( '+' | '-' ) Product )*
   Product    ::= Unary ( ( '*' | '/' ) Unary )*
   Unary      ::= '-' Unary | Primary
   Primary    ::= Number | Name | '(' Expression ')' /*= Group */

   Name       ::= [A-Za-z] [A-Za-z0-9]*
   Number     ::= [0-9]+
   ```

2. Reference the package, add the grammar as an `AdditionalFiles` item, and turn on preview language features. The generated tree uses union types, which need SDK 10.0.401 or later. The project can target an older framework, such as `net8.0`. A project that targets `net11.0` doesn't need `LangVersion`.

   ```xml
   <PropertyGroup>
     <LangVersion>preview</LangVersion>
   </PropertyGroup>

   <ItemGroup>
     <PackageReference Include="MiniDsl" Version="1.0.0-beta.*" PrivateAssets="all" />
     <AdditionalFiles Include="calc.ebnf" />
   </ItemGroup>
   ```

3. Add a lexer. It names the grammar and the terminals that tokens implement:

   ```csharp
   [GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
   public static partial class CalcLexer { }
   ```

4. Add a parser for the lexer. It words syntax errors with two methods; null keeps the generator's words. `Operators` gives the levels of `Expression` [one view](#operators).

   ```csharp
   [GeneratedParser(typeof(CalcLexer), Operators = new[] { "Expression" })]
   public static partial class CalcParser
   {
       private static partial string? ExpectedLabel(Expectation at) => null;
       private static partial string? FoundLabel(CalcLexer.Token token) => null;
   }
   ```

5. Add a compiler for the parser. `Binds` is the type a node binds to. `Process` binds one node.

   ```csharp
   [GeneratedCompiler(typeof(CalcParser), Binds = typeof(BoundNode), BindingUnits = new[] { "Program", "Statement" })]
   public static partial class CalcCompiler
   {
       private static partial Bound<BoundNode> Process(BindingUnit unit, Binding binding) => unit switch
       {
           ProgramSyntax program => ...,
           StatementSyntax statement => ...,
       };
   }
   ```

6. Compile a text:

   ```csharp
   var result = CalcCompiler.Compile<BoundProgram>(text, sweep: true);
   // result.Value, or result.Problems
   ```

Each attribute is a stage. A stage can be used on its own: `CalcLexer.Lex(text, problems)` and `CalcParser.Parse(tokens)` work without a compiler. A parser can take a lexer from another assembly.

[samples/Calc](samples/Calc) is the full example.

## Grammar

- The grammar is W3C EBNF: `A ::= ...`, `|`, `?`, `*`, `+`, parentheses, quoted literals and `/* */` comments.
- The first production is the start production, unless the parser names others with `Starts`. Productions no start reaches are ignored by the parser. The lexer doesn't know the starts, so it takes keywords from every production outside the terminals' own.
- A terminal's production and the productions it refers to are lexical. They can use character classes (`[a-z]`, `[^"#xA]`, `#x20`) and exceptions (`A - B`: what `A` matches, unless `B` matches the same text).
- A literal has no escapes. `'\'` is one backslash.
- `/*= Name */` after an option names the option in the typed tree.
- Other comments become doc comments in the generated code.

## Lexer

- Each terminal gets a `TokenKind` member. Quoted words are `Keyword` tokens, and other quoted text is `Punctuation`.
- The generator writes `Lex` from the terminals' productions. If the class writes `Lex`, the generator uses that one. If the generator can't write it, it reports why (PG019).
- A class that writes `Lex` gets `LexRange(text, start, length, problems)`. It reads a part of the text as a generated `Lex` would, with the terminals that have a production and the quoted text, and gives spans in the whole text. A `Lex` that reads another format, such as YAML, uses it for the expressions that format holds: [MiniDsl.Yaml](src/MiniDsl.Yaml) does this for YAML. A terminal only the class's `Lex` makes needs no production. A format package can mark a lexer with its own attribute, such as `[GeneratedYamlLexer]`: the attribute's class carries `[GeneratedLexerFormat(Layout = ...)]`, MiniDsl writes the tokens and `LexRange`, and the package's generator writes `Lex`.
- With `NEWLINE` among the terminals, `Lex` makes a NEWLINE between lines. With `INDENT`, `DEDENT` and `NEWLINE`, it makes blocks from indentation.
- `Brackets = new[] { "()", "[]" }` makes line breaks inside brackets plain space.
- `Lex` skips spaces, tabs and line breaks between tokens. With `SkipWhitespace = false` it skips nothing, for a language where whitespace is part of the text, such as a template. That doesn't work with `NEWLINE`, `INDENT`, `DEDENT` or `Brackets`.
- `Lex` reports one error per line. The class can implement `WordUnreadable` to reword the error for text it can't read, or to move its span.
- The lexer holds the types every stage shares: `Span`, `Problem`, `Problems` and `Stage`. `Span` and `Token` are partial, so a language can add conversions to them.
- A token has a `Span`, where a highlight or an error at it goes, and an `Extent`, the input it stands for in a node. The extent is the span unless a `Lex` gives more with `WithExtent`, such as the quotes around an expression in YAML. A node runs from its first token's extent to its last one's.

## Parser

- Each production `X` gets a view, `XSyntax`, with a property for each part it reads.
- A choice of quoted literals becomes an enum: `Sign ::= '+' | '-'` gives `Plus` and `Minus`. Punctuation has the names C#'s `SyntaxKind` gives it, and `/*= Name */` after an option gives another.
- A choice of named options becomes a union, in `Choice`.
- What can occur more than once is an `IReadOnlyList`.
- Every token of the input is in the tree, in order.
- With layout tokens, the parser recovers from a syntax error line by line. A broken line becomes an `Error` node, and a line from elsewhere in the grammar becomes a `Misplaced` node.
- `Lookahead` (default 4) is the most tokens a choice looks ahead. A choice that needs more fails the build (PG003).
- `KeywordsAllowedAs = new[] { "Name" }` makes the grammar's keywords contextual. Where the grammar expects a `Name`, a keyword whose text `Name`'s production matches, such as `count`, is read as a `Name`, and the tree holds a `Name` token. Elsewhere it stays a keyword. A choice where a keyword and a `Name` can start alike is decided by lookahead as usual, or reported (PG003). An entry can name a production instead, such as `KeywordsAllowedAs = new[] { "Scalar", "Label" }`: then keywords stand for the terminals that production reads itself, and only there. A catch-all such as `Unknown ::= Name Scalar?` beside `'field' Scalar` then still reads `field` as the keyword, where a terminal-wide entry would make the two start alike.
- `Starts = new[] { "QueryDoc", "ReportDoc", "WorkflowDoc" }` lets a whole input be any of several productions of one grammar, such as a report that embeds a query. The parser gets a `Start` enum, `Parse(text, problems, Start.ReportDoc)` and `ExpectedAt(text, offset, start)`; the overloads without a start read the first. The class writes the file-name ending of each start:

  ```csharp
  private static partial string ExtensionOf(Start start) => start switch
  {
      Start.QueryDoc => ".query.yaml",
      Start.ReportDoc => ".report.yaml",
      Start.WorkflowDoc => ".workflow.yaml",
  };
  ```

  A switch that leaves out a start gets CS8509. Disable CS8524 around it, which is about values outside the enum's names. `StartOf(fileName)` gives the start whose ending a name has, the longest where several match, and `Extensions` lists them; two starts with the same ending throw when either is first used. The compiler gets `Compile(text, start)` and `Compile(text, fileName)`, and with `Binds` `Compile<T>(text, start, …, sweep)` and `Compile<T>(text, fileName, …, sweep)`. A file name with no start's ending is one problem at the start of the text, such as `data.yaml isn't a file AutomationParser reads: its name must end in .query.yaml, .report.yaml or .workflow.yaml`, and nothing else is read. A compile's root is a `BindingUnit`, and with `BindingUnits` each start must be one (PG016). For a language server, `GeneratedLanguage.Create(typeof(Compiler), id, (text, fileName) => Compiler.Compile<T>(text, fileName, sweep: true))` compiles and completes each document as its file name says. With `[GeneratedCompilerRoot]`s, `GeneratedLanguage.Create(typeof(Compiler), id, input)` does the same with no call.
- `[GeneratedCompilerRoot("QueryDoc", typeof(CompiledQuery), Extension = ".query.yaml")]` on a compiler with `Binds`, one per start, ties each start to the type it binds to. The compiler gets `Roots`, with a value for each, and `Compile(text, Roots.QueryDoc, …)` gives a `Compilation<CompiledQuery>`: `T` comes from the root, so a wrong pair doesn't build. The overloads that take a `Start` and a separate `T` become private.

  ```csharp
  [GeneratedCompiler(typeof(AutomationParser), Binds = typeof(BoundNode), BindingUnits = ...)]
  [GeneratedCompilerRoot("QueryDoc", typeof(CompiledQuery), Extension = ".query.yaml")]
  [GeneratedCompilerRoot("ReportDoc", typeof(CompiledReport), Extension = ".report.yaml")]
  public static partial class AutomationCompiler;

  var query = AutomationCompiler.Compile(yaml, AutomationCompiler.Roots.QueryDoc, input);
  ```

  With an `Extension` on every root, the parser writes `ExtensionOf` itself. `RootFor(fileName)` gives an `AnyRoot`, a union of the roots, and `Compile(text, fileName, …, sweep)` and `CompileAny(text, root, …, sweep)` give a union of the results, here `AutomationResult(CompiledQuery, CompiledReport)`, which a switch covers. The build reports a root that isn't a start (PG027), a start with no root (PG028), two roots with one ending (PG029), roots without `Binds` (PG030), some roots with an ending and some without (PG031), and a root named twice (PG032).
- `MaxDepth` (default 64) is how many levels deep a text can nest. A level is a production read inside itself, such as an expression in brackets in an expression. A text that nests deeper gets a syntax error with `TooDeep` set. Without a limit (0), deep enough text overflows the stack, which ends the process. In a production that ends with itself, such as `List ::= Item List?`, each item is a level, so write `Item+`.
- `Operators` names the productions with levels of precedence under them. See [Operators](#operators).
- `ExpectedAt(tokens, index)` gives the terminals the grammar allows at a token, for completion.

### Operators

A grammar gives operators their precedence with a production for each level, as Calc's does with `Expression`, `Product` and `Unary`:

```ebnf
Expression ::= Product ( ( '+' | '-' ) Product )*
Product    ::= Unary ( ( '*' | '/' ) Unary )*
Unary      ::= '-' Unary | Primary
Primary    ::= Number | Name | '(' Expression ')' /*= Group */
```

By default, `1` is a node of each level. With `Operators = new[] { "Expression" }`, a level that reads no operator makes no node, and the levels share a view:

```csharp
static string Show(ExpressionChoice? expression) => expression switch
{
    ExpressionOperationSyntax operation => Show(operation.First)
        + string.Concat(operation.Rest.Select(part => $" {part.Operator} {Show(part.Operand)}")),
    UnarySyntax unary => "-" + Show(unary.Unary),
    PrimarySyntax primary => ...,
    null => "?", // the parser stopped before it
};
```

- The levels go from the named production down to the first one that isn't a level, here `Primary`. A level reads one production, alone or with more around it.
- A run of operators of one level is one operation: `a + b - c` has `a` as `First`, and `+ b` and `- c` in `Rest`.
- `ExpressionOperator` has the operators of every level. `OperatorSpan` is where one is in the text.
- A level that is more than operators between operands, such as `Unary`, or `Test ::= Sum ( 'between' Sum 'and' Sum )?`, has its own view. A level it reads is an `ExpressionChoice`.
- The named production always has a node, and its `Choice` is what it holds.

## Compiler

- `Process` binds one unit. It reads other units with `binding.Read`, which binds each unit once. Reading a unit that is still binding throws. `binding.IsEvaluating` checks for that first.
- `BindingUnits` names the productions that bind on their own. Without it, every node is a unit.
- `Context` is built once by `Prepare`, before anything binds. `Input` is what the caller passes to `Compile` for `Prepare`.
- `Compile` lexes, parses and binds. A line with a lexical error gets no syntax error, and a line with either gets no semantic error. A line without them gets every semantic error that binding finds in it.
- With `sweep: true`, every unit binds. Otherwise, only what the root reads binds.
- `Error` is the language's own type for what is wrong. With it, each problem also has a typed `Error`. The class writes `LexicalError` and `SyntaxError`, which map the lexer's and the parser's problems, and `Bound<T>.Error` takes the error of a semantic one.
- `Bound<T>` holds a value or the problems that stopped it. `Bound.All`, `Select` and query syntax combine them.

## Language server and playground

- [MiniDsl.LanguageServer](src/MiniDsl.LanguageServer) serves any `[GeneratedCompiler]` class over LSP. It gives diagnostics, document symbols, semantic tokens, completion, go to definition and find references. `GeneratedLanguage.Create(typeof(CalcCompiler), ...)` makes the language. [samples/Calc.LanguageServer](samples/Calc.LanguageServer) runs it for Calc, and [samples/YamlCalc.LanguageServer](samples/YamlCalc.LanguageServer) for YamlCalc.
- [MiniDsl.Playground](src/MiniDsl.Playground) builds a static site with an editor, where the language server runs in the browser. [samples/Calc.Playground](samples/Calc.Playground) is Calc's, published at https://nth-commit.github.io/MiniDsl/. [samples/YamlCalc.Playground](samples/YamlCalc.Playground) is YamlCalc's.
- [MiniDsl.Yaml](src/MiniDsl.Yaml) reads YAML with SharpYaml for a lexer marked `[GeneratedYamlLexer]`. Its generator writes the lexer's `Lex` over it. Mappings and sequences become indented blocks, keys the grammar quotes become keywords, and scalars are read with `LexRange`, with positions in the YAML. [samples/YamlCalc](samples/YamlCalc) is a calculation format in YAML built on it, with a language server and a playground.

Both are on NuGet.

## Build errors

| ID | Meaning |
|---|---|
| PG001 | The grammar file isn't found. |
| PG002 | The grammar can't be read. |
| PG003 | `Lookahead` tokens don't decide a choice. |
| PG004 | The class isn't a top-level partial class. |
| PG005 | `Lookahead` is below 1. |
| PG006 | Two generated types would share a name. |
| PG007 | A terminal is listed twice, or has a reserved name. |
| PG008 | A class has more than one generator attribute. |
| PG009 | `Context` needs `Binds`. |
| PG010 | `Input` needs `Context`. |
| PG011 | `BindingUnits` needs `Binds`. |
| PG012 | `BindingUnits` names something that isn't a production, or a level under a production in `Operators`. |
| PG013 | The type a stage takes isn't the stage before. |
| PG014 | The stage before is less accessible. |
| PG015 | The lexer comes from another version of MiniDsl. |
| PG016 | `BindingUnits` leaves out a start production. |
| PG017 | A bracket pair is invalid, or isn't punctuation in the grammar. |
| PG018 | Warning: `Brackets` or `SkipWhitespace` has no effect, because the class writes `Lex`. |
| PG019 | The class doesn't write `Lex`, and the generator can't. |
| PG020 | Warning: a literal holds a backslash escape. |
| PG021 | `MaxDepth` is negative. |
| PG022 | `Operators` names a production that can't have levels of operators, or adds a type whose name is taken. |
| PG023 | Two options of a choice have the same name. |
| PG024 | A format's attribute, such as `[GeneratedYamlLexer]`, marks the lexer, but the class writes `Lex` too, or MiniDsl can't write `LexRange`. |
| PG025 | A `KeywordsAllowedAs` entry isn't a terminal with a lexical production, or a production that reads one. |
| PG026 | A `Starts` entry isn't a production of the grammar. |

## Building

Building needs the .NET SDK pinned in [global.json](global.json).

```bash
dotnet test
```

Each push to main publishes `1.0.0-beta.N` prereleases of MiniDsl, MiniDsl.LanguageServer, MiniDsl.Playground and MiniDsl.Yaml to NuGet.

## License

MiniDsl is licensed under the [MIT License](LICENSE).
