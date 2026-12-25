# MiniDsl.Yaml

[![MiniDsl.Yaml](https://img.shields.io/nuget/vpre/MiniDsl.Yaml?label=MiniDsl.Yaml)](https://www.nuget.org/packages/MiniDsl.Yaml)

MiniDsl.Yaml turns a YAML format into a [MiniDsl](https://github.com/nth-commit/MiniDsl) language. A grammar types the format's keys and sections, and the expressions its values hold.

- 🧩 **Your own format:** the grammar decides which keys a file can have, what each one holds and where it goes.
- 🔗 **Scope across sections:** the binder checks that a name one section declares exists where another section uses it.
- 🧮 **Expressions in values:** a value can hold an expression in a syntax you design, compiled with the rest of the file.
- 🩹 **One kind of error:** a wrong shape, a misspelt key and a bad expression are reported the same way, one problem per line, at its line and column in the YAML.
- 📐 **JSON Schema:** the grammar gives a schema of the format for agents and editors, and hooks add descriptions, required keys and values known only at runtime. See [JSON Schema](#json-schema).
- 💡 **Language server:** MiniDsl.LanguageServer gives the format diagnostics and completions as you type.

## Example

[YamlCalc](https://github.com/nth-commit/MiniDsl/tree/main/samples/YamlCalc) is a calculation format in YAML. `params` declares typed inputs with defaults, `let` computes values from them in order, and `print` lists what a run prints. Its grammar types the keys, and the expressions inside the values: a let can use the params and the lets above it. This calculation has a mistake of each kind:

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
27:16 Syntax: Expected '-', Number, Text, Name or '(', found the end of the mapping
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

So is a key a mapping already has, at any depth, at the repeat: `3:1 Lexical: The key 'let' appears more than once here`. The repeat and its value have no tokens, so the grammar and the binder see the first key only. `YamlPaths.At(text, offset)` names a place by its path in the YAML, such as `fields.total`, from the text, so it names the repeat too.

## Architecture

[SharpYaml](https://github.com/xoofx/SharpYaml) reads the YAML. `YamlLexer` turns it into the language's tokens, so the language's grammar can type the YAML's structure and the expressions its values hold. The binder then checks the YAML as it checks any MiniDsl language: one problem per line, `binding.Read` between nodes, and positions in the YAML.

## Use

The grammar describes the YAML as an indented language, with `NEWLINE`, `INDENT` and `DEDENT` for its structure. A key the grammar quotes is a keyword. Any other scalar is read with the grammar's own terminals:

```ebnf
Calc    ::= Section ( NEWLINE Section )*
Section ::= 'params' INDENT Param ( NEWLINE Param )* DEDENT | 'let' INDENT Let ( NEWLINE Let )* DEDENT | ...
Let     ::= Name Expression
Expression ::= ...
Name    ::= [A-Za-z_] [A-Za-z_0-9]*
```

The project references MiniDsl and MiniDsl.Yaml. The lexer is marked `[GeneratedYamlLexer]`, with the terminals the scalars hold as `ExtraTerminals`; `NEWLINE`, `INDENT` and `DEDENT` come with it. MiniDsl writes the lexer's tokens and `LexRange`, and the package's generator writes its `Lex` over `YamlLexer`:

```csharp
[GeneratedYamlLexer("calc.ebnf", ExtraTerminals = new[] { "Name", "Number", "Text" })]
public static partial class CalcLexer
{
}
```

A parser takes it as it takes any lexer: `[GeneratedParser(typeof(CalcLexer))]`. MiniDsl reports PG021 when the class writes its own `Lex`, or when it can't write `LexRange` for a terminal.

A lexer for another token type can call `YamlLexer.Lex(text, tokens)` itself, with an `IYamlTokens<TToken>` that makes its tokens, reads its scalars and reports its problems.

## What it gives

- **Structure.** A mapping or a sequence inside another is a block, `INDENT` to `DEDENT`. The document's own is not. `NEWLINE` comes between two entries of a mapping and between two items of a sequence, flow collections included. So the parser recovers from a broken entry as it does from a broken line.
- **Keys.** A key whose text the grammar quotes is that keyword, whether the YAML quotes it or not. Any other key is read with `LexRange`, as a value is.
- **KEY.** With `KEY` among `ExtraTerminals`, each key of a mapping has an empty `KEY` token before it, at the key's start, whether the key is a keyword or not. The grammar can then tell a key from a value that starts with the same word, and a mapping's entries from a sequence's items: `Entry ::= KEY 'let' Lets | KEY Name Value` against `Item ::= Value`. `KEY` needs no production. Without it, nothing marks a key.
- **Values.** A scalar is what the language's `LexRange` reads in its value.
  - A value whose text is in the YAML as it stands is read in place. That covers a plain scalar, and a quoted one without escapes.
  - A value that isn't, such as a folded or literal block or a double-quoted value with escapes, is read on its own. Each token and problem is then moved to where its characters are in the YAML. If the characters can't be matched, they go to the scalar's start.
- **Quotes.** In a quoted scalar, the first and last tokens' extents take in the quotes. A node covers the whole scalar, and the tokens' highlights leave the quotes out.
- **Errors.** YAML that SharpYaml can't read, an alias, and a second document are errors, each with an `Error` token, so the parser reports nothing more for them. An anchor is allowed, and its node reads as usual.

## JSON Schema

A class marked `[GeneratedYamlSchema(typeof(CalcParser))]` gives the JSON Schema of the language's YAML, from its grammar. The lexer must list `KEY` among its `ExtraTerminals` (YS001). A block whose entries start with `KEY` is an object, with a property for each quoted key; any other block is an array. A catch-all such as `Unknown ::= KEY Name Expr?` beside quoted keys allows no other keys. A production with structure used as a value is a `$ref`, and any other value is a YAML scalar. A `$defs` entry is named in snake_case, such as `field_value` for `FieldValue`; `DefinitionNames = YamlSchemaNaming.Production` keeps the production's name. Two productions with one name after that are YS003.

The grammar gives the structure. `Hooks`, keyed by the generated `Place` enum, adds the rest: descriptions, required keys, which places to leave out, and a value's schema, such as an enum or values known only at runtime:

```csharp
[GeneratedYamlSchema(typeof(CalcParser))]
public static partial class CalcSchema;

sealed class CalcSchemaHooks(IReadOnlyList<string> names) : CalcSchema.Hooks
{
    public override string? Describe(CalcSchema.Place place) =>
        place == CalcSchema.Place.TypeParamKey ? "The param's type." : null;

    public override bool IsRequired(CalcSchema.Place place) => place == CalcSchema.Place.TypeParamKey;

    public override JsonObject Value(CalcSchema.Place place, JsonObject schema) => place switch
    {
        CalcSchema.Place.TypeParamKey => new JsonObject { ["enum"] = new JsonArray("number", "integer", "text") },
        CalcSchema.Place.Let or CalcSchema.Place.Print => new JsonObject
        {
            ["type"] = new JsonArray("string", "number"),
            ["examples"] = new JsonArray(names.Select(n => JsonValue.Create(n)).ToArray<JsonNode?>()),
        },
        _ => schema,
    };
}

JsonObject schema = CalcSchema.Of(new CalcSchemaHooks(names));
```

Keys that go one at a time, such as a step's `source`, `step` and `join`, go on an attribute for each group, naming a choice and quoted keys of its options. The schema says so with `oneOf`. A production that isn't such a choice, or a key that isn't one of its quoted keys, is YS004:

```csharp
[GeneratedYamlSchema(typeof(QueryParser))]
[ExclusiveKeys("StepEntry", "source", "step", "join", Required = true)]
public static partial class QuerySchema;
```

A parser with `Starts` gives `Of(start, hooks)` and `Keys(start, hooks)`. A place is a production, such as `Let`, or an option of a choice, named by its `/*= Name */` and the production (`ParamsSection`) or its quoted key and the production. [docs/design/yaml-json-schema.md](https://github.com/nth-commit/MiniDsl/blob/main/docs/design/yaml-json-schema.md) has every rule.

## Unknown keys

`Keys(hooks)`, generated beside `Of`, gives a `YamlKeys`: the keys the grammar allows at each mapping, by the same walk, with the hooks' `Includes` and `IsCatchAll` and without their values. It gives facts, and the language words its errors from them.

Every error MiniDsl.Yaml reports has a `YamlError` as its problem's `Detail`, one case for each mistake. The lexer gives `Unreadable`, `ManyDocuments`, `DuplicateKey` and `Alias`. YAML SharpYaml can't read is an `Unreadable` with SharpYaml's reason, and where the reason names the mistake, one of the cases that derive from it: `TabIndentation`, `UnclosedFlow` (its kind and the bracket that opened it), `UnclosedQuote` (its quote), `BadEscape`, `MisplacedIndicator` (`:`, `-` or `?`), `ExpectedItem`, `ExpectedKey`, `MissingColon`, `InvalidCharacter`, `CommentWithoutSpace` and `NotIndented`. A mistake in YAML a language rarely uses (directives, tags, anchors, block scalar headers, document markers) is a plain `Unreadable`. An arm for `Unreadable` after theirs words the rest. The lexer's generated `CheckKeys(text, keys, problems)`, called from the compiler's `Check`, gives the key errors: a syntax error at a key its mapping doesn't allow becomes an `UnknownKey`, and a mapping that breaks an [ExclusiveKeys] group is a semantic error with a `TooManyKeys` or a `MissingKey`. With `Error` on [GeneratedCompiler], `ErrorOf` turns each into the language's own error, and the caller words it:

```csharp
[GeneratedCompiler(typeof(QueryParser), ..., Input = typeof(QueryInput), Error = typeof(QueryError))]
public static partial class QueryLanguage
{
    static partial void Check(string text, BindingUnit syntax, QueryInput input, QueryLexer.Problems problems) =>
        QueryLexer.CheckKeys(text, input.Keys, problems);   // input.Keys: QuerySchema.Keys(QueryParser.Start.Query, hooks)

    private static partial QueryError ErrorOf(QueryLexer.Problem problem) => problem.Detail switch
    {
        YamlError.UnknownKey unknown => new QueryError.UnknownKey(unknown.KeyPath, unknown.Facts),
        // unknown.Facts.Visible: the mapping's keys; Closest: "source" for "soruce";
        // Elsewhere: e.g. steps[*].source, ExcludedBy "join" when the step has a join.
        YamlError.TooManyKeys many => new QueryError.OneInput(many.MappingPath, many.Present),
        YamlError.MissingKey missing => new QueryError.NoInput(missing.MappingPath),
        YamlError yaml => new QueryError.Yaml(yaml),
        QueryParser.Diagnostic syntax => new QueryError.Syntax(syntax),
        _ => new QueryError.Text(problem.Message),
    };
}
```

`keys.UnknownKeyAt(text, offset)` and `keys.Check(text)` give the same facts outside a compile.

A catch-all such as `Unknown ::= KEY Name Node?`, with `KeywordsAllowedAs = new[] { "Unknown" }`, reads a key of another mapping as well, keywords included, so a misplaced key is the binder's to report. `UnknownName.Of(name, visible, elsewhere)` gives the same facts for any other kind of name. `YamlPaths.KeyAt(text, offset)` and `YamlPaths.Keys(text, mappingPath)` read a key and a mapping's keys from the text.
