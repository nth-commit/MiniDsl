# JSON Schema from a MiniDsl.Yaml grammar

Status: built. `GeneratedYamlSchemaAttribute`, `YamlSchemaHooks`, `YamlSchemaWriter` and
`YamlSchemaGenerator` in MiniDsl.Yaml; tests in `YamlSchemaTests` and `YamlCalcSampleTests`.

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

## Errors

- **YS001:** the parser's lexer isn't marked `[GeneratedYamlLexer]` with `KEY` among its
  `ExtraTerminals`. Without `KEY`, nothing tells a mapping from a sequence.
- **YS002:** the grammar file is missing or can't be read.

## Package

MiniDsl.Yaml gains no dependency: SharpYaml already brings System.Text.Json to netstandard2.0.

## Not covered

- Key order and duplicate keys: the grammar allows keys in any order, and JSON Schema can't express
  "each key once" beyond what objects already mean.
- What the binder checks, such as a name that must exist in another section. A hook can add those that
  depend on runtime values, as the query paths do.
- Expressions inside values: their syntax is only a scalar in the schema. A hook can add a `pattern`.
