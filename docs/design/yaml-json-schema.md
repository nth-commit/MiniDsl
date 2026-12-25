# JSON Schema from a MiniDsl.Yaml grammar

Status: built. `GeneratedYamlSchemaAttribute`, `ExclusiveKeysAttribute`, `YamlSchemaHooks`,
`YamlSchemaWriter`, `YamlKeys`, `YamlError` and `YamlSchemaGenerator` in MiniDsl.Yaml, and the lexer's
`CheckKeys` from `YamlLexGenerator`; tests in `YamlSchemaTests`, `YamlKeysTests`, `YamlErrorTests` and
`YamlCalcSampleTests`.

## Goal

A language built on MiniDsl.Yaml gets a JSON Schema of its YAML format from its grammar. The grammar
then becomes the only definition of which keys exist and how they nest. Agents and editors read the
schema to learn the format. The api's `AutomationSchema` and the schema role of its document records
can go.

The grammar gives the structure. Everything else comes from hooks, written in C#. The EBNF gains no
annotation syntax.

## Use

```csharp
[GeneratedYamlSchema(typeof(AutomationParser))]
public static partial class AutomationSchema;

sealed class QuerySchemaHooks(SourceGraph graph, string from) : AutomationSchema.Hooks
{
    public override string? Describe(AutomationSchema.Place place) => place switch
    {
        AutomationSchema.Place.FromSection => "The source the query reads, such as orders.",
        AutomationSchema.Place.FieldsSection => "The columns of the result: a name, then the path or expression it shows.",
        _ => null,
    };

    public override bool IsRequired(AutomationSchema.Place place) =>
        place is AutomationSchema.Place.FromSection or AutomationSchema.Place.FieldsSection;

    // Misshapen only reads a sequence where a mapping goes, so the binder can report it.
    public override bool Includes(AutomationSchema.Place place) => place != AutomationSchema.Place.Misshapen;

    public override JsonObject Value(AutomationSchema.Place place, JsonObject schema) => place switch
    {
        AutomationSchema.Place.FromSection => new() { ["enum"] = new JsonArray(graph.Sources.Select(s => JsonValue.Create(s.Name)).ToArray<JsonNode?>()) },
        AutomationSchema.Place.LimitSection => new() { ["type"] = "integer", ["minimum"] = 1 },
        _ => schema,
    };
}

JsonObject schema = AutomationSchema.Of(AutomationParser.Start.QueryDoc, new QuerySchemaHooks(graph, from: "orders"));
```

A parser with one start gets `Of(hooks)`; with `Starts`, `Of(start, hooks)`. Hooks are optional.

## What is generated

For a class marked `[GeneratedYamlSchema(typeof(Parser))]`, MiniDsl.Yaml's generator writes:

- `Place`: an enum with a value for each production, and for each option of a production's choice
  that isn't a lone reference to another production. An option is named, in this order, by its
  `/*= Name */` comment and the production (`FromSection`), by its quoted key and the production
  (`'run_report'` in `Action` gives `RunReportAction`), or by the production and its number
  (`Owner2`). A name already taken gets a number.
