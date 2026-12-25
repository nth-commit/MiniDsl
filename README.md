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
- 📄 **YAML:** MiniDsl.Yaml makes a language of a YAML format. A JSON Schema types the YAML's structure, and a grammar the expressions in its values.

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
- The first production is the root, unless the parser names others with `Roots`. Productions no root reaches are ignored by the parser. The lexer doesn't know the roots, so it takes keywords from every production outside the terminals' own.
- A terminal's production and the productions it refers to are lexical. They can use character classes (`[a-z]`, `[^"#xA]`, `#x20`) and exceptions (`A - B`: what `A` matches, unless `B` matches the same text).
- A literal has no escapes. `'\'` is one backslash.
- `/*= Name */` after an option names the option in the typed tree.
- Other comments become doc comments in the generated code.

## Lexer

- Each terminal gets a `TokenKind` member. Quoted words are `Keyword` tokens, and other quoted text is `Punctuation`.
- The generator writes `Lex` from the terminals' productions. If the class writes `Lex`, the generator uses that one. If the generator can't write it, it reports why (PG019).
- A class that writes `Lex` gets `LexRange(text, start, length, problems)`. It reads a part of the text as a generated `Lex` would, with the terminals that have a production and the quoted text, and gives spans in the whole text. A `Lex` that reads another format, such as YAML, uses it for the expressions that format holds: [MiniDsl.Yaml](src/MiniDsl.Yaml) does this for YAML. A terminal only the class's `Lex` makes needs no production. A format package can mark a lexer with its own attribute, such as `[GeneratedYamlLexer]`: the attribute's class carries `[GeneratedLexerFormat(Layout = ...)]`, MiniDsl writes the tokens and `LexRange`, and the package's generator writes `Lex`. Such a lexer takes a JSON Schema of the format's text.
- With `NEWLINE` among the terminals, `Lex` makes a NEWLINE between lines. With `INDENT`, `DEDENT` and `NEWLINE`, it makes blocks from indentation.
- `Brackets = new[] { "()", "[]" }` makes line breaks inside brackets plain space.
- `Lex` skips spaces, tabs and line breaks between tokens. With `SkipWhitespace = false` it skips nothing, for a language where whitespace is part of the text, such as a template. That doesn't work with `NEWLINE`, `INDENT`, `DEDENT` or `Brackets`.
- `Lex` reports one error per line. The class can implement `WordUnreadable` to reword the error for text it can't read, or to move its span.
- The lexer holds the types every stage shares: `Span`, `Problem`, `Problems` and `Stage`. `Span` and `Token` are partial, so a language can add conversions to them.
- A token has a `Span`, where a highlight or an error at it goes, and an `Extent`, the input it stands for in a node. The extent is the span unless a `Lex` gives more with `WithExtent`, such as the quotes around an expression in YAML. A node runs from its first token's extent to its last one's.

## Parser

A lexer of a format such as YAML takes a JSON Schema in place of a grammar, which names a grammar's productions for the expressions its values hold. See [MiniDsl.Yaml](src/MiniDsl.Yaml/README.md#use).

- Each production `X` gets a view, `XSyntax`, with a property for each part it reads.
- A choice of quoted literals becomes an enum: `Sign ::= '+' | '-'` gives `Plus` and `Minus`. Punctuation has the names C#'s `SyntaxKind` gives it, and `/*= Name */` after an option gives another.
- A choice of named options becomes a union, in `Choice`.
- What can occur more than once is an `IReadOnlyList`.
- Every token of the input is in the tree, in order.
- With layout tokens, the parser recovers from a syntax error line by line. A broken line becomes an `Error` node, and a line from elsewhere in the grammar becomes a `Misplaced` node.
- `Lookahead` (default 4) is the most tokens a choice looks ahead. A choice that needs more fails the build (PG003).
- `KeywordsAllowedAs = new[] { "Name" }` makes the grammar's keywords contextual. Where the grammar expects a `Name`, a keyword whose text `Name`'s production matches, such as `count`, is read as a `Name`, and the tree holds a `Name` token. Elsewhere it stays a keyword. A choice where a keyword and a `Name` can start alike is decided by lookahead as usual. Where lookahead can't decide it, an option that reads the keyword as itself takes it: in `Entry ::= 'field' Scalar | Unknown` with `Unknown ::= Name Scalar?`, `field` is the first option, and any other name, a keyword the choice has no option for too, is `Unknown`'s. That is how a catch-all beside keyed options reads a misplaced key, such as a key of another mapping. What is still undecided is reported (PG003). An entry can name a production instead, such as `KeywordsAllowedAs = new[] { "Scalar", "Label" }`: then keywords stand for the terminals that production reads itself, and only there.
- `Roots = new[] { "QueryDoc", "ReportDoc", "WorkflowDoc" }` lets a whole input be any of several productions of one grammar, such as a report that embeds a query. The parser gets a `Root` enum, `AllRoots`, `Parse(text, problems, Root.ReportDoc)` and `ExpectedAt(text, offset, root)`; the overloads without a root read the first. The compiler gets `Compile(text, root)`, and with `Binds` `Compile<T>(text, root, …, sweep)`. A compile's syntax is a `BindingUnit`, and with `BindingUnits` each root must be one (PG016). MiniDsl knows nothing of file names: which root a file is, by its name, is up to the caller, such as a language server ([MiniDsl.LanguageServer](src/MiniDsl.LanguageServer)). With a schema, `Roots` names its documents: see [Several documents from one schema](src/MiniDsl.Yaml/README.md#several-documents-from-one-schema).
- `[GeneratedCompilerRoot("QueryDoc", typeof(CompiledQuery))]` on a compiler with `Binds`, one per root, ties each root to the type it binds to. The compiler gets `Roots`, with a value for each, and `Compile(text, Roots.QueryDoc, …)` gives a `Compilation<CompiledQuery>`: `T` comes from the root, so a wrong pair doesn't build. `ExpectedAt(text, offset, Roots.QueryDoc)` completes as a root. The overloads that take the parser's `Root` and a separate `T` become private.

  ```csharp
  [GeneratedCompiler(typeof(AutomationParser), Binds = typeof(BoundNode), BindingUnits = ...)]
  [GeneratedCompilerRoot("QueryDoc", typeof(CompiledQuery))]
  [GeneratedCompilerRoot("ReportDoc", typeof(CompiledReport))]
  public static partial class AutomationCompiler;

  var query = AutomationCompiler.Compile(yaml, AutomationCompiler.Roots.QueryDoc, input);
  ```

  With more than one root, `AnyRoot` is a union of the roots, and `CompileAny(text, root, …, sweep)` gives a union of the results, here `AutomationResult(CompiledQuery, CompiledReport)`, which a switch covers. The build reports one that isn't in the parser's `Roots` (PG027), a root with none (PG028), any without `Binds` (PG030), and a root named twice (PG032).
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
- Each problem has a `Detail`: what its reporter knows, as the reporter's own type. A syntax error's is the parser's `Diagnostic`, and MiniDsl.Yaml's errors have a `YamlError`.
- `Check`, if the class writes it as `static partial void Check(text, syntax, [input,] problems)`, runs after the parse and before binding. It checks what the grammar doesn't, such as the order of the lines. Its problems are semantic, and `problems.Replace` swaps a problem the parser reported for one that says more.
- `Error` is the language's own type for what is wrong. With it, each problem also has a typed `Error`. The class writes `ErrorOf`, which maps a problem of the lexer, the parser or `Check` from its `Detail`, and `Bound<T>.Error` takes the error of a semantic one. A caller switches on `Error` and words each case.
- `Bound<T>` holds a value or the problems that stopped it. `Bound.All`, `Select` and query syntax combine them.

