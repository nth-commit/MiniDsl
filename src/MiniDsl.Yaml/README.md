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

[YamlPlus](https://github.com/nth-commit/MiniDsl/tree/main/samples/YamlPlus) is a query language in YAML. Its grammar types the keys, and the expressions inside the values: a field can use the source's columns, the fields above it, and functions. This query has a mistake of each kind:

```yaml
from: orders
fields:
  current: orders.total
  previous: orders.previous_totl              # no such column
  change: percent_chnge(current, previous)    # no such function
  growth: change + curent                     # no such field
  margin: current +                           # an expression that doesn't parse
wher: change > 10                             # no such section
```

The compiler reports one problem per line, at its line and column in the YAML:

```
4:20 Semantic: 'orders' has no column 'previous_totl'. Did you mean 'previous_total'?
5:11 Semantic: There is no function 'percent_chnge'. Did you mean 'percent_change'?
6:20 Semantic: There is no field 'curent'. Did you mean 'current'?
7:20 Syntax: Expected Name or Number, found the end of the mapping
8:1 Semantic: Unknown section 'wher'. Did you mean 'where'?
```

YAML that SharpYaml can't read is reported the same way, as a lexical problem:

```yaml
fields:
  current: [orders.total
where: current > 10
```

```
4:6 Lexical: While parsing a flow sequence, did not find expected ',' or ']'.
```

## Architecture

[SharpYaml](https://github.com/xoofx/SharpYaml) reads the YAML. `YamlLexer` turns it into the language's tokens, so the language's grammar can type the YAML's structure and the expressions its values hold. The binder then checks the YAML as it checks any MiniDsl language: one problem per line, `binding.Read` between nodes, and positions in the YAML.

## Use

The grammar describes the YAML as an indented language, with `NEWLINE`, `INDENT` and `DEDENT` for its structure. A key the grammar quotes is a keyword. Any other scalar is read with the grammar's own terminals:

```ebnf
Query   ::= Section ( NEWLINE Section )*
Section ::= 'from' Name | 'fields' INDENT Field ( NEWLINE Field )* DEDENT | 'where' Expr
Field   ::= Name Expr
Expr    ::= ...
Name    ::= [a-z_] [a-z_0-9]*
```

The project references MiniDsl and MiniDsl.Yaml. The lexer is marked `[GeneratedYamlLexer]`, with the terminals the scalars hold as `ExtraTerminals`; `NEWLINE`, `INDENT` and `DEDENT` come with it. MiniDsl writes the lexer's tokens and `LexRange`, and the package's generator writes its `Lex` over `YamlLexer`:

```csharp
[GeneratedYamlLexer("query.ebnf", ExtraTerminals = new[] { "Name", "Number" })]
public static partial class QueryLexer
{
}
```

A parser takes it as it takes any lexer: `[GeneratedParser(typeof(QueryLexer))]`. MiniDsl reports PG021 when the class writes its own `Lex`, or when it can't write `LexRange` for a terminal.

A lexer for another token type can call `YamlLexer.Lex(text, tokens)` itself, with an `IYamlTokens<TToken>` that makes its tokens, reads its scalars and reports its problems.

## What it gives

- **Structure.** A mapping or a sequence inside another is a block, `INDENT` to `DEDENT`. The document's own is not. `NEWLINE` comes between two entries of a mapping and between two items of a sequence, flow collections included. So the parser recovers from a broken entry as it does from a broken line.
- **Keys.** A key whose text the grammar quotes is that keyword, whether the YAML quotes it or not. Any other key is read with `LexRange`, as a value is.
- **KEY.** With `KEY` among `ExtraTerminals`, each key of a mapping has an empty `KEY` token before it, at the key's start, whether the key is a keyword or not. The grammar can then tell a key from a value that starts with the same word, and a mapping's entries from a sequence's items: `Entry ::= KEY 'from' Name | KEY Name Value` against `Item ::= Value`. `KEY` needs no production. Without it, nothing marks a key.
- **Values.** A scalar is what the language's `LexRange` reads in its value.
  - A value whose text is in the YAML as it stands is read in place. That covers a plain scalar, and a quoted one without escapes.
  - A value that isn't, such as a folded or literal block or a double-quoted value with escapes, is read on its own. Each token and problem is then moved to where its characters are in the YAML. If the characters can't be matched, they go to the scalar's start.
- **Quotes.** In a quoted scalar, the first and last tokens' extents take in the quotes. A node covers the whole scalar, and the tokens' highlights leave the quotes out.
- **Errors.** YAML that SharpYaml can't read, an alias, and a second document are errors, each with an `Error` token, so the parser reports nothing more for them. An anchor is allowed, and its node reads as usual.

## JSON Schema

A class marked `[GeneratedYamlSchema(typeof(QueryParser))]` gives the JSON Schema of the language's YAML, from its grammar. The lexer must list `KEY` among its `ExtraTerminals` (YS001). A block whose entries start with `KEY` is an object, with a property for each quoted key; any other block is an array. A catch-all such as `Unknown ::= KEY Name Expr?` beside quoted keys allows no other keys. A production with structure used as a value is a `$ref`, and any other value is a YAML scalar.

The grammar gives the structure. `Hooks`, keyed by the generated `Place` enum, adds the rest: descriptions, required keys, which places to leave out, and a value's schema, such as an enum or values known only at runtime:

```csharp
[GeneratedYamlSchema(typeof(QueryParser))]
public static partial class QuerySchema;

sealed class QueryHooks(IReadOnlyList<string> sources) : QuerySchema.Hooks
{
    public override string? Describe(QuerySchema.Place place) =>
        place == QuerySchema.Place.FromSection ? "The source the query reads." : null;

    public override bool IsRequired(QuerySchema.Place place) => place == QuerySchema.Place.FromSection;

    public override JsonObject Value(QuerySchema.Place place, JsonObject schema) =>
        place == QuerySchema.Place.FromSection
            ? new JsonObject { ["enum"] = new JsonArray(sources.Select(s => JsonValue.Create(s)).ToArray<JsonNode?>()) }
            : schema;
}

JsonObject schema = QuerySchema.Of(new QueryHooks(sources));
```

A parser with `Starts` gives `Of(start, hooks)`. A place is a production, such as `Field`, or an option of a choice, named by its `/*= Name */` and the production (`FromSection`) or its quoted key and the production. [docs/design/yaml-json-schema.md](https://github.com/nth-commit/MiniDsl/blob/main/docs/design/yaml-json-schema.md) has every rule.
