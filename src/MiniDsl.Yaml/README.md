# MiniDsl.Yaml

[![MiniDsl.Yaml](https://img.shields.io/nuget/vpre/MiniDsl.Yaml?label=MiniDsl.Yaml)](https://www.nuget.org/packages/MiniDsl.Yaml)

MiniDsl.Yaml turns a YAML format into a [MiniDsl](https://github.com/nth-commit/MiniDsl) language. A JSON Schema types the format's keys and sections, and a grammar the expressions its values hold.

- 🧩 **Your own format:** the schema decides which keys a file can have, what each one holds and where it goes.
- 🔗 **Scope across sections:** the binder checks that a name one section declares exists where another section uses it.
- 🧮 **Expressions in values:** a value can hold an expression in a syntax you design, compiled with the rest of the file.
- 🩹 **One kind of error:** a wrong shape, a misspelt key and a bad expression are reported the same way, one problem per line, at its line and column in the YAML.
- 📐 **JSON Schema:** agents and editors can read the schema the language is written from, so it says what the parser checks.
- 💡 **Language server:** MiniDsl.LanguageServer gives the format diagnostics and completions as you type.

## Example

[YamlCalc](https://github.com/nth-commit/MiniDsl/tree/main/samples/YamlCalc) is a calculation format in YAML. `params` declares typed inputs with defaults, `let` computes values from them in order, and `print` lists what a run prints. A JSON Schema types the keys, and a grammar the expressions inside the values. A let can use the params and the lets above it. This calculation has a mistake of each kind:

```yaml
params:
  principal:
    type: number
    default: 250000
  rate:
    type: nunber  # no such type
    default: 0.05
  years:
    type: integer
    default: thirty  # not an integer
  currency:
    type: text
    defualt: NZD  # no such key
  lender:
    type: text
    default: Kiwibank

let:
  monthly_rate: rate / 12
  months: years * 12
  payment: principal * monthly_rt / (1 - pow(1 + monthly_rate, -months))  # no such value
  total: payment * monthz  # no such value
  interest: total - principal - fees  # defined below
  fees: max(25, total * 0.01)
  label: round(payment) + currency  # round takes 2 arguments
  ratio: principal / lender  # lender is text
  bad: (total +  # doesn't parse

print:
  - round(payment, 2)
  - intrest  # no such value
```

The compiler reports one problem per line, at its line and column in the YAML:

```
6:11 Semantic: Unknown type 'nunber'. Did you mean 'number'?
10:14 Semantic: 'thirty' isn't an integer
13:5 Semantic: Unknown key 'defualt'. Did you mean 'default'?
21:24 Semantic: There is no param or value 'monthly_rt'. Did you mean 'monthly_rate'?
22:20 Semantic: There is no param or value 'monthz'. Did you mean 'months'?
23:33 Semantic: 'fees' is defined below; define it before using it
25:15 Semantic: 'round' takes 2 arguments, but has 1
26:22 Semantic: Only numbers divide, but this is text
27:16 Syntax: Expected '-', Number, Text, Name or '(', found the end of the value
31:5 Semantic: There is no param or value 'intrest'. Did you mean 'interest'?
```

YAML that SharpYaml can't read is reported the same way, as a lexical problem:

```yaml
params:
  rate:
    type: number
    default: [0.05
print:
  - rate
```

```
5:6 Lexical: While parsing a flow sequence, did not find expected ',' or ']'.
```

So is a key a mapping already has, at any depth, at the repeat: `3:1 Lexical: The key 'let' appears more than once here`. The repeat and its value have no tokens, so the parser and the binder see the first key only. `YamlPaths.At(text, offset)` names a place by its path in the YAML, such as `fields.total`, from the text, so it names the repeat too.

## Architecture

[SharpYaml](https://github.com/xoofx/SharpYaml) reads the YAML. `YamlLexer` turns it into the language's tokens. The parser generated from the schema reads the YAML's structure from them, and reads each value the schema gives a production with the grammar. The binder then checks the YAML as it checks any MiniDsl language: one problem per line, `binding.Read` between nodes, and positions in the YAML.

## Use

A JSON Schema gives the YAML's structure, and names a grammar's productions for the expressions inside its values. A schema that names none needs no grammar. The project references MiniDsl and MiniDsl.Yaml, and lists both files as `AdditionalFiles`. The schema's name ends with `.schema.json`:

```json
{
  "title": "Calc",
  "type": "object",
  "properties": {
    "let": {
      "type": "object",
      "propertyNames": { "$ebnf": "Name" },
      "additionalProperties": { "title": "Let", "$ebnf": "Expression" }
    },
    "round": { "enum": ["up", "down"] }
  },
  "required": ["let"],
  "additionalProperties": false
}
```

```ebnf
Expression ::= ...
Name       ::= [A-Za-z_] [A-Za-z_0-9]*
Number     ::= [0-9]+
```

The lexer is marked `[GeneratedYamlLexer]`, with the grammar's terminals as `ExtraTerminals`. MiniDsl writes its tokens, and the package's generator writes its `Lex`. MiniDsl reports PG024 when the class writes its own `Lex`, or when a terminal's production can't be read inside a value:

```csharp
[GeneratedYamlLexer("calc.schema.json", Ebnf = "calc.ebnf", ExtraTerminals = new[] { "Name", "Number" })]
public static partial class CalcLexer;

[GeneratedParser(typeof(CalcLexer), Operators = new[] { "Expression" })]
public static partial class CalcParser
{
    private static partial string? ErrorMessage(SchemaError error) => null; // the default wording
    ...
}
```

The parser gives one tree of both, and the compiler and binder work on it as on any other:

- An object with `properties` is a view, `CalcSyntax`, with a property for each key. It must have `"additionalProperties": false`.
- An object with only `additionalProperties` is a list of entries, `LetEntrySyntax`, with the key and the value.
- An array is a list of its items.
- An `enum` is a C# enum.
- `anyOf` is a union. A value takes the branch of its shape, and a mapping takes the branch whose keys fit best. The build fails when nothing can tell two branches apart.
- `oneOf` is a union too. The build fails when a scalar could be two of its branches, as JSON Schema then allows neither.
- `$ebnf` is a production of the grammar the lexer's `Ebnf` names. The value is that production's view.
- A type is named by its `title`, or its name in `$defs`, or the property that holds it.

The parser checks everything the schema says, and the build fails on a keyword it wouldn't check (PG033):

- **Types:** `integer`, `number`, `boolean`, `null` and `string`, as JSON Schema and YAML 1.2 read them. `1.0` is an integer, and `"3"` in quotes is not. A `string` needs no quotes: `name: 123` is the text `123`.
- **Limits:** `minimum`, `maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `multipleOf`, `minLength`, `maxLength`, `minItems`, `maxItems`, `uniqueItems`, `minProperties` and `maxProperties`.
- **Keys that go together:** `oneOf` or `anyOf` beside `properties`, with only `required` in each branch: `"oneOf": [{ "required": ["source"] }, { "required": ["join"] }]` needs one of the two keys, and not both.
- **Text:** `pattern`, and `format` for `date`, `time` and `date-time`. Another `format` fails the build.
- **Values left out:** `not` beside a scalar's `type` or `pattern`, with an `enum`, a `const` or a `pattern`.
- **Annotations** such as `description`, `default` and `examples` limit nothing in JSON Schema, and nothing here.
- `allOf`, any other `not`, `if`, `patternProperties` and `prefixItems` aren't supported.

Each mistake is a `SchemaError` in the problem's `Detail`: `UnknownKey`, `MissingKey`, `NotOneOf`, `WrongShape`, `WrongType`, `OutsideLimit`, `WrongFormat`, `NoMatch`, `ExcludedValue`, `MissingChoice`, `ConflictingKey` and others. An `UnknownKey`'s `Facts` say what the key could have meant: see [Unknown keys](#unknown-keys). Its `Available` leaves out the keys that another key there rules out. Every one has the `Path` of what it is of, such as `steps[1].source`: a value, a key its mapping can't have, or the mapping that lacks a key. An error of one value is a `ValueError`, which says which value: the name of its `Type`, the `Kind` of the `Entry` it is in, and its `Owner`, the key it is under. So `WrongType { Entry: Kind.StepLimit }` gets words of its own in `ErrorMessage`. A scalar of the wrong type, or outside its limits, isn't in the tree: its view's property is null, as for a missing one. So the binder only checks what the schema can't say, such as one value against another. It reads a number from its text, which can be too large for an `int`.

### Several documents from one schema

A schema can have more than one kind of document, such as a query, and a report that can hold a query. Put each in `$defs`, and name them in the parser's `Roots`:

```csharp
[GeneratedParser(typeof(AutomationLexer), Roots = new[] { "Query", "Report" })]
public static partial class AutomationParser
```

The documents share one set of types, so a query in a report has the same `QuerySyntax` as a query on its own. The parser gets a `Root` enum, and the caller says which document a text is: `Parse(text, problems, AutomationParser.Root.Report)`, `ExpectedAt(text, offset, root)` and the compiler's `Compile(text, root)`. Errors and completions are that document's alone. The overloads without a root read the first. `[GeneratedCompilerRoot("Report", typeof(CompiledReport))]` gives each document its own result type.

A root is named as its view is: by its name in `$defs`, or its `title` when it has one. It must be an object with properties. A schema that is a document itself needs no `Roots`. One with only `$defs` does (PG037).

[YamlCalc](https://github.com/nth-commit/MiniDsl/tree/main/samples/YamlCalc) is a full example, with a language server and a playground. [Playlist](https://github.com/nth-commit/MiniDsl/tree/main/samples/Playlist) has unions, limits and a schema that refers to itself.

### Keys with no value

A key with no value, such as `limit:`, is read as if the text left it out: its view's property is null, and the binder gets `Absent`. So a key its mapping needs is a `MissingKey`, at the key where it is written, and one that would complete a `oneOf` of keys is a `MissingChoice`.

- `~` and `null` are no value too, unless the value can be text: `name: null` is the text `null`, and `total: null` is an expression.
- A value that can be `null` in the schema is `null`.
- `""` in quotes is text, and `[]` and `{}` are values.
- An item with no value is an error, and so is an entry of a mapping of names, such as `fields: { total: }`: the text names something, and says nothing of it.

`StrictEmptyValues` reads them as JSON Schema does, where a key with no value has `null`, which is an error unless the schema allows it:

```csharp
[GeneratedYamlLexer("calc.schema.json", Ebnf = "calc.ebnf", StrictEmptyValues = true)]
```

## How YAML is read

- **Values.** A value with an `$ebnf` is read with the grammar, and its tokens and problems have positions in the YAML.
  - A value whose text is in the YAML as it stands is read in place. That covers a plain scalar, and a quoted one without escapes.
  - A value that isn't, such as a folded or literal block or a double-quoted value with escapes, is read on its own. Each token and problem is then moved to where its characters are in the YAML. If the characters can't be matched, they go to the scalar's start.
- **Quotes.** A node covers a quoted value's quotes, and the tokens' highlights leave them out.
- **Recovery.** The parser goes on after a broken entry or item, in block and flow collections alike.
- **Errors.** YAML that SharpYaml can't read, an alias, and a second document are errors, and the parser reports nothing more for them. An anchor is allowed, and its node reads as usual.

## Errors

A problem's `Detail` says what is wrong, as a type of its reporter's: a `SchemaError` for what the schema doesn't allow, the parser's `Diagnostic` for an expression the grammar can't read, and a `YamlError` for the YAML itself. With `Error` on `[GeneratedCompiler]`, `ErrorOf` turns each into the language's own error.

The lexer's `YamlError`s are `Unreadable`, `ManyDocuments`, `DuplicateKey` and `Alias`. YAML SharpYaml can't read is an `Unreadable` with SharpYaml's reason. Where the reason names the mistake, it is one of the cases that derive from `Unreadable`: `TabIndentation`, `UnclosedFlow` (its kind and the bracket that opened it), `UnclosedQuote` (its quote), `BadEscape`, `MisplacedIndicator` (`:`, `-` or `?`), `ExpectedItem`, `ExpectedKey`, `MissingColon`, `InvalidCharacter`, `CommentWithoutSpace` and `NotIndented`. A mistake in YAML a language rarely uses (directives, tags, anchors, block scalar headers, document markers) is a plain `Unreadable`. A case is what SharpYaml found, which isn't always the mistake: a key indented deeper than its siblings is a misplaced `:`.

### Unknown keys

An `UnknownKey`'s `Facts` are an `UnknownName`, and the language words its error from them:

- `Visible` is the keys the mapping can have.
- `Closest` is the one of them within two edits, and fewer edits than it is long, the nearest first: `source` for `soruce`.
- `Elsewhere` is the other places the key is allowed, such as `steps[*].source`, with `[*]` for any item and `*` for any entry of a mapping of names. The places that share most of the key's path are given. A place at the top is `""`. More than two as close are too many to name, and give an empty list.
- A place's `ExcludedBy` is a key the mapping has that rules the place out, such as `join` for `steps[*].source`, when a `oneOf` allows one of the two.

`UnknownName.Of(name, visible, elsewhere)` gives the same facts for any other kind of name, such as a param an expression reads.