- `Hooks`: an abstract class over `YamlSchemaHooks<Place>`.
- `Of`: builds the schema with a `YamlSchemaWriter<Place>`, calling the hooks at each place.
- `Keys`: the same walk, for the keys of each mapping. See [Keys](#keys).

The generator reads the grammar itself, with MiniDsl's EBNF reader compiled into it, from the file the
parser's lexer names in `[GeneratedYamlLexer]`. MiniDsl core is unchanged.

## What the grammar gives

The schema is for YAML after it is read into JSON values, as an agent or editor sees it. It is draft
2020-12.

| Grammar | Schema |
| --- | --- |
| `E ( NEWLINE E )*`, at the top or inside `INDENT … DEDENT`, where E's options start with `KEY` | `type: object` |
| The same, where E's options don't start with `KEY` | `type: array`, `items`: E's schema |
| A block whose options mix keyed and unkeyed | `anyOf`: the object of the keyed, the array of the others |
| `KEY 'from' V` | property `from`, with V's schema |
| `KEY Name V`, where every keyed option of the block has a terminal key | `additionalProperties`: V's schema |
| `KEY Name V` beside options with quoted keys | a catch-all: `additionalProperties: false` |
| An option that is a lone reference to a production whose options start with `KEY` | that production's options, in the same object |
| A reference to a production that holds `KEY` or `INDENT` | `$ref` to its entry in `$defs` |
| A choice in a value | `anyOf` of its options |
| `V?` | `anyOf`: V's schema, or `null` |
| Anything else: terminals, and productions without `KEY` or `INDENT` | a scalar: `type: [string, number, boolean]` |

Scalars default to any YAML scalar. `limit: 10` reads as the number 10, so a default of `string`
would reject a valid file. A hook narrows a value's schema.

A `$defs` entry is named after its production in snake_case (`FieldValue` is `field_value`), unless
`DefinitionNames = YamlSchemaNaming.Production` keeps the name as the grammar writes it. Two
productions that get the same name are an error, YS003.

`$defs` holds only the productions the finished schema still refers to, so a hook that replaces a
value leaves no unused definition.

## Hooks

```csharp
public abstract class YamlSchemaHooks<TPlace> where TPlace : struct, Enum
{
    public virtual string? Describe(TPlace place) => null;                         // descriptions
    public virtual bool IsRequired(TPlace place) => false;                         // required keys
    public virtual bool Includes(TPlace place) => true;                            // options that only read errors
    public virtual bool? IsCatchAll(TPlace place) => null;                         // overrides the catch-all rule
    public virtual JsonObject Value(TPlace place, JsonObject schema) => schema;    // types, enums, runtime values
}
```

The hooks are keyed by `Place`, so a renamed or removed option breaks the build of the hooks. The
hooks can't drift from the grammar either.

`Value` runs first, then `Describe` adds a description unless the value already has one. A keyed
option's hooks apply to its property's value. A production's hooks apply to its entry in `$defs`, to
a scalar production wherever it is a value, and to a start's whole schema.

A schema with runtime values is built for each request, with a hooks object that holds them.

## Exclusive keys

Some keys of a mapping go one at a time: a step reads a source, a step above it or a join. That is a
fact of the grammar, so it goes on an attribute beside `[GeneratedYamlSchema]`, one for each group:

```csharp
[GeneratedYamlSchema(typeof(AutomationParser))]
[ExclusiveKeys("StepEntry", "source", "step", "join", Required = true)]
[ExclusiveKeys("ReportParamKey", "value", "default", Required = true)]
public static partial class AutomationSchema;
```

A group names a choice production and quoted keys of its options. A key alone would be ambiguous
(`step` can be a key of several mappings), and a path names one place in one kind of document, while a
choice can sit in several. `Required = false`, the default, allows none of the keys.

- **Schema.** The object a group's options are keys of gets `oneOf` a branch `{ "required": [key] }`
  for each key. A group that isn't required gets one more branch, `{ "not": { "anyOf": [...] } }`,
  that has none of them. A mapping with two or more groups gets `allOf` of one `oneOf` each. A key a
  hook leaves out leaves the group.
- **Checking.** `YamlKeys.Check(text)` gives each mapping of a document that breaks a group: a
  `YamlError.TooManyKeys` with the group's keys it has, at the second, or a `YamlError.MissingKey`,
  at the mapping. These read the YAML, not the tree, so a syntax error elsewhere doesn't hide them. A
  key the mapping repeats counts once: the lexer reports it. The language words them.
- Not covered: keys that go together (`last` needs `unit`). Those stay in the binder.

## Keys

The generated `Keys(start, hooks)`, beside `Of(start, hooks)`, gives a `YamlKeys`: the keys the grammar
allows at each mapping of a document. It runs the same walk as `Of`, with the hooks' `Includes` and
`IsCatchAll`, and without their `Value`, so it is the grammar's shape and not a hook's replacement. A
language words its errors from what it gives:

- `Allowed(mappingPath)`: the keys of the mapping at a path such as `steps[1].join`; `""` is the top.
  Null where the grammar has no mapping.
- `Unknown(keyPath, present, allowed)`: an `UnknownName` for a key its mapping doesn't have. `Visible`
  is the mapping's keys, or the language's `allowed`. `Closest` is the one within two edits, and fewer
  edits than it is long, nearest first. `Elsewhere` is the other places the key is allowed, as
  `NamePlace`s:
  - the places that share the longest prefix of the key's path win; more than two as close are too
    many to name, an empty list;
  - a place at the top is `""`, and it alone is named when it is among the closest;
  - a place is written as the grammar has it, `steps[*].join.left`, with `[*]` for any item and `*`
    for any entry of a mapping of names;
  - a place below the mapping, under a key whose exclusive group has another key the mapping has,
    gets that key as `ExcludedBy`;
  - a production inside itself is read twice down one path.
- `UnknownKeyAt(text, offset, syntax)`: a `YamlError.UnknownKey` for the key that starts at an
  offset, after spaces and a sequence's `- `, as a syntax error at a key gives it: its path, the other
  keys its mapping has, read from the text, `Unknown`'s facts, and what the syntax error's reporter
  knew. Null when no key starts there, or the grammar allows the key there.
- `YamlKeys.None`: no grammar, for a document that has none.

A catch-all such as `Unknown ::= KEY Name Node?` with `KeywordsAllowedAs = new[] { "Unknown" }` reads a
key of another mapping too, keywords included: where lookahead can't tell a keyword's own option from
the catch-all, the keyword is its own option's, and any other key is the catch-all's. So a misplaced
key is a binder's error, which `Unknown` can explain, and not a syntax error.

`YamlPaths.KeyAt(text, offset)` and `YamlPaths.Keys(text, mappingPath)` give the key at an offset and a
mapping's keys, read from the text.

## Errors in a compile

Every error MiniDsl.Yaml reports carries a `YamlError` as its problem's `Detail`, a case for each
mistake, so a language can word each its own way. MiniDsl's [GeneratedCompiler] with `Error` turns a
problem into the language's own error in `ErrorOf`, from its `Detail`.

- **The lexer**: `Unreadable` (YAML the reader stops at, with its reason), `ManyDocuments`,
  `DuplicateKey` and `Alias`.
- **What SharpYaml can't read**: SharpYaml's scanner and parser say what stopped them only in a fixed
  set of messages, with a position and no code. `YamlReasons` maps each message, word for word, to a
  case that derives from `Unreadable`, so an arm for `Unreadable` still matches them all:
  `TabIndentation`, `UnclosedFlow` (`Kind`, and `Open`, the bracket, found by reading the text up to
  where SharpYaml gave up, since it reports the end), `UnclosedQuote` (`Quote`, `Open`), `BadEscape`,
  `MisplacedIndicator` (`:`, `-` or `?`), `ExpectedItem`, `ExpectedKey`, `MissingColon`,
  `InvalidCharacter`, `CommentWithoutSpace` and `NotIndented`. The messages about YAML a language
  rarely uses (directives, tags, anchors, block scalar headers, document markers, an empty node in a
  flow) have no case: they, and any message it doesn't know, are a plain `Unreadable`. A case is what SharpYaml found, which isn't always the mistake: a key indented deeper
  than its siblings is a misplaced `:`, and one indented less in a sequence's item is an
  `ExpectedItem`. `YamlReasonsTests` fails when SharpYaml no longer has a mapped message. A problem the language's `LexRange` reports keeps its own `Detail`.
- **`CheckKeys(text, keys, problems)`**, written on the lexer, for the compiler's `Check`, which runs
  after the parse and before binding:
  - a syntax error at a key its mapping doesn't allow is replaced, in place, by the same error with a
    `YamlError.UnknownKey` as its `Detail`, which keeps the parser's `Diagnostic` as `Syntax`. A syntax
    error at a key the mapping allows stays the parser's;
  - each mapping that breaks an exclusive group is a semantic error with a `TooManyKeys` or a
    `MissingKey`.
- Each case has a `Message`, the words the problem has. A language that words its own uses the case's
  facts instead.
- The keys are the compile's: `CheckKeys` takes a `YamlKeys`, which the compiler's input carries, so
  hooks that depend on the caller, such as a source graph's paths, shape them.

## Errors

- **YS001:** the parser's lexer isn't marked `[GeneratedYamlLexer]` with `KEY` among its
  `ExtraTerminals`. Without `KEY`, nothing tells a mapping from a sequence.
- **YS002:** the grammar file is missing or can't be read.
- **YS004:** an `[ExclusiveKeys]` production isn't a choice of options with quoted keys, a key isn't
  one of its quoted keys, or it names no keys.

## Package

MiniDsl.Yaml gains no dependency: SharpYaml already brings System.Text.Json to netstandard2.0.

## Not covered

- Key order and duplicate keys: the grammar allows keys in any order, and JSON Schema can't express
  "each key once" beyond what objects already mean.
- What the binder checks, such as a name that must exist in another section. A hook can add those that
  depend on runtime values, as the query paths do.
- Expressions inside values: their syntax is only a scalar in the schema. A hook can add a `pattern`.