## Language server and playground

- [MiniDsl.LanguageServer](src/MiniDsl.LanguageServer) serves any `[GeneratedCompiler]` class over LSP. It gives diagnostics, document symbols, semantic tokens, completion, go to definition and find references. `GeneratedLanguage.Create(typeof(CalcCompiler), ...)` makes the language. [samples/Calc.LanguageServer](samples/Calc.LanguageServer) runs it for Calc, and [samples/YamlCalc.LanguageServer](samples/YamlCalc.LanguageServer) for YamlCalc.
- [MiniDsl.Playground](src/MiniDsl.Playground) builds a static site with an editor, where the language server runs in the browser. [samples/Calc.Playground](samples/Calc.Playground) is Calc's, published at https://nth-commit.github.io/MiniDsl/. [samples/YamlCalc.Playground](samples/YamlCalc.Playground) is YamlCalc's.
- [MiniDsl.Yaml](src/MiniDsl.Yaml) reads YAML with SharpYaml for a lexer marked `[GeneratedYamlLexer]`. A JSON Schema gives the YAML's structure, and names a grammar's productions for the expressions in its values. The parser checks everything the schema says, with positions in the YAML. [samples/YamlCalc](samples/YamlCalc) is a calculation format in YAML built on it, with a language server and a playground, and [samples/Playlist](samples/Playlist) is a playlist format.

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
| PG016 | `BindingUnits` leaves out a root. |
| PG017 | A bracket pair is invalid, or isn't punctuation in the grammar. |
| PG018 | Warning: `Brackets` or `SkipWhitespace` has no effect, because the class writes `Lex`. |
| PG019 | The class doesn't write `Lex`, and the generator can't. |
| PG020 | Warning: a literal holds a backslash escape. |
| PG021 | `MaxDepth` is negative. |
| PG022 | `Operators` names a production that can't have levels of operators, or adds a type whose name is taken. |
| PG023 | Two options of a choice have the same name. |
| PG024 | A format's attribute, such as `[GeneratedYamlLexer]`, marks the lexer, but the class writes `Lex` too, or MiniDsl can't write `LexRange`. |
| PG025 | A `KeywordsAllowedAs` entry isn't a terminal with a lexical production, or a production that reads one. |
| PG026 | A `Roots` entry isn't a production of the grammar. |
| PG033 | The lexer's JSON Schema is wrong, isn't a `.schema.json` file, uses a keyword MiniDsl doesn't support, or names a production the grammar doesn't have. It is reported in the schema's file. |
| PG034 | Two types generated from the schema would have the same name, or one would have the name of a member every parser has. Give one a `title`. |
| PG035 | A lexer has `Ebnf`, but nothing in its schema has an `$ebnf`. |
| PG036 | A `Roots` entry isn't in the schema's `$defs`. |
| PG037 | A schema has only `$defs`, and its parser has no `Roots`. |

## Building

Building needs the .NET SDK pinned in [global.json](global.json).

```bash
dotnet test
```

Each push to main publishes `1.0.0-beta.N` prereleases of MiniDsl, MiniDsl.LanguageServer, MiniDsl.Playground and MiniDsl.Yaml to NuGet.

## License

MiniDsl is licensed under the [MIT License](LICENSE).
