using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>
    /// The JSON Schema MiniDsl.Yaml's generator writes from tasks.ebnf, and what hooks add to it.
    /// A scalar is any YAML scalar, S here.
    /// </summary>
    public class YamlSchemaTests
    {
        private const string S = """{"type":["string","number","boolean"]}""";

        private static JsonObject Task(TaskSchema.Hooks? hooks = null) => TaskSchema.Of(TaskParser.Start.TaskDoc, hooks);

        private static string At(JsonObject schema, string path)
        {
            JsonNode? node = schema;
            foreach (var part in path.Split('.'))
            {
                node = node![part];
            }

            return node!.ToJsonString();
        }

        [Fact]
        public void Gives_a_mapping_of_quoted_keys_an_object_that_allows_no_others()
        {
            var schema = Task();
            Assert.Equal("https://json-schema.org/draft/2020-12/schema", At(schema, "$schema").Trim('"'));
            Assert.Equal("\"object\"", At(schema, "type"));
            Assert.Equal(S, At(schema, "properties.name"));
            Assert.Equal("false", At(schema, "additionalProperties"));
        }

        [Fact]
        public void Gives_a_sequence_an_array()
        {
            Assert.Equal($$$"""{"type":"array","items":{{{S}}}}""", At(Task(), "properties.steps"));
        }

        [Fact]
        public void Gives_a_block_of_keyed_and_unkeyed_items_an_object_or_an_array()
        {
            Assert.Equal(
                $$$"""{"anyOf":[{"type":"object","properties":{"from":{{{S}}},"to":{{{S}}}},"additionalProperties":false},{"type":"array","items":{{{S}}}}]}""",
                At(Task(), "properties.range"));
        }

        [Fact]
        public void Gives_a_mapping_whose_keys_are_a_terminal_any_key()
        {
            Assert.Equal($$$"""{"type":"object","additionalProperties":{"anyOf":[{{{S}}},{"type":"null"}]}}""", At(Task(), "properties.labels"));
        }

        [Fact]
        public void Names_definitions_as_the_productions_when_asked()
        {
            var schema = TaskProductionSchema.Of(TaskParser.Start.TaskDoc);
            Assert.Equal("""{"$ref":"#/$defs/Owner"}""", At(schema, "properties.owner"));
            Assert.Equal($$$"""{"anyOf":[{{{S}}},{"$ref":"#/$defs/Misshapen"}]}""", At(schema, "$defs.Owner"));
        }

        [Fact]
        public void Refers_to_a_production_with_structure()
        {
            var schema = Task();
            Assert.Equal("""{"$ref":"#/$defs/owner"}""", At(schema, "properties.owner"));
            Assert.Equal($$$"""{"anyOf":[{{{S}}},{"$ref":"#/$defs/misshapen"}]}""", At(schema, "$defs.owner"));
        }

        /// <summary>A production inside itself, through a block of either kind, refers to itself.</summary>
        [Fact]
        public void Refers_to_a_production_inside_itself()
        {
            var schema = Task();
            Assert.Equal("""{"$ref":"#/$defs/note"}""", At(schema, "properties.note"));
            Assert.Equal(
                $$$"""{"anyOf":[{{{S}}},{"anyOf":[{"type":"object","additionalProperties":{"anyOf":[{"$ref":"#/$defs/note"},{"type":"null"}]}},{"type":"array","items":{"$ref":"#/$defs/note"}}]}]}""",
                At(schema, "$defs.note"));
        }

        [Fact]
        public void Gives_each_start_its_own_schema_and_reuses_a_start_inside_another()
        {
            var plan = TaskSchema.Of(TaskParser.Start.PlanDoc);
            Assert.Equal("""{"$ref":"#/$defs/task_doc"}""", At(plan, "properties.task"));
            Assert.Equal("""{"$ref":"#/$defs/task_doc"}""", At(plan, "properties.then"));
            Assert.Equal("\"object\"", At(plan, "$defs.task_doc.type"));
        }

        [Fact]
        public void Adds_what_the_hooks_give()
        {
            var schema = Task(new Hooks());
            Assert.Equal($$$"""{"enum":["ana","bo"],"description":"Who does the task."}""", At(schema, "properties.owner"));
            Assert.Equal("""["name"]""", At(schema, "required"));
            Assert.Equal("\"The name of the task.\"", At(schema, "properties.name.description"));
            Assert.Null(schema["$defs"]!["Owner"]);
        }

        [Fact]
        public void Hooks_a_production_whose_choice_gives_the_items_of_a_sequence()
        {
            // Item ::= Word | KEY 'from' Word | KEY 'to' Word: its unkeyed option is what range's items are.
            var range = Task(new ItemHooks())["properties"]!["range"]!.ToJsonString();
            Assert.Contains("""{"type":"array","items":{"enum":["mon","tue"],"description":"A day."}}""", range);
        }

        [Fact]
        public void Leaves_out_a_place_the_hooks_exclude()
        {
            Assert.Equal(S, At(Task(new WithoutMisshapen()), "$defs.owner"));
        }

        [Fact]
        public void Allows_any_key_where_the_hooks_say_a_terminal_key_is_no_catch_all()
        {
            Assert.Equal($$$"""{"anyOf":[{{{S}}},{"type":"null"}]}""", At(Task(new NoCatchAll()), "additionalProperties"));
        }

        [Fact]
        public void Reports_a_parser_whose_lexer_marks_no_keys()
        {
            const string source = """
                using MiniDsl;
                using MiniDsl.Yaml;

                namespace Demo
                {
                    [GeneratedYamlLexer("shop.ebnf", ExtraTerminals = new[] { "Word" })]
                    public static partial class ShopLexer { }

                    [GeneratedParser(typeof(ShopLexer))]
                    public static partial class ShopParser
                    {
                        private static partial string? ExpectedLabel(Expectation at) => null;
                        private static partial string? FoundLabel(ShopLexer.Token token) => null;
                    }

                    [GeneratedYamlSchema(typeof(ShopParser))]
                    public static partial class ShopSchema { }
                }
                """;
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var references = ((string)System.AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", System.StringComparison.Ordinal) || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll")
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .Append(MetadataReference.CreateFromFile(typeof(YamlLexer).Assembly.Location));
            var compilation = CSharpCompilation.Create("Schema", new[] { CSharpSyntaxTree.ParseText(source, parse) }, references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(
                    new[] { new ParserGenerator().AsSourceGenerator(), new MiniDsl.Yaml.Generator.YamlLexGenerator().AsSourceGenerator(), new MiniDsl.Yaml.Generator.YamlSchemaGenerator().AsSourceGenerator() },
                    ImmutableArray.Create<AdditionalText>(new Grammar("/demo/shop.ebnf", "Shop ::= Entry ( NEWLINE Entry )*\nEntry ::= 'name' Word\nWord ::= [a-z]+\n")),
                    parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
            Assert.Equal(
                new[] { "YS001: ShopSchema's parser, global::Demo.ShopParser, must read the tokens of a lexer marked [GeneratedYamlLexer] with KEY among its ExtraTerminals" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        private sealed class Grammar : AdditionalText
        {
            private readonly string _text;

            public Grammar(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }

        private sealed class Hooks : TaskSchema.Hooks
        {
            public override string? Describe(TaskSchema.Place place) => place switch
            {
                TaskSchema.Place.NameTaskKey => "The name of the task.",
                TaskSchema.Place.OwnerTaskKey => "Who does the task.",
                _ => null,
            };

            public override bool IsRequired(TaskSchema.Place place) => place == TaskSchema.Place.NameTaskKey;

            public override JsonObject Value(TaskSchema.Place place, JsonObject schema) => place switch
            {
                TaskSchema.Place.OwnerTaskKey => new JsonObject { ["enum"] = new JsonArray("ana", "bo") },
                _ => schema,
            };
        }

        private sealed class ItemHooks : TaskSchema.Hooks
        {
            public override string? Describe(TaskSchema.Place place) => place == TaskSchema.Place.Item ? "A day." : null;

            public override JsonObject Value(TaskSchema.Place place, JsonObject schema) =>
                place == TaskSchema.Place.Item ? new JsonObject { ["enum"] = new JsonArray("mon", "tue") } : schema;
        }

        private sealed class WithoutMisshapen : TaskSchema.Hooks
        {
            public override bool Includes(TaskSchema.Place place) => place != TaskSchema.Place.Misshapen;
        }

        private sealed class NoCatchAll : TaskSchema.Hooks
        {
            public override bool? IsCatchAll(TaskSchema.Place place) => place == TaskSchema.Place.Unknown ? false : null;
        }
    }
}
