using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>A lexer whose grammar is a JSON Schema: what MiniDsl and YamlLexGenerator write for it, compiled and run.</summary>
    public class SchemaGeneratorTests
    {
        /// <summary>A language of the schema, whose Show gives <c>EXPRESSION</c> of the document's view, and the problems.</summary>
        private const string Language = """
            using System.Linq;
            using System.Collections.Generic;
            using MiniDsl;
            using MiniDsl.Yaml;

            namespace Demo
            {
                [GeneratedYamlLexer("doc.schema.json"LEXER)]
                public static partial class DocLexer { }

                [GeneratedParser(typeof(DocLexer)PARSER)]
                public static partial class DocParser
                {
                    LABELS
                    private static partial string? ErrorMessage(SchemaError error) => null;
                }

                [GeneratedCompiler(typeof(DocParser)COMPILER)]
                public static partial class DocCompiler
                {
                    BINDS
                    public static string Show(string text)
                    {
                        var compiled = Compile(text);
                        var doc = compiled.Syntax;
                        IEnumerable<string> shown = new string[] { EXPRESSION };
                        return string.Join("\n", shown.Concat(compiled.Problems.Select(p => $"{p.Span.Start} {p.Stage}: {p.Message}")));
                    }

                    public static string Expected(string text, int offset) => string.Join(" ", ExpectedAt(text, offset));
                }
            }
            """;

        private const string Labels = """
            private static partial string? ExpectedLabel(Expectation at) => at is DocLexer.TokenKind.Name ? "a name" : null;
            private static partial string? FoundLabel(DocLexer.Token token) => null;
            """;

        private const string Grammar = """
            Sum  ::= Atom ( '+' Atom )*
            Atom ::= Name | Number | '(' Sum ')'
            Order ::= Name ( 'up' | 'down' )?

            Name   ::= [a-z]+
            Number ::= [0-9]+
            """;

        // ------------------------------------------------------------ what a schema gives

        [Fact]
        public void A_schema_needs_no_grammar()
        {
            var language = Run(
                """
                {
                  "type": "object",
                  "properties": {
                    "name": { "type": "string" },
                    "when": { "enum": ["on-create", "on-update", "<="] },
                    "limit": { "type": "integer", "minimum": 1 }
                  },
                  "required": ["name"],
                  "additionalProperties": false
                }
                """,
                "doc.Name?.Text ?? \"-\", doc.When?.Value.ToString() ?? \"-\", doc.Limit?.Text ?? \"-\"");
            Assert.Equal("a\nOnUpdate\n3", language.Show("name: a\nwhen: on-update\nlimit: 3\n"));
            Assert.Equal("a\nLessThanEquals\n-", language.Show("name: a\nwhen: <=\n"));
            Assert.Equal("-\n\n-\n0 Semantic: The key 'name' is missing\n6 Semantic: 'x' isn't one of on-create, on-update, <=", language.Show("when: x\n"));
            Assert.Equal("'on-create' 'on-update' '<='", language.Expected("when: o", 7));
        }

        [Fact]
        public void An_array_or_a_map_as_an_item_or_a_branch_is_a_node_of_its_own()
        {
            var language = Run(
                """
                {
                  "type": "object",
                  "properties": {
                    "grid": { "type": "array", "items": { "type": "array", "items": { "type": "integer" } } },
                    "to": { "anyOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }, { "type": "object", "additionalProperties": { "type": "string" } }] },
                    "tags": { "$ref": "#/$defs/Tags" },
                    "more": { "type": "array", "items": { "$ref": "#/$defs/Tags" } }
                  },
                  "additionalProperties": false,
                  "$defs": { "Tags": { "type": "array", "items": { "type": "string" } } }
                }
                """,
                """
                string.Join("/", doc.Grid.Select(row => string.Join(",", row.Items.Select(i => i.Text)))),
                doc.To switch
                {
                    { } to => to switch
                    {
                        DocParser.ScalarToken one => one.Text,
                        DocParser.DocToListSyntax list => "[" + string.Join(",", list.Items.Select(i => i.Text)) + "]",
                        DocParser.DocToMapSyntax map => "{" + string.Join(",", map.Entries.Select(e => e.Key?.Text + "=" + e.Value?.Text)) + "}",
                    },
                    null => "-",
                },
                string.Join(",", doc.Tags.Select(t => t.Text)) + "|" + string.Join("/", doc.More.Select(m => m.Items.Count))
                """);
            Assert.Equal("1,2/3\nx\na,b|1/2", language.Show("grid: [[1, 2], [3]]\nto: x\ntags: [a, b]\nmore: [[c], [d, e]]\n"));
            Assert.Equal("\n[x,y]\n|", language.Show("to:\n  - x\n  - y\n"));
            Assert.Equal("\n{a b=1}\n|", language.Show("to: {a b: 1}\n"));
            Assert.Equal("1\n-\n|\n12 Semantic: Expected a sequence, found '2'", language.Show("grid: [[1], 2]\n"));
        }

        [Fact]
        public void Each_scalar_starts_at_the_production_its_pointer_names()
        {
            var language = Run(
                """
                {
                  "type": "object",
                  "properties": {
                    "total": { "$ebnf": "Sum" },
                    "sort": { "type": "array", "items": { "$ebnf": "Order" } },
                    "by": { "$ebnf": "Name" }
                  },
                  "additionalProperties": false
                }
                """,
                "doc.Total?.Node.Words() ?? \"-\", string.Join(\"/\", doc.Sort.Select(o => o.Node.Words())), doc.By?.Text ?? \"-\"",
                Labels);
            Assert.Equal("a + 1\nx down/y\nz", language.Show("total: a + 1\nsort: [x down, y]\nby: z\n"));
            Assert.Equal("a b\nx\n-\n9 Syntax: Expected the end of the value, found Name 'b'", language.Show("total: a b\nsort: [x]\n").Replace("'+' or ", ""));
            Assert.Equal("-\n\n-\n4 Syntax: Expected a name, found '3'", language.Show("by: 3\n"));
            Assert.Equal("Name Number '('", language.Expected("total: x", 7));
            Assert.Equal("Name", language.Expected("sort: [x", 7));
        }

        [Fact]
        public void The_readmes_example_builds()
        {
            var readme = File.ReadAllText(Path.Combine(Root(), "src", "MiniDsl.Yaml", "README.md"));
            var start = readme.IndexOf("```json\n", readme.IndexOf("## Use", System.StringComparison.Ordinal), System.StringComparison.Ordinal) + 8;
            var schema = readme.Substring(start, readme.IndexOf("```", start, System.StringComparison.Ordinal) - start)
                .Replace("\"Calc\"", "\"Doc\"").Replace("\"Expression\"", "\"Sum\"");
            var language = Run(schema, "string.Join(\",\", doc.Let.Select(e => e.Name?.Text + \"=\" + e.Value?.Node.Words())), doc.Round?.Value.ToString() ?? \"-\"", Labels);
            Assert.Equal("a=1 + 2,b=a\nUp", language.Show("let:\n  a: 1 + 2\n  b: a\nround: up\n"));

            static string Root([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
        }

        [Fact]
        public void A_production_only_a_later_pointer_reaches_can_only_nest_so_deep()
        {
            var language = Run(
                """
                {
                  "type": "object",
                  "properties": { "sort": { "$ebnf": "Order" }, "total": { "$ebnf": "Sum" } },
                  "additionalProperties": false
                }
                """,
                "\"\"",
                Labels);
            var deep = "total: " + new string('(', 5000) + "1" + new string(')', 5000) + "\n";
            Assert.Contains("Syntax: ", language.Show(deep));
        }

        [Fact]
        public void A_key_can_be_a_keyword_where_KeywordsAllowedAs_lets_it()
        {
            const string schema = """
                {
                  "type": "object",
                  "properties": {
                    "let": { "type": "object", "propertyNames": { "$ebnf": "Name" }, "additionalProperties": { "$ebnf": "Order" } }
                  },
                  "additionalProperties": false
                }
                """;
            const string names = "string.Join(\",\", doc.Let.Select(e => e.Name?.Text ?? \"-\"))";
            Assert.Equal("-,a\n7 Syntax: Expected a name, found 'up'", Run(schema, names, Labels).Show("let:\n  up: x\n  a: y\n"));
            Assert.Equal("up,a", Run(schema, names, Labels, parser: ", KeywordsAllowedAs = new[] { \"Name\" }").Show("let:\n  up: x\n  a: y\n"));
        }

        [Fact]
        public void Names_that_a_view_or_the_parser_has_dont_clash()
        {
            // Members every view has, a property named as its own type, a definition named as a property's kind, and a language's own Action and List.
            var language = Run(
                """
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "from": { "type": "string" },
                    "kind": { "$ref": "#/$defs/Kind-name" },
                    "action": { "$ref": "#/$defs/DocAction" },
                    "class": { "enum": ["new", "2d"] },
                    "list": { "anyOf": [{ "type": "string" }, { "$ref": "#/$defs/Items" }] }
                  },
                  "additionalProperties": false,
                  "$defs": {
                    "Kind-name": { "enum": ["a"] },
                    "DocAction": { "type": "object", "properties": { "enumerable": { "title": "Action", "enum": ["x"] } }, "additionalProperties": false },
                    "Items": { "type": "object", "properties": { "items": { "title": "Reference", "enum": ["y"] } }, "additionalProperties": false }
                  }
                }
                """,
                "doc.NodeProperty?.Text ?? \"\", doc.From?.Text ?? \"\", doc.Action?.Enumerable?.Value.ToString() ?? \"\", doc.Class?.Value.ToString() ?? \"\"",
                extra: "public class Action { } public class List { } public class Enumerable { } public class Problems { }");
            Assert.Equal("n\nf\nX\n_2d", language.Show("node: n\nfrom: f\naction: {enumerable: x}\nclass: 2d\n"));
        }

        [Fact]
        public void A_schemas_nodes_can_be_binding_units()
        {
            var language = Run(
                """
                {
                  "type": "object",
                  "properties": { "steps": { "type": "array", "items": { "anyOf": [{ "$ref": "#/$defs/Step" }, { "type": "string" }] } } },
                  "additionalProperties": false,
                  "$defs": { "Step": { "type": "object", "properties": { "run": { "type": "string" } }, "required": ["run"], "additionalProperties": false } }
                }
                """,
                "Compile<string>(text, true).Value ?? \"-\"",
                compiler: ", Binds = typeof(string), BindingUnits = new[] { \"Doc\", \"Step\" }",
                binds: """
                    private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
                    {
                        DocParser.DocSyntax doc => Bound.All(doc.Steps, step => step switch
                        {
                            DocParser.StepSyntax s => binding.Read<string>(s),
                            DocParser.ScalarToken text => Bound<string>.Of(text.Text),
                        }).Select(all => string.Join("+", all)),
                        DocParser.StepSyntax step => step.Run is { Text: not "bad" } run ? Bound<string>.Of("run " + run.Text) : Bound<string>.Error(step.Node.Span, "bad step"),
                    };
                    """);
            Assert.Equal("run a+b", language.Show("steps:\n  - run: a\n  - b\n"));
        }

        [Theory]
        [InlineData(false, "total: a + 1\n", "a + 1")]
        [InlineData(false, "total:\n", "-")]
        [InlineData(true, "total:\n", "\n6 Syntax: Expected a name, Number or '(', found the end of the value")]
        public void A_parser_can_take_a_schemas_lexer_from_another_assembly(bool strict, string text, string expected)
        {
            const string schema = """
                {
                  "type": "object",
                  "properties": { "total": { "$ebnf": "Sum" } },
                  "additionalProperties": false
                }
                """;
            var source = Source("doc.Total?.Node.Words() ?? \"-\"", Labels, strict: strict);
            var split = source.IndexOf("[GeneratedParser", System.StringComparison.Ordinal);
            var lexer = Generate(source.Substring(0, split) + "}", schema, Grammar);
            Assert.Empty(lexer.Diagnostics.Select(d => d.ToString()));
            using var stream = new MemoryStream();
            var emit = lexer.Compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            var parser = Generate("using System.Linq; using System.Collections.Generic; using MiniDsl; using MiniDsl.Yaml; namespace Demo { " + source.Substring(split), null, null, MetadataReference.CreateFromImage(stream.ToArray()));
            Assert.Empty(parser.Diagnostics.Select(d => d.ToString()));
            Assert.Equal(expected, new Runner(parser.Compilation, stream.ToArray()).Show(text));
        }

        // ------------------------------------------------------------ roots

        /// <summary>A report can hold a query, and only a report has a column. Unused isn't one of a document's.</summary>
        private const string ManyRoots = """
            {
              "title": "Automation",
              "$defs": {
                "Query": {
                  "type": "object",
                  "properties": { "steps": { "type": "array", "items": { "$ref": "#/$defs/Step" }, "minItems": 1 } },
                  "required": ["steps"],
                  "additionalProperties": false
                },
                "Report": {
                  "type": "object",
                  "properties": { "query": { "anyOf": [{ "type": "string" }, { "$ref": "#/$defs/Query" }] }, "column": { "$ebnf": "Order" } },
                  "required": ["query"],
                  "additionalProperties": false
                },
                "Step": { "type": "object", "properties": { "total": { "$ebnf": "Sum" } }, "required": ["total"], "additionalProperties": false },
                "Names": { "type": "array", "items": { "type": "string" } },
                "Unused": { "allOf": [] }
              }
            }
            """;

        /// <summary>A language whose text is a report when it starts with #r, and a query otherwise.</summary>
        private static string Rooted(string expression, string compiler = "", string binds = "", string roots = "\"Query\", \"Report\"") =>
            Source(expression, Labels, ", Roots = new[] { " + roots + " }", compiler, binds)
                .Replace("Compile(text);", "Compile(text, RootOf(text));")
                .Replace("ExpectedAt(text, offset))", "DocParser.ExpectedAt(text, offset, RootOf(text)))")
                .Replace("public static string Show", "private static DocParser.Root RootOf(string text) => text.StartsWith(\"#r\") ? DocParser.Root.Report : DocParser.Root.Query;\n        public static string Show");

        private static Runner RunRooted(string source, string schema = ManyRoots)
        {
            var (compilation, diagnostics) = Generate(source, schema, Grammar);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            return new Runner(compilation);
        }

        [Fact]
        public void One_parser_reads_each_root_of_a_schema()
        {
            var language = RunRooted(Rooted("""
                doc switch
                {
                    DocParser.QuerySyntax query => "query " + Totals(query),
                    DocParser.ReportSyntax { Query: DocParser.QuerySyntax query } report => "report " + Totals(query) + " " + report.Column?.Node.Words(),
                    DocParser.ReportSyntax report => "report " + report.Query?.Value,
                    _ => "other",
                }
                """,
                binds: "private static string Totals(DocParser.QuerySyntax query) => string.Join(\",\", query.Steps.Select(s => s.Total?.Node.Words()));"));
            Assert.Equal("query a + 1,b", language.Show("steps: [{total: a + 1}, {total: b}]\n"));
            Assert.Equal("report a + 1 b up", language.Show("#r\nquery:\n  steps: [{total: a + 1}]\ncolumn: b up\n"));
            Assert.Equal("report saved", language.Show("#r\nquery: saved\n"));
        }

        [Fact]
        public void A_root_has_its_own_errors_and_completions()
        {
            var language = RunRooted(Rooted(""));
            Assert.Equal("0 Semantic: Unknown key 'query'\n0 Semantic: The key 'steps' is missing", language.Show("query: saved\n"));
            Assert.Equal("3 Semantic: Unknown key 'steps'\n3 Semantic: The key 'query' is missing", language.Show("#r\nsteps: []\n"));
            Assert.Equal("'steps'", language.Expected("x: 1\n", 0));
            Assert.Equal("'query' 'column'", language.Expected("#r\nx: 1\n", 3));
            Assert.Equal("Name Number '('", language.Expected("steps: [{total: a + b}]\n", 20));
        }

        [Fact]
        public void A_compiler_gives_each_root_its_own_result()
        {
            var source = Source("Compile(text, Roots.Query).Value.ToString(), CompileAny(text, Roots.Report, true).Value.Value?.ToString() ?? \"-\"", Labels,
                ", Roots = new[] { \"Query\", \"Report\" }",
                ", Binds = typeof(object), BindingUnits = new[] { \"Query\", \"Report\" }",
                """
                private static partial Bound<object> Process(BindingUnit unit, Binding binding) => unit switch
                {
                    DocParser.QuerySyntax query => Bound<object>.Of(query.Steps.Count),
                    DocParser.ReportSyntax { Query: DocParser.QuerySyntax query } => binding.Read<int>(query).Select(steps => (object)("report of " + steps)),
                    DocParser.ReportSyntax => Bound<object>.Of("report"),
                };
                """)
                .Replace("[GeneratedCompiler(", "[GeneratedCompilerRoot(\"Query\", typeof(int))]\n    [GeneratedCompilerRoot(\"Report\", typeof(string))]\n    [GeneratedCompiler(")
                .Replace("compiled.Problems.Select", "compiled.Problems.Take(0).Select");
            var language = RunRooted(source);
            Assert.Equal("2\n-", language.Show("steps: [{total: a}, {total: b}]\n"));
            Assert.Equal("0\nreport of 1", language.Show("query: {steps: [{total: a}]}\n"));
        }

        [Fact]
        public void One_root_needs_no_choice()
        {
            var language = RunRooted(Source("doc.Steps.Count.ToString()", Labels, ", Roots = new[] { \"Query\" }"));
            Assert.Equal("1", language.Show("steps: [{total: a}]\n"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{}\n")]
        [InlineData("# nothing yet\n")]
        public void A_text_with_no_keys_lacks_the_ones_the_document_needs(string text)
        {
            var language = RunRooted(Source("\"\"", Labels, ", Roots = new[] { \"Query\" }"));
            Assert.EndsWith("Semantic: The key 'steps' is missing", language.Show(text));
        }

        [Fact]
        public void A_schema_that_is_a_document_can_be_one_of_the_roots()
        {
            var schema = Expand("PROPS\"part\": { \"$ref\": \"#/$defs/part_of\" }END").TrimEnd().TrimEnd('}')
                + ", \"$defs\": { \"part_of\": { \"type\": \"object\", \"additionalProperties\": false, \"properties\": { \"a\": { \"$ebnf\": \"Sum\" } } } } }";
            var source = Source("CompileAs(DocParser.Root.Doc, \"part: {a: x}\"), CompileAs(DocParser.Root.PartOf, \"a: x\"), CompileAs(DocParser.Root.PartOf, \"part: x\")", Labels,
                ", Roots = new[] { \"Doc\", \"PartOf\" }", binds: "private static string CompileAs(DocParser.Root root, string text) => Compile(text, root).Problems.Count + \" \" + Compile(text, root).Syntax.Node.Kind;");
            Assert.Equal("0 Doc\n0 PartOf\n1 PartOf", RunRooted(source, schema).Show(""));
        }

        [Fact]
        public void A_parser_can_take_several_roots_from_a_lexer_in_another_assembly()
        {
            var source = Rooted("doc.Node.Kind.ToString()");
            var split = source.IndexOf("[GeneratedParser", System.StringComparison.Ordinal);
            var lexer = Generate(source.Substring(0, split) + "}", ManyRoots, Grammar);
            Assert.Empty(lexer.Diagnostics.Select(d => d.ToString()));
            using var stream = new MemoryStream();
            Assert.True(lexer.Compilation.Emit(stream).Success);
            var parser = Generate("using System.Linq; using System.Collections.Generic; using MiniDsl; using MiniDsl.Yaml; namespace Demo { " + source.Substring(split), null, null, MetadataReference.CreateFromImage(stream.ToArray()));
            Assert.Empty(parser.Diagnostics.Select(d => d.ToString()));
            var language = new Runner(parser.Compilation, stream.ToArray());
            Assert.Equal("Query", language.Show("steps: [{total: a}]\n"));
            Assert.Equal("Report", language.Show("#r\nquery: a\n"));
        }

        [Theory]
        [InlineData("", "PG037: doc.schema.json has only $defs, so DocParser needs to know which are documents: name them in Roots at 'the class'")]
        [InlineData(", Roots = new[] { \"Query\", \"Reports\", \"Automation\" }", "PG036: Roots names Reports and Automation, not in the $defs of doc.schema.json at 'the class'")]
        [InlineData(", Roots = new[] { \"Names\" }", "PG033: doc.schema.json: Names is one of the parser's Roots, so it must be an object with properties at '{ \"type\": \"array\", \"items\": { \"type\": \"string\" } }'")]
        [InlineData(", Roots = new[] { \"Query\", \"Unused\" }", "PG033: doc.schema.json: \"allOf\" isn't supported at '\"allOf\"'")]
        public void Reports_roots_the_schema_cant_give(string parser, string expected) => Assert.Equal(expected, Problems(ManyRoots, parser));

        [Fact]
        public void Reports_a_production_named_where_the_lexer_cant_know_the_roots()
        {
            Assert.Equal("PG033: doc.schema.json: doc.ebnf has no production Summ at '\"Summ\"'", Problems(ManyRoots.Replace("\"Sum\"", "\"Summ\""), ", Roots = new[] { \"Report\" }"));
        }

        [Fact]
        public void Reports_a_root_with_no_result_and_a_result_with_no_root()
        {
            var source = Source("\"\"", Labels, ", Roots = new[] { \"Query\", \"Report\" }", ", Binds = typeof(object)")
                .Replace("[GeneratedCompiler(", "[GeneratedCompilerRoot(\"Query\", typeof(int))]\n    [GeneratedCompilerRoot(\"Step\", typeof(int))]\n    [GeneratedCompiler(");
            Assert.Equal(
                new[]
                {
                    "PG027: [GeneratedCompilerRoot] names Step, which isn't one of the parser's Roots",
                    "PG028: The parser's root Report has no [GeneratedCompilerRoot]; give each root one, or none",
                },
                Generate(source, ManyRoots, Grammar).Diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        // ------------------------------------------------------------ types and limits

        /// <summary>The languages of <see cref="Checks_types_and_limits"/>, since cases share a schema and each takes a while to compile.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Runner> Languages = new System.Collections.Concurrent.ConcurrentDictionary<string, Runner>();

        /// <summary>Each value of <c>a</c>, with the message it gets, or nothing when it fits.</summary>
        [Theory]
        [InlineData("{ \"type\": \"integer\" }", "3; -3; +3; 1.0; 1e3; 0x1F; 0o17; 99999999999999999999999999999999999999", "")]
        [InlineData("{ \"type\": \"integer\" }", "1.5; x; true; 1_000; 1e-30; .inf; 3 4", "'{0}' isn't an integer")]
        [InlineData("{ \"type\": \"integer\" }", "\"3\"; '3'", "'3' in quotes is text, so it isn't an integer")]
        [InlineData("{ \"type\": \"integer\" }", "'x'", "'x' isn't an integer")]
        [InlineData("{ \"type\": \"integer\" }", "~; null", "'{0}' isn't an integer")]
        [InlineData("{ \"type\": \"integer\" }", "", "Expected an integer, found nothing")]
        [InlineData("{ \"type\": \"integer\" }", "[1]", "Expected an integer, found a sequence")]
        [InlineData("{ \"type\": \"number\" }", "3; 1.5; .5; 5.; -1.5e-3; 1e400", "")]
        [InlineData("{ \"type\": \"number\" }", "x; .nan; 1.2.3; ٣", "'{0}' isn't a number")]
        [InlineData("{ \"type\": \"boolean\" }", "true; False", "")]
        [InlineData("{ \"type\": \"boolean\" }", "yes; 1", "'{0}' isn't true or false")]
        [InlineData("{ \"type\": \"null\" }", "; ~; null; Null", "")]
        [InlineData("{ \"type\": \"null\" }", "x", "'{0}' isn't empty")]
        [InlineData("{ \"type\": \"string\" }", "x; 3; true; '3'; ''; null", "")]
        [InlineData("{ \"type\": \"string\" }", "", "Expected a value, found nothing")]
        [InlineData("{ \"type\": [\"string\", \"null\"] }", "x; ; ~", "")]
        [InlineData("{ \"type\": [\"integer\", \"null\"], \"minimum\": 1 }", "1; ; ~", "")]
        [InlineData("{ \"type\": [\"integer\", \"null\"], \"minimum\": 1 }", "x", "'x' isn't an integer or empty")]
        [InlineData("{ \"type\": [\"integer\", \"null\"], \"minimum\": 1 }", "0; -5", "'{0}' must be at least 1")]
        [InlineData("{ \"type\": \"number\", \"maximum\": 1.50 }", "1.5; -3; -1e400", "")]
        [InlineData("{ \"type\": \"number\", \"maximum\": 1.50 }", "1.51; 1e400; 0xFF", "'{0}' must be at most 1.50")]
        [InlineData("{ \"type\": \"number\", \"exclusiveMinimum\": 0, \"exclusiveMaximum\": 1 }", "0.5; 1e-30", "")]
        [InlineData("{ \"type\": \"number\", \"exclusiveMinimum\": 0, \"exclusiveMaximum\": 1 }", "0; -0", "'{0}' must be more than 0")]
        [InlineData("{ \"type\": \"number\", \"exclusiveMinimum\": 0, \"exclusiveMaximum\": 1 }", "1; 1.0", "'{0}' must be less than 1")]
        [InlineData("{ \"type\": \"number\", \"multipleOf\": 0.1 }", "0.3; 7; 0", "")]
        [InlineData("{ \"type\": \"number\", \"multipleOf\": 0.1 }", "0.35", "'0.35' must be a multiple of 0.1")]
        [InlineData("{ \"type\": \"string\", \"minLength\": 2, \"maxLength\": 3 }", "ab; 123; '😀😀😀'", "")]
        [InlineData("{ \"type\": \"string\", \"minLength\": 2, \"maxLength\": 3 }", "a; 😀", "'{0}' must have at least 2 characters")]
        [InlineData("{ \"type\": \"string\", \"minLength\": 2, \"maxLength\": 3 }", "abcd", "'abcd' must have at most 3 characters")]
        [InlineData("{ \"type\": \"string\", \"minLength\": 1 }", "''", "'' must have at least 1 character")]
        [InlineData("{ \"type\": \"string\", \"pattern\": \"^\\\\d+$\", \"maxLength\": 3 }", "12", "")]
        [InlineData("{ \"type\": \"string\", \"pattern\": \"^\\\\d+$\", \"maxLength\": 3 }", "x; ٣", "'{0}' doesn't match ^\\d+$")]
        [InlineData("{ \"type\": \"string\", \"pattern\": \"^\\\\d+$\", \"maxLength\": 3 }", "1234", "'1234' must have at most 3 characters")]
        [InlineData("{ \"type\": \"string\", \"format\": \"date\" }", "2024-02-29; '2026-01-31'", "")]
        [InlineData("{ \"type\": \"string\", \"format\": \"date\" }", "2023-02-29; 2026-13-01; 2026-1-1; tomorrow; 3; 2026-01-31T00:00:00Z", "'{0}' isn't a date, such as 2026-01-31")]
        [InlineData("{ \"type\": \"string\", \"format\": \"time\" }", "'09:30:00Z'; '23:59:60Z'; '15:59:60-08:00'; '09:30:00.5+12:45'", "")]
        [InlineData("{ \"type\": \"string\", \"format\": \"time\" }", "09:30; 24:00:00Z; 09:30:60Z; 09:30:00", "'{0}' isn't a time with an offset, such as 09:30:00Z")]
        [InlineData("{ \"type\": \"string\", \"format\": \"date-time\" }", "2026-01-31T09:30:00Z", "")]
        [InlineData("{ \"type\": \"string\", \"format\": \"date-time\" }", "2026-01-31; 2026-02-31T09:30:00Z", "'{0}' isn't a date and time with an offset, such as 2026-01-31T09:30:00Z")]
        [InlineData("{ \"enum\": [1, \"auto\", true] }", "1; auto; 'auto'; true", "")]
        [InlineData("{ \"enum\": [1, \"auto\", true] }", "'1'", "'1' in quotes is text, so it isn't an integer")]
        [InlineData("{ \"enum\": [1, \"auto\", true] }", "'true'", "'true' in quotes is text, so it isn't true or false")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"integer\", \"minimum\": 1 }, { \"type\": \"string\" }] }", "1; x; '0'", "")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"integer\", \"minimum\": 1 }, { \"type\": \"string\" }] }", "0", "'0' must be at least 1")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"integer\", \"maximum\": 1 }, { \"type\": \"integer\", \"minimum\": 9 }] }", "1; 9", "")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"integer\", \"maximum\": 1 }, { \"type\": \"integer\", \"minimum\": 9 }] }", "5", "'5' must be at most 1")]
        [InlineData("{ \"pattern\": \"^[a-z]+$\", \"not\": { \"enum\": [\"params\", \"result\"] } }", "param; paramss", "")]
        [InlineData("{ \"pattern\": \"^[a-z]+$\", \"not\": { \"enum\": [\"params\", \"result\"] } }", "params; result", "'{0}' isn't allowed here")]
        [InlineData("{ \"pattern\": \"^[a-z]+$\", \"not\": { \"enum\": [\"params\", \"result\"] } }", "A", "'A' doesn't match ^[a-z]+$")]
        [InlineData("{ \"type\": \"number\", \"not\": { \"const\": 0 } }", "1; 0.1", "")]
        [InlineData("{ \"type\": \"number\", \"not\": { \"const\": 0 } }", "0; 0.0; 0e5; -0; 0x0", "'{0}' isn't allowed here")]
        [InlineData("{ \"type\": [\"string\", \"integer\"], \"not\": { \"enum\": [\"1\", 2] } }", "1; '2'; '3'", "")]
        [InlineData("{ \"type\": [\"string\", \"integer\"], \"not\": { \"enum\": [\"1\", 2] } }", "2", "'2' isn't allowed here")]
        [InlineData("{ \"type\": \"string\", \"not\": { \"pattern\": \"^_\" } }", "a; a_", "")]
        [InlineData("{ \"type\": \"string\", \"not\": { \"pattern\": \"^_\" } }", "_a", "'_a' matches ^_, which isn't allowed here")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"string\", \"not\": { \"const\": \"none\" } }, { \"type\": \"object\", \"additionalProperties\": { \"type\": \"integer\" } }] }", "x; {a: 1}", "")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"string\", \"not\": { \"const\": \"none\" } }, { \"type\": \"object\", \"additionalProperties\": { \"type\": \"integer\" } }] }", "none", "'none' isn't allowed here")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"integer\" }, \"minItems\": 1, \"maxItems\": 2, \"uniqueItems\": true }", "[1]; [1, 2]", "")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"integer\" }, \"minItems\": 1, \"maxItems\": 2, \"uniqueItems\": true }", "[]", "Expected at least 1 item, found 0")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"integer\" }, \"minItems\": 1, \"maxItems\": 2, \"uniqueItems\": true }", "[1, 2, 3]", "Expected at most 2 items, found 3")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"integer\" }, \"uniqueItems\": true }", "[1, 2, 1.0]; [1, 0x1.0, 1.0]", "'1.0' is here twice", "'0x1.0' isn't an integer")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"string\" }, \"uniqueItems\": true }", "[1, '1', a, A]", "")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"object\", \"additionalProperties\": { \"type\": \"integer\" } }, \"uniqueItems\": true }", "[{x: 1, y: 2}, {x: 1}]", "")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"object\", \"additionalProperties\": { \"type\": \"integer\" } }, \"uniqueItems\": true }", "[{x: 1, y: 2}, {y: 2, x: 1}]", "This item is here twice")]
        [InlineData("{ \"type\": \"object\", \"additionalProperties\": { \"type\": \"integer\" }, \"minProperties\": 1, \"maxProperties\": 2 }", "{x: 1}; {x: 1, y: 2}", "")]
        [InlineData("{ \"type\": \"object\", \"additionalProperties\": { \"type\": \"integer\" }, \"minProperties\": 1, \"maxProperties\": 2 }", "{}", "Expected at least 1 key, found 0")]
        [InlineData("{ \"type\": \"object\", \"additionalProperties\": false, \"minProperties\": 1, \"properties\": { \"x\": { \"type\": \"integer\" } } }", "{}", "Expected at least 1 key, found 0")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"null\" }, { \"type\": \"object\", \"additionalProperties\": { \"type\": \"integer\" } }] }", "; ~; {x: 1}", "")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"integer\" }, { \"enum\": [\"auto\"] }] }", "1; auto", "")]
        [InlineData("{ \"anyOf\": [{ \"type\": \"integer\" }, { \"enum\": [\"auto\"] }] }", "x", "Expected an integer or 'auto', found 'x'")]
        public void Checks_types_and_limits(string schema, string values, string expected, string? also = null)
        {
            var language = Languages.GetOrAdd(schema, _ => Run("{ \"type\": \"object\", \"additionalProperties\": false, \"properties\": { \"a\": " + schema + " } }", "", strict: true));
            foreach (var value in values.Split("; ").Select(v => v.TrimEnd(';')))
            {
                var problems = language.Show("a: " + value + "\n").Split('\n', System.StringSplitOptions.None);
                var messages = string.Join("\n", problems.Where(p => p.Length > 0).Select(p => p.Substring(p.IndexOf(": ", System.StringComparison.Ordinal) + 2)));
                Assert.Equal(value + " → " + (also != null && value.Contains("0x1.0") ? also + "\n" : "") + expected.Replace("{0}", value), value + " → " + messages);
            }
        }

        [Theory]
        // One of a, of b and c, and of a and d, which has a too.
        [InlineData("oneOf", "a: 1", "")]
        [InlineData("oneOf", "b: 1, c: 1", "")]
        [InlineData("oneOf", "a: 1, b: 1", "")]
        [InlineData("oneOf", "", "Expected 'a', 'b' and 'c' or 'a' and 'd'")]
        [InlineData("oneOf", "b: 1", "Expected 'a', 'b' and 'c' or 'a' and 'd'")]
        [InlineData("oneOf", "d: 1", "Expected 'a', 'b' and 'c' or 'a' and 'd'")]
        [InlineData("oneOf", "a: 1, b: 1, c: 1", "'c' can't be used with 'a'")]
        [InlineData("oneOf", "b: 1, c: 1, a: 1", "'a' can't be used with 'b'")]
        [InlineData("oneOf", "a: 1, d: 1", "'d' can't be used with 'a'")]
        [InlineData("oneOf", "d: 1, a: 1", "'d' can't be used with 'a'")]
        [InlineData("oneOf", "a: 1, d: 1, b: 1, c: 1", "'d' can't be used with 'a'\n'c' can't be used with 'a'")]
        [InlineData("oneOf", "b: 1, long: 1", "Expected 'a', 'b' and 'c' or 'a' and 'd'")]
        [InlineData("anyOf", "a: 1, b: 1, c: 1, d: 1", "")]
        [InlineData("anyOf", "a: 1", "")]
        [InlineData("anyOf", "c: 1", "Expected 'a', 'b' and 'c' or 'a' and 'd'")]
        public void Checks_which_keys_go_together(string keyword, string keys, string expected)
        {
            var language = Languages.GetOrAdd("keys " + keyword, _ => Run(KeySets(keyword), ""));
            Assert.Equal(expected, Messages(language.Show("on: {" + keys + "}\n")));
        }

        [Fact]
        public void A_misspelt_key_is_the_one_it_was_meant_as()
        {
            var language = Run(
                "{ \"type\": \"object\", \"additionalProperties\": false, \"properties\": { \"source\": { \"type\": \"string\" }, \"join\": { \"type\": \"string\" } }, \"oneOf\": [{ \"required\": [\"source\"] }, { \"required\": [\"join\"] }] }", "");
            Assert.Equal("Unknown key 'sorce'. Did you mean 'source'?", Messages(language.Show("sorce: x\n")));
            Assert.Equal("", Messages(language.Show("source: x\n")));
            Assert.Equal("'source' 'join'", language.Expected("x: 1\n", 0));
        }

        [Fact]
        public void Completions_leave_out_a_key_that_cant_go_with_those_there()
        {
            var language = Run(KeySets("oneOf"), "");
            Assert.Equal("'b' 'c' 'long'", language.Expected("on: {a: 1, x: 1}\n", 12));
            // a goes with b alone, and only c would complete a second set.
            Assert.Equal("'a' 'c' 'd' 'long'", language.Expected("on: {b: 1, x: 1}\n", 12));
            Assert.Equal("'long'", language.Expected("on: {a: 1, b: 1, x: 1}\n", 18));
        }

        private static string KeySets(string keyword) => """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "on": {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": { "a": { "type": "integer" }, "b": { "type": "integer" }, "c": { "type": "integer" }, "d": { "type": "integer" }, "long": { "type": "integer" } },
                  "KEYWORD": [{ "required": ["a"] }, { "required": ["b", "c"] }, { "required": ["a", "d"] }]
                }
              }
            }
            """.Replace("KEYWORD", keyword);

        private static string Messages(string shown) =>
            string.Join("\n", shown.Split('\n').Where(p => p.Length > 0).Select(p => p.Substring(p.IndexOf(": ", System.StringComparison.Ordinal) + 2)));

        [Fact]
        public void A_patterns_end_is_the_texts_end()
        {
            // .NET's $ also matches before a last line end, and JSON Schema's doesn't.
            var language = Run("{ \"type\": \"object\", \"additionalProperties\": false, \"properties\": { \"a\": { \"pattern\": \"^a$\" } } }", "");
            Assert.Equal("", language.Show("a: a\n"));
            Assert.Contains("doesn't match ^a$", language.Show("a: \"a\\n\"\n"));
            Assert.Contains("doesn't match ^a$", language.Show("a: |\n  a\n"));
        }

        [Fact]
        public void A_block_is_text()
        {
            var language = Run("{ \"type\": \"object\", \"additionalProperties\": false, \"properties\": { \"a\": { \"type\": \"integer\" } } }", "");
            Assert.Contains("is text, so it isn't an integer", language.Show("a: |-\n  3\n"));
            Assert.Contains("is text, so it isn't an integer", language.Show("a: >-\n  3\n"));
        }

        [Fact]
        public void A_value_that_breaks_its_schema_isnt_in_the_tree()
        {
            var language = Run(
                """
                {
                  "type": "object",
                  "properties": { "count": { "type": "integer", "minimum": 1 }, "sizes": { "type": "array", "items": { "type": "integer" } } },
                  "additionalProperties": false
                }
                """,
                "doc.Count?.Text ?? \"-\", string.Join(\",\", doc.Sizes.Select(s => s.Text))");
            Assert.Equal("2\n1,2", language.Show("count: 2\nsizes: [1, 2]\n"));
            Assert.Equal("-\n2\n7 Semantic: '0' must be at least 1\n17 Semantic: 'x' isn't an integer", language.Show("count: 0\nsizes: [x, 2]\n"));
        }

        [Fact]
        public void A_value_that_isnt_there_yet_has_completions()
        {
            var language = Run(
                "{ \"type\": \"object\", \"additionalProperties\": false, \"properties\": { \"a\": { \"enum\": [\"x\", \"y\"] }, \"b\": { \"type\": \"boolean\" } } }",
                "");
            Assert.Equal("'x' 'y'", language.Expected("a: \n", 3));
            Assert.Equal("'true' 'false'", language.Expected("b: \n", 3));
            Assert.Equal("'true' 'false'", language.Expected("b: t\n", 4));
        }

        // ------------------------------------------------------------ keys with no value

        /// <summary>A property of each shape, and what the mapping needs.</summary>
        private const string Empties = """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "text": { "type": "string" },
                "code": { "type": "string", "pattern": "^[a-z]$" },
                "count": { "type": "integer" },
                "ratio": { "type": "number" },
                "on": { "type": "boolean" },
                "pick": { "enum": ["x", "y"] },
                "list": { "type": "array", "minItems": 1, "items": { "type": "string" } },
                "names": { "type": "object", "additionalProperties": { "type": "string" } },
                "part": { "$ref": "#/$defs/Part" },
                "either": { "oneOf": [{ "type": "integer" }, { "type": "array", "items": { "type": "string" } }, { "$ref": "#/$defs/Part" }] },
                "sum": { "$ebnf": "Sum" },
                "word": { "$ebnf": "Name" },
                "maybe": { "type": ["integer", "null"] },
                "perhaps": { "anyOf": [{ "type": "null" }, { "$ref": "#/$defs/Part" }] },
                "input": {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": { "source": { "type": "string" }, "join": { "type": "string" }, "limit": { "type": "integer" } },
                  "oneOf": [{ "required": ["source"] }, { "required": ["join"] }]
                },
                "some": { "type": "object", "additionalProperties": false, "minProperties": 1, "properties": { "a": { "type": "integer" }, "b": { "type": "integer" } } },
                "set": { "type": "array", "uniqueItems": true, "items": { "type": "object", "additionalProperties": false, "properties": { "a": { "type": "integer" }, "b": { "type": "integer" } } } },
                "range": { "anyOf": [{ "$ref": "#/$defs/Last" }, { "$ref": "#/$defs/Dates" }] }
              },
              "$defs": {
                "Part": { "type": "object", "additionalProperties": false, "required": ["id"], "properties": { "id": { "type": "string" }, "size": { "type": "integer" } } },
                "Last": { "type": "object", "additionalProperties": false, "required": ["last"], "properties": { "last": { "type": "integer" }, "unit": { "type": "string" } } },
                "Dates": { "type": "object", "additionalProperties": false, "required": ["from"], "properties": { "from": { "type": "string" }, "to": { "type": "string" } } }
              }
            }
            """;

        /// <summary>The kinds of the document's nodes, one for each key it has, and each error with its path.</summary>
        private const string Has = """
            string.Join(" ", doc.Node.Children.OfType<DocParser.Node>().Select(n => n.Kind)) + "|" +
            string.Join("; ", compiled.Problems.Select(p => p.Detail).OfType<DocParser.DocumentError>().Select(e => $"{e.GetType().Name} '{e.Path}'"))
            """;

        private static Runner Emptied(bool strict) => Languages.GetOrAdd("empties " + strict, _ => Run(Empties, Has.Trim(), Labels, strict: strict));

        [Theory]
        [InlineData("text")]
        [InlineData("code")]
        [InlineData("count")]
        [InlineData("ratio")]
        [InlineData("on")]
        [InlineData("pick")]
        [InlineData("list")]
        [InlineData("names")]
        [InlineData("part")]
        [InlineData("either")]
        [InlineData("word")]
        public void A_key_with_no_value_is_as_if_it_werent_there(string key)
        {
            foreach (var text in new[] { key + ":\n", key + ": # none\n", "{" + key + ": }", key + ":\nmaybe: 1\n", "maybe: 1\n" + key + ":\n" })
            {
                Assert.Equal(text.Contains("maybe") ? "DocMaybe|" : "|", Emptied(strict: false).Show(text));
                Assert.Contains($"|WrongShape '{key}'", Emptied(strict: true).Show(text));
            }
        }

        [Fact]
        public void An_expression_with_no_value_is_as_if_it_werent_there()
        {
            Assert.Equal("|", Emptied(strict: false).Show("sum:\n"));
            Assert.Equal("DocSum|\n4 Syntax: Expected Name, Number or '(', found the end of the value", Emptied(strict: true).Show("sum:\n").Replace("a name", "Name"));
        }

        /// <summary>~ and null are no value, but where text goes they are text.</summary>
        [Theory]
        [InlineData("count: ~", "|", "DocCount|WrongType 'count'")]
        [InlineData("pick: null", "|", "DocPick|NotOneOf 'pick'")]
        [InlineData("part: NULL", "|", "DocPart|WrongShape 'part'")]
        [InlineData("list: ~", "|", "DocList|WrongShape 'list'")]
        [InlineData("either: ~", "|", "DocEither|WrongType 'either'")]
        [InlineData("text: null", "DocText|", "DocText|")]
        [InlineData("code: ~", "DocCode|NoMatch 'code'", "DocCode|NoMatch 'code'")]
        [InlineData("sum: null", "DocSum|", "DocSum|")]
        // A value that can be null is.
        [InlineData("maybe:", "DocMaybe|", "DocMaybe|")]
        [InlineData("maybe: ~", "DocMaybe|", "DocMaybe|")]
        [InlineData("perhaps:", "DocPerhaps|", "DocPerhaps|")]
        // What is written is a value.
        [InlineData("text: ''", "DocText|", "DocText|")]
        [InlineData("count: \"\"", "DocCount|WrongType 'count'", "DocCount|WrongType 'count'")]
        [InlineData("list: {}", "DocList|WrongShape 'list'", "DocList|WrongShape 'list'")]
        [InlineData("list: []", "DocList|OutsideLimit 'list'", "DocList|OutsideLimit 'list'")]
        [InlineData("part: []", "DocPart|WrongShape 'part'", "DocPart|WrongShape 'part'")]
        [InlineData("part: x", "DocPart|WrongShape 'part'", "DocPart|WrongShape 'part'")]
        [InlineData("list: x", "DocList|WrongShape 'list'", "DocList|WrongShape 'list'")]
        // An item, and an entry of a mapping of names, isn't a key that can be left out.
        [InlineData("list:\n  - \n  - a\n", "DocList|WrongShape 'list[0]'", "DocList|WrongShape 'list[0]'")]
        [InlineData("names: {a: }", "DocNames|WrongShape 'names.a'", "DocNames|WrongShape 'names.a'")]
        // A key no mapping has is still unknown.
        [InlineData("txt:", "Error|UnknownKey 'txt'", "Error|UnknownKey 'txt'")]
        public void Only_a_key_that_can_be_left_out_and_has_no_value_is_left_out(string text, string expected, string strict)
        {
            Assert.Equal(expected, Emptied(strict: false).Show(text).Split('\n')[0]);
            Assert.Equal(strict, Emptied(strict: true).Show(text).Split('\n')[0]);
        }

        /// <summary>What a mapping lacks is the same with a key that has no value and without the key.</summary>
        [Theory]
        [InlineData("part: {id: , size: 1}", "part: {size: 1}", "MissingKey 'part'", "WrongShape 'part.id'")]
        [InlineData("part: {size: , id: }", "part: {}", "MissingKey 'part'", "WrongShape 'part.size'; WrongShape 'part.id'")]
        [InlineData("input: {source: , limit: 1}", "input: {limit: 1}", "MissingChoice 'input'", "WrongShape 'input.source'")]
        [InlineData("input: {source: , join: x}", "input: {join: x}", "", "WrongShape 'input.source'; ConflictingKey 'input.join'")]
        [InlineData("some: {a: }", "some: {}", "OutsideLimit 'some'", "WrongShape 'some.a'")]
        [InlineData("set: [{a: 1}, {a: 1, b: }]", "set: [{a: 1}, {a: 1}]", "RepeatedItem 'set[1]'", "WrongShape 'set[1].b'")]
        // The key chooses no branch either.
        [InlineData("range: {last: 1, from: }", "range: {last: 1}", "", "ConflictingKey 'range.from'")]
        [InlineData("range: {last: , unit: x}", "range: {unit: x}", "MissingKey 'range'", "WrongShape 'range.last'")]
        [InlineData("range: {last: }", "range: {}", "UndecidedKeys 'range'", "WrongShape 'range.last'")]
        public void A_mapping_lacks_a_key_with_no_value(string text, string without, string expected, string strict)
        {
            var problems = Emptied(strict: false).Show(text);
            Assert.EndsWith("|" + expected, problems.Split('\n')[0]);
            Assert.Equal(Unplaced(Emptied(strict: false).Show(without)), Unplaced(problems));
            Assert.EndsWith("|" + strict, Emptied(strict: true).Show(text).Split('\n')[0]);
        }

        /// <summary>The problems without where they are.</summary>
        private static string Unplaced(string shown) => System.Text.RegularExpressions.Regex.Replace(shown, "(?m)^[0-9]+ ", "");

        /// <summary>A key a mapping needs is missing where it is written with no value, and at the mapping when it isn't written.</summary>
        [Theory]
        [InlineData("columns:\n  - field: number\n    label:\n", "label", "label", "columns[0]")]
        [InlineData("columns:\n  - field: number\n", "field", "label", "columns[0]")]
        [InlineData("columns: [{label: , field: }]\n", "label", "label", "columns[0]; field@field columns[0]")]
        [InlineData("main:\n  field: number\n  label:\n", "label", "label", "main")]
        [InlineData("main:\n  field: number\n", "main", "label", "main")]
        // With no one key missing, it is the mapping that lacks one.
        [InlineData("pick:\n  a:\n", "pick", null, "pick")]
        public void A_missing_key_is_where_it_is_written(string text, string at, string? key, string path)
        {
            const string Schema = """
                {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "columns": { "type": "array", "items": { "$ref": "#/$defs/Column" } },
                    "main": { "$ref": "#/$defs/Column" },
                    "pick": { "type": "object", "additionalProperties": false, "properties": { "a": { "type": "string" }, "b": { "type": "string" } }, "oneOf": [{ "required": ["a"] }, { "required": ["b"] }] }
                  },
                  "$defs": { "Column": { "type": "object", "additionalProperties": false, "required": ["label", "field"], "properties": { "label": { "type": "string" }, "field": { "type": "string" } } } }
                }
                """;
            const string Errors = """
                string.Join("; ", compiled.Problems.Select(p => $"{(p.Detail as DocParser.MissingKey)?.Key}@{(p.Span.Length > 0 ? text.Substring(p.Span.Start, p.Span.Length) : text.Substring(p.Span.Start).Split(':')[0].Trim())} {((DocParser.DocumentError)p.Detail!).Path}"))
                """;
            Assert.Equal($"{key}@{at} {path}", Languages.GetOrAdd("missing", _ => Run(Schema, Errors.Trim())).Show(text).Split('\n')[0]);
        }

        [Fact]
        public void A_document_lacks_a_key_with_no_value()
        {
            const string schema = "{ \"type\": \"object\", \"additionalProperties\": false, \"required\": [\"a\"], \"properties\": { \"a\": { \"type\": \"string\" } } }";
            Assert.Equal("\n0 Semantic: The key 'a' is missing", Run(schema, "\"\"").Show("a:\n"));
            Assert.Equal("\n2 Semantic: Expected a value, found nothing", Run(schema, "\"\"", strict: true).Show("a:\n"));
        }

        [Fact]
        public void A_part_with_no_value_binds_as_absent()
        {
            const string bound = "DocCompiler.Bound.Optional(doc.Count, count => count.Text).ToString()";
            var language = Run(Empties, bound, Labels);
            Assert.Equal("Absent", language.Show("count:\n"));
            Assert.Equal("Ok(1)", language.Show("count: 1\n"));
        }

        /// <summary>A completion is for a value still to come, so it reads the key the same in both modes.</summary>
        [Theory]
        [InlineData("pick: |\n", "'x' 'y'")]
        [InlineData("on: |\n", "'true' 'false'")]
        [InlineData("sum: |\n", "Name Number '('")]
        [InlineData("input: {source: , |x: 1}", "'limit'")]
        [InlineData("range: {last: , |x: 1}", "'unit'")]
        public void A_key_with_no_value_has_completions(string marked, string expected)
        {
            var offset = marked.IndexOf('|');
            Assert.Equal(expected, Emptied(strict: false).Expected(marked.Remove(offset, 1), offset));
            Assert.Equal(expected, Emptied(strict: true).Expected(marked.Remove(offset, 1), offset));
        }

        // ------------------------------------------------------------ what it reports

        [Theory]
        [InlineData("{ \"type\": \"object\", }}", "PG033: doc.schema.json: expected the end of the file at '}'")]
        [InlineData("{ \"type\": \"string\" }", "PG033: doc.schema.json: the document must be an object with properties at '{ \"type\": \"string\" }'")]
        [InlineData("{ \"properties\": { \"a\": { \"type\": \"string\" } } }", "PG033: doc.schema.json: an object with \"properties\" needs \"additionalProperties\": false, as the parser reports any other key at '{ \"properties\": { \"a\": { \"type\": \"string\" } } }'")]
        [InlineData("PROPS\"a\": { \"allOf\": [] }END", "PG033: doc.schema.json: \"allOf\" isn't supported at '\"allOf\"'")]
        [InlineData("PROPS\"a\": { \"$ref\": \"#/$defs/None\" }END", "PG033: doc.schema.json: \"#/$defs/None\" refers to nothing; a \"$ref\" is \"#\", or \"#/$defs/\" and a name in the schema's $defs at '\"#/$defs/None\"'")]
        [InlineData("PROPS\"a\": { \"$ebnf\": \"Summ\" }END", "PG033: doc.schema.json: doc.ebnf has no production Summ at '\"Summ\"'")]
        [InlineData("PROPS\"a\": { \"$ebnf\": \"doc.ebnf#Sum\" }END", "PG033: doc.schema.json: \"$ebnf\" is the name of a production, such as \"Expression\", of the grammar the lexer's Ebnf names at '\"doc.ebnf#Sum\"'")]
        [InlineData("PROPS\"a\": { \"ebnf\": \"Sum\" }END", "PG033: doc.schema.json: \"ebnf\" isn't supported at '\"ebnf\"'")]
        [InlineData("PROPS\"a\": { \"type\": \"array\" }END", "PG033: doc.schema.json: an array needs \"items\" at '\"array\"'")]
        [InlineData("PROPS\"a\": { \"type\": [\"string\", \"object\"] }END", "PG033: doc.schema.json: a value of more than one of a scalar, an object and an array needs an \"anyOf\" with a branch for each at '[\"string\", \"object\"]'")]
        [InlineData("PROPS\"a-b\": { \"type\": \"string\" }, \"aB\": { \"type\": \"string\" }END", "PG033: doc.schema.json: \"aB\" and \"a-b\" would both be named AB at '\"aB\"'")]
        [InlineData("PROPS\"a\": { \"title\": \"X\", \"enum\": [\"p\"] }, \"b\": { \"title\": \"X\", \"enum\": [\"q\"] }END", "PG034: doc.schema.json: more than one generated type, or a member every parser has, would be named X; give one a \"title\" at '{ \"title\": \"X\", \"enum\": [\"q\"] }' | PG034: doc.schema.json: more than one generated type, or a member every parser has, would be named XToken; give one a \"title\" at '{ \"title\": \"X\", \"enum\": [\"q\"] }'")]
        [InlineData("PROPS\"a\": { \"title\": \"Value\", \"anyOf\": [{ \"type\": \"string\" }, { \"type\": \"array\", \"items\": { \"type\": \"string\" } }] }END", "PG034: doc.schema.json: more than one generated type, or a member every parser has, would be named Value; give one a \"title\" at '{ \"title\": \"Value\", \"anyOf\": [{ \"type\": \"string\" }, { \"type\": \"array\", \"items\": { \"type\": \"string\" } }] }'")]
        [InlineData("PROPS\"a\": { \"title\": \"KindOf\", \"enum\": [\"p\"] }END", "PG034: doc.schema.json: more than one generated type, or a member every parser has, would be named KindOf; give one a \"title\" at '{ \"title\": \"KindOf\", \"enum\": [\"p\"] }'")]
        public void Reports_a_schema_it_cant_read(string schema, string expected) => Assert.Equal(expected, Problems(schema));

        [Theory]
        // What the parser wouldn't check would look as if it did, so it is an error.
        [InlineData("{ \"type\": \"string\", \"minimum\": 1 }", "\"minimum\" limits a number, so it needs the type integer or number at '\"minimum\"'")]
        [InlineData("{ \"type\": \"integer\", \"maxLength\": 1 }", "\"maxLength\" limits text, so it needs the type string at '\"maxLength\"'")]
        [InlineData("{ \"type\": \"string\", \"minItems\": 1 }", "\"minItems\" limits an array at '\"minItems\"'")]
        [InlineData("{ \"pattern\": \"a\", \"maximum\": 1 }", "\"maximum\" limits a number, so it needs the type integer or number at '\"maximum\"'")]
        [InlineData("{ \"type\": \"integer\", \"pattern\": \"a\" }", "\"pattern\" reads text, so it needs the type string at '\"integer\"'")]
        [InlineData("{ \"type\": \"integer\", \"$ebnf\": \"Sum\" }", "\"$ebnf\" reads text, so it needs the type string at '\"integer\"'")]
        [InlineData("{ \"$ebnf\": \"Sum\", \"maxLength\": 3 }", "\"maxLength\" beside \"$ebnf\" isn't supported, as the grammar says what the text is at '\"maxLength\"'")]
        [InlineData("{ \"enum\": [\"a\"], \"minLength\": 1 }", "\"minLength\" beside \"enum\" isn't supported at '\"minLength\"'")]
        [InlineData("{ \"type\": \"integer\", \"enum\": [1, \"b\"] }", "\"b\" isn't of the type integer, so it could never be the value at '\"b\"'")]
        [InlineData("{ \"type\": \"string\", \"anyOf\": [{ \"enum\": [\"a\"] }] }", "\"type\" beside \"anyOf\" isn't supported: put it in each branch at '\"string\"'")]
        [InlineData("{ \"minimum\": 1, \"anyOf\": [{ \"type\": \"integer\" }] }", "\"minimum\" beside \"anyOf\" isn't supported: put it in each branch it limits at '\"minimum\"'")]
        [InlineData("{ \"minItems\": 1, \"$ref\": \"#\" }", "\"minItems\" beside \"$ref\" isn't supported: put it in what \"$ref\" refers to at '\"minItems\"'")]
        [InlineData("{ \"type\": \"string\", \"format\": \"email\" }", "the parser can't check this format, so it isn't supported: it checks date, time, date-time. A \"pattern\" can say what the text is at '\"email\"'")]
        [InlineData("{ \"type\": \"object\", \"propertyNames\": { \"maxLength\": 3, \"type\": \"string\" }, \"additionalProperties\": { \"type\": \"string\" } }", "\"propertyNames\" can only have \"$ebnf\", which names a terminal of the lexer at '{ \"maxLength\": 3, \"type\": \"string\" }'")]
        [InlineData("{ \"enum\": [\"a\", \"b\"], \"not\": { \"const\": \"a\" } }", "\"not\" beside \"enum\" isn't supported: it goes with a scalar's \"type\" or \"pattern\" at '\"not\"'")]
        [InlineData("{ \"$ebnf\": \"Sum\", \"not\": { \"const\": \"a\" } }", "\"not\" beside \"$ebnf\" isn't supported: it goes with a scalar's \"type\" or \"pattern\" at '\"not\"'")]
        [InlineData("{ \"type\": \"string\", \"not\": { \"type\": \"integer\" } }", "\"not\" can only have an \"enum\", a \"const\" or a \"pattern\" at '{ \"type\": \"integer\" }'")]
        [InlineData("{ \"type\": \"string\", \"not\": { \"enum\": [1] } }", "1 isn't of the type string, so it could never be the value at '1'")]
        [InlineData("{ \"type\": [\"string\", \"integer\"], \"not\": { \"pattern\": \"a\" } }", "a \"pattern\" in \"not\" needs the type string, and no other at '\"a\"'")]
        [InlineData("OBJ\"oneOf\": [{ \"required\": [\"x\"] }, { \"required\": [\"z\"] }] }", "\"z\" isn't one of the object's properties at '\"z\"'")]
        [InlineData("OBJ\"oneOf\": [{ \"required\": [\"x\", \"y\"] }, { \"required\": [\"y\", \"x\"] }] }", "a branch before it requires the same keys, and \"oneOf\" allows neither then at '{ \"required\": [\"y\", \"x\"] }'")]
        [InlineData("OBJ\"anyOf\": [{ \"required\": [] }] }", "every object fits a branch that requires no keys at '{ \"required\": [] }'")]
        [InlineData("OBJ\"anyOf\": [{ \"required\": [\"x\"], \"minProperties\": 2 }] }", "a branch of \"anyOf\" beside \"properties\" can only have \"required\"; for branches with properties of their own, leave out the \"properties\" beside it at '{ \"required\": [\"x\"], \"minProperties\": 2 }'")]
        [InlineData("OBJ\"not\": { \"required\": [\"x\"] } }", "\"not\" beside \"properties\" isn't supported: it goes with a scalar's \"type\" or \"pattern\" at '\"not\"'")]
        [InlineData("{ \"type\": \"integer\", \"minimum\": 5, \"maximum\": 4 }", "nothing fits both \"minimum\" and \"maximum\" at '4'")]
        [InlineData("{ \"type\": \"integer\", \"minimum\": 5, \"exclusiveMaximum\": 5 }", "nothing fits both \"minimum\" and \"exclusiveMaximum\" at '5'")]
        [InlineData("{ \"type\": \"integer\", \"minimum\": \"5\" }", "expected a number at '\"5\"'")]
        [InlineData("{ \"type\": \"integer\", \"minimum\": 1e99 }", "the number is too large to check at '1e99'")]
        [InlineData("{ \"type\": \"integer\", \"multipleOf\": 0 }", "expected a number above 0 at '0'")]
        [InlineData("{ \"type\": \"string\", \"minLength\": 1.5 }", "expected a whole number, 0 or more at '1.5'")]
        [InlineData("{ \"type\": \"array\", \"items\": { \"type\": \"string\" }, \"uniqueItems\": 1 }", "expected true or false at '1'")]
        public void Reports_what_the_parser_wouldnt_check(string value, string expected) =>
            Assert.Equal("PG033: doc.schema.json: " + expected, Problems("PROPS\"a\": "
                + value.Replace("OBJ", "{ \"additionalProperties\": false, \"properties\": { \"x\": { \"type\": \"string\" }, \"y\": { \"type\": \"string\" } }, ") + "END"));

        [Theory]
        [InlineData("{ \"type\": \"integer\" }, { \"type\": \"string\" }", null)]
        [InlineData("{ \"type\": \"integer\" }, { \"enum\": [\"auto\", \"1\"] }", null)]
        [InlineData("{ \"enum\": [\"auto\"] }, { \"pattern\": \"^[$]\" }", null)]
        [InlineData("{ \"type\": \"integer\" }, { \"type\": \"number\" }", "{ \"type\": \"number\" }")]
        [InlineData("{ \"enum\": [\"auto\"] }, { \"type\": \"string\" }", "{ \"type\": \"string\" }")]
        [InlineData("{ \"enum\": [\"auto\", 1] }, { \"enum\": [1] }", "{ \"enum\": [1] }")]
        [InlineData("{ \"type\": \"integer\" }, { \"enum\": [\"auto\", 1] }", "{ \"enum\": [\"auto\", 1] }")]
        [InlineData("{ \"enum\": [\"$x\"] }, { \"pattern\": \"^[$]\" }", "{ \"pattern\": \"^[$]\" }")]
        [InlineData("{ \"enum\": [\"x\"] }, { \"$ebnf\": \"Sum\" }", "{ \"$ebnf\": \"Sum\" }")]
        public void Reports_a_oneOf_whose_branches_can_both_fit(string branches, string? at) =>
            Assert.Equal(
                at is null ? "" : $"PG033: doc.schema.json: DocA: a value can be both this branch and one before it, and \"oneOf\" allows neither then; use \"anyOf\", which takes the first that fits at '{at}'",
                Problems("PROPS\"a\": { \"oneOf\": [" + branches + "] }END"));

        [Fact]
        public void Reports_an_Ebnf_with_no_use_and_a_schema_with_no_Ebnf()
        {
            string Of(string attribute, string schema) => string.Join("\n", Generate(
                Source("\"\"", Labels).Replace("\"doc.schema.json\"", attribute), Expand(schema), Grammar).Diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
            Assert.Equal(
                "PG035: The lexer's Ebnf, doc.ebnf, has no use: nothing in doc.schema.json has an \"$ebnf\" that names one of its productions",
                Of("\"doc.schema.json\", Ebnf = \"doc.ebnf\"", "PROPS\"a\": { \"type\": \"string\" }END"));
            Assert.Equal(
                "PG033: doc.ebnf: [GeneratedYamlLexer] takes a JSON Schema, a file whose name ends with .schema.json; the grammar of the values goes in Ebnf",
                Of("\"doc.ebnf\"", "PROPS\"a\": { \"type\": \"string\" }END"));
            Assert.Equal(
                "PG033: doc.schema.json: \"$ebnf\" names a production, but the lexer names no grammar: add Ebnf = \"name.ebnf\" to its attribute",
                Of("\"doc.schema.json\", Ebnf = null", "PROPS\"a\": { \"$ebnf\": \"Sum\" }END"));
            Assert.Equal(
                "PG001: No AdditionalFiles item is named 'none.ebnf'",
                Of("\"doc.schema.json\", Ebnf = \"none.ebnf\"", "PROPS\"a\": { \"$ebnf\": \"Sum\" }END"));
        }

        [Theory]
        [InlineData("{ \"type\": \"string\" }, { \"enum\": [\"x\"] }", "DocA: any scalar before DocAValue takes every scalar, so put any scalar last, or leave one out")]
        [InlineData("{ \"title\": \"P\", \"type\": \"array\", \"items\": { \"type\": \"string\" } }, { \"title\": \"Q\", \"type\": \"array\", \"items\": { \"type\": \"string\" } }", "DocA: nothing tells P from Q, as both are arrays")]
        [InlineData("OBJECTP\"x\": { \"type\": \"string\" }REQUIRED\"x\"], OBJECTQ\"x\": { \"type\": \"string\" }, \"y\": { \"type\": \"string\" }REQUIRED\"x\"]", "DocA: a mapping can be both P and Q; make a key only one of them has \"required\" in it")]
        [InlineData("{ \"title\": \"P\", \"type\": \"object\", \"additionalProperties\": { \"type\": \"string\" } }, OBJECTQ\"x\": { \"type\": \"string\" }REQUIRED\"x\"]", "DocA: nothing tells P, which can have any keys, from Q")]
        public void Reports_branches_nothing_tells_apart(string branches, string expected)
        {
            var schema = System.Text.RegularExpressions.Regex.Replace(branches, "OBJECT([PQ])", "{ \"title\": \"$1\", \"type\": \"object\", \"additionalProperties\": false, \"properties\": { ")
                .Replace("REQUIRED", " }, \"required\": [").Replace("\"]", "\"]}").Replace("[\"x\"]} }", "[\"x\"] }");
            Assert.StartsWith("PG033: doc.schema.json: " + expected + " at ", Problems("PROPS\"a\": { \"anyOf\": [" + schema + "] }END"));
        }

        [Fact]
        public void Reports_a_production_of_the_ebnf_as_a_root() =>
            Assert.StartsWith("PG036: Roots names Sum, not in the $defs of doc.schema.json", Problems("PROPS\"a\": { \"$ebnf\": \"Sum\" }END", ", Roots = new[] { \"Sum\" }"));

        [Fact]
        public void Reports_a_pointer_to_a_level_of_operators()
        {
            var (_, diagnostics) = Generate(
                Source("\"\"", Labels, parser: ", Operators = new[] { \"Sum\" }"),
                Expand("PROPS\"a\": { \"$ebnf\": \"Product\" }, \"b\": { \"$ebnf\": \"Sum\" }END"),
                "Sum ::= Product ( '+' Product )*\nProduct ::= Atom ( '*' Atom )*\nAtom ::= Name | Number\nName ::= [a-z]+\nNumber ::= [0-9]+");
            Assert.Equal("PG033: doc.schema.json: Product is a level of operators under Sum; point to Sum", string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_a_schema_for_a_lexer_with_no_format()
        {
            var (_, diagnostics) = Generate(
                Source("\"\"", Labels).Replace("[GeneratedYamlLexer(\"doc.schema.json\", ExtraTerminals", "[GeneratedLexer(\"doc.schema.json\", Terminals"),
                Expand("PROPS\"a\": { \"type\": \"string\" }END"), Grammar);
            Assert.Equal("PG033", Assert.Single(diagnostics).Id);
        }

        [Fact]
        public void A_wrong_schema_leaves_the_languages_own_methods_their_declarations()
        {
            // The hooks the class writes then give no errors of their own, which would hide the one to fix.
            var (compilation, _) = Generate(Source("\"\"", Labels), Expand("PROPS\"a\": { \"allOf\": [] }END"), Grammar);
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && !d.Location.GetLineSpan().Path.Contains("Doc")).Select(d => d.GetMessage()).ToList();
            Assert.DoesNotContain(errors, e => e.Contains("ErrorMessage") || e.Contains("ExpectedLabel") || e.Contains("FoundLabel"));
        }

        private static string Problems(string schema, string parser = "")
        {
            schema = Expand(schema);
            var (_, diagnostics) = Generate(Source("\"\"", Labels, parser: parser), schema, Grammar);
            return string.Join(" | ", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()} at '{At(d)}'"));

            string At(Diagnostic diagnostic) => diagnostic.Location.GetLineSpan().Path == "doc.schema.json"
                ? schema.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)
                : diagnostic.Location.SourceTree?.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length) ?? "the class";
        }

        private static string Expand(string schema) => schema.Replace("PROPS", "{ \"type\": \"object\", \"additionalProperties\": false, \"properties\": { ").Replace("END", " } }");

        // ------------------------------------------------------------ where an unknown key belongs

        /// <summary>Queries of steps, and reports that hold one.</summary>
        private const string StepsAsSchema = """
            {
              "$defs": {
                "Query": { "type": "object", "additionalProperties": false, "properties": {
                  "params": { "type": "object", "additionalProperties": false, "properties": {
                    "type": { "type": "string" },
                    "properties": { "type": "object", "additionalProperties": { "$ref": "#/$defs/ParamBody" } } } },
                  "steps": { "type": "array", "items": { "$ref": "#/$defs/Step" } } } },
                "ReportDoc": { "type": "object", "additionalProperties": false, "properties": { "name": { "type": "string" }, "query": { "$ref": "#/$defs/Query" } } },
                "ParamBody": { "type": "object", "additionalProperties": false, "properties": {
                  "type": { "type": "string" }, "items": { "$ref": "#/$defs/ParamBody" }, "default": { "type": "string" }, "value": { "type": "string" } } },
                "Step": { "type": "object", "additionalProperties": false, "properties": {
                    "step": { "type": "string" },
                    "key": { "type": "string" },
                    "source": { "type": "object", "additionalProperties": false, "properties": { "id": { "type": "string" }, "period": { "type": "string" } } },
                    "join": { "type": "object", "additionalProperties": false, "properties": {
                      "left": { "type": "object", "additionalProperties": false, "properties": { "step": { "type": "string" }, "key": { "type": "string" } } },
                      "right": { "type": "object", "additionalProperties": false, "properties": { "step": { "type": "string" } } } } },
                    "where": { "$ref": "#/$defs/Conditions" },
                    "group_by": { "type": "array", "items": { "anyOf": [{ "type": "string" }, { "title": "Group", "type": "object", "additionalProperties": false, "properties": { "field": { "type": "string" }, "by": { "type": "string" } } }] } },
                    "sort": { "type": "array", "items": { "title": "Sort", "type": "object", "additionalProperties": false, "properties": { "field": { "type": "string" }, "direction": { "type": "string" } } } },
                    "fields": { "type": "object", "additionalProperties": { "title": "Field", "type": "object", "additionalProperties": false, "properties": { "field": { "type": "string" }, "sum": { "type": "string" } } } } },
                  "oneOf": [{ "required": ["source"] }, { "required": ["step"] }, { "required": ["join"] }] },
                "Conditions": { "type": "array", "items": { "title": "Condition", "type": "object", "additionalProperties": false, "properties": { "field": { "type": "string" }, "any": { "$ref": "#/$defs/Conditions" } } } }
              }
            }
            """;

        /// <summary>An unknown key gives its mapping's keys, the closest of them, and the nearest places that have it.</summary>
        [Theory]
        [InlineData("steps:\n  - step: a\n    period: x\n", "period (visible: step, key, source, join, where, group_by, sort, fields; closest: -; elsewhere: 'steps[*].source' (not with step))")]
        [InlineData("steps:\n  - source: {id: a}\n    period: x\n", "period (visible: step, key, source, join, where, group_by, sort, fields; closest: -; elsewhere: 'steps[*].source')")]
        [InlineData("period: x\n", "period (visible: params, steps; closest: -; elsewhere: 'steps[*].source')")]
        [InlineData("params:\n  key: x\n", "key (visible: type, properties; closest: -; elsewhere: 'steps[*]', 'steps[*].join.left')")]
        [InlineData("steps:\n  - step: a\n  - join:\n      right: {step: a, key: b}\n", "key (visible: step; closest: -; elsewhere: 'steps[*].join.left')")]
        [InlineData("steps:\n  - step: a\n    steps: x\n", "steps (visible: step, key, source, join, where, group_by, sort, fields; closest: step; elsewhere: '')")]
        [InlineData("steps:\n  - step: a\n    field: x\n", "field (visible: step, key, source, join, where, group_by, sort, fields; closest: fields; elsewhere: )")]
        [InlineData("steps:\n  - step: a\n    feilds: x\n", "feilds (visible: step, key, source, join, where, group_by, sort, fields; closest: fields; elsewhere: -)")]
        [InlineData("steps:\n  - step: a\n    nothing_like_it: x\n", "nothing_like_it (visible: step, key, source, join, where, group_by, sort, fields; closest: -; elsewhere: -)")]
        [InlineData("steps:\n  - step: a\n    group_by: [{field: a, direction: b}]\n", "direction (visible: field, by; closest: -; elsewhere: 'steps[*].sort[*]')")]
        [InlineData("steps:\n  - step: a\n    where: [{any: [{by: b}]}]\n", "by (visible: field, any; closest: any; elsewhere: 'steps[*].group_by[*]')")]
        [InlineData("steps:\n  - step: a\n    fields: {total: {left: b}}\n", "left (visible: field, sum; closest: -; elsewhere: 'steps[*].join')")]
        [InlineData("steps:\n  - step: a\n    \"period\": x\n", "period (visible: step, key, source, join, where, group_by, sort, fields; closest: -; elsewhere: 'steps[*].source' (not with step))")]
        [InlineData("steps: [{step: a, period: x}]\n", "period (visible: step, key, source, join, where, group_by, sort, fields; closest: -; elsewhere: 'steps[*].source' (not with step))")]
        [InlineData("params:\n  properties:\n    a: {items: {items: {period: x}}}\n", "period (visible: type, items, default, value; closest: -; elsewhere: 'steps[*].source')")]
        public void An_unknown_key_says_where_it_belongs(string text, string expected)
        {
            const string Facts = "string.Join(\"; \", compiled.Problems.Select(p => p.Detail).OfType<DocParser.UnknownKey>().Select(k => k.Facts.ToString()))";
            var shown = RunRooted(Source(Facts, "", ", Roots = new[] { \"Query\", \"ReportDoc\" }"), StepsAsSchema).Show(text).Split('\n')[0];
            Assert.Equal(expected, shown);
        }

        /// <summary>An error of a value names its type, the entry it is in, and the key it is under.</summary>
        [Theory]
        [InlineData("source: orders", "WrongShape Source DocSource source")]
        [InlineData("limit: ten", "WrongType - DocLimit limit")]
        [InlineData("limit: 0", "OutsideLimit - DocLimit limit")]
        [InlineData("day: soon", "WrongFormat - DocDay day")]
        [InlineData("kind: lfet", "NotOneOf Kinds DocKind kind")]
        [InlineData("code: 'A'", "NoMatch Code DocCode code")]
        [InlineData("other: none", "ExcludedValue - DocOther other")]
        [InlineData("steps: [{}, {}, {}]", "OutsideLimit - DocSteps steps")]
        [InlineData("steps: [a]", "WrongShape Step DocSteps -")]
        [InlineData("steps: [{source: {id: [a]}}, {size: big}]", "WrongShape - SourceId id; WrongType - StepSize size")]
        [InlineData("tags: [1, a, a]", "RepeatedItem - DocTags -")]
        [InlineData("either: [a]", "WrongShape Either DocEither either")]
        [InlineData("sizes: {a: {size: 1}, b: big}", "WrongType - DocSizesEntry b")]
        [InlineData("just text", "WrongShape Doc - -")]
        public void An_error_of_a_value_says_which(string text, string expected)
        {
            const string Schema = """
                {
                  "$defs": {
                    "Doc": { "type": "object", "additionalProperties": false, "properties": {
                      "source": { "$ref": "#/$defs/Source" },
                      "limit": { "type": "integer", "minimum": 1 },
                      "day": { "type": "string", "format": "date" },
                      "kind": { "$ref": "#/$defs/Kinds" },
                      "code": { "$ref": "#/$defs/Code" },
                      "other": { "type": "string", "not": { "const": "none" } },
                      "steps": { "type": "array", "maxItems": 2, "items": { "$ref": "#/$defs/Step" } },
                      "tags": { "type": "array", "uniqueItems": true, "items": { "type": "string" } },
                      "either": { "$ref": "#/$defs/Either" },
                      "sizes": { "type": "object", "additionalProperties": { "anyOf": [{ "type": "integer" }, { "$ref": "#/$defs/Step" }] } } } },
                    "Source": { "type": "object", "additionalProperties": false, "properties": { "id": { "type": "string" } } },
                    "Kinds": { "enum": ["left", "right"] },
                    "Code": { "type": "string", "pattern": "^[a-z]+$" },
                    "Step": { "type": "object", "additionalProperties": false, "properties": { "source": { "$ref": "#/$defs/Source" }, "size": { "type": "integer" } } },
                    "Either": { "anyOf": [{ "type": "integer" }, { "$ref": "#/$defs/Step" }] }
                  }
                }
                """;
            const string Errors = """
                string.Join("; ", compiled.Problems.Select(p => p.Detail).OfType<DocParser.ValueError>().Select(e => $"{e.GetType().Name} {e.Type ?? "-"} {e.Entry?.ToString() ?? "-"} {e.Owner ?? "-"}"))
                """;
            Assert.Equal(expected, RunRooted(Source(Errors.Trim(), "", ", Roots = new[] { \"Doc\" }"), Schema).Show(text).Split('\n')[0]);
        }

        /// <summary>ErrorMessage sees which value an error is of.</summary>
        [Fact]
        public void A_language_words_an_error_by_its_value()
        {
            var source = Source("compiled.Problems.Select(p => p.Detail).OfType<DocParser.WrongShape>().Single().Type ?? \"none\"", "")
                .Replace("ErrorMessage(SchemaError error) => null;", "ErrorMessage(SchemaError error) => error switch { WrongShape { Type: \"Part\" } => \"part is a mapping\", WrongType { Entry: Kind.DocLimit } => \"limit is a whole number\", _ => null };");
            var (compilation, diagnostics) = Generate(source, Expand("PROPS\"part\": { \"title\": \"Part\", \"type\": \"object\", \"additionalProperties\": false, \"properties\": { \"a\": { \"type\": \"string\" } } }, \"limit\": { \"type\": \"integer\" }END"), null);
            Assert.Empty(diagnostics);
            Assert.Equal("Part\n6 Semantic: part is a mapping\n15 Semantic: limit is a whole number", new Runner(compilation).Show("part: a\nlimit: ten\n"));
        }

        /// <summary>An error says where it is: at a value, at a key that can't be there, or at the mapping that lacks one.</summary>
        [Theory]
        [InlineData("[]", "WrongShape ''")]
        [InlineData("# steps\n---\n[ ] # none\n", "WrongShape ''")]
        [InlineData("{}", "MissingKey ''")]
        [InlineData("steps: {}", "WrongShape 'steps'")]
        [InlineData("steps: !!seq []", "")]
        [InlineData("steps: [[]]", "WrongShape 'steps[0]'")]
        [InlineData("steps: [{a: 1, source: []}]", "WrongShape 'steps[0].source'")]
        [InlineData("steps: [{a: 1, source: {}}]", "")]
        [InlineData("steps: [{a: 1, source: { } }, {b: x, source: {id: {}, idd: 1}, a: y}]", "WrongShape 'steps[1].source.id'; UnknownKey 'steps[1].source.idd'; ConflictingKey 'steps[1].a'; WrongType 'steps[1].a'")]
        [InlineData("steps:\n  - {a: 1}\n  - source: {id: x}\n", "MissingChoice 'steps[1]'")]
        [InlineData("steps:\n  - a:", "MissingChoice 'steps[0]'")]
        [InlineData("steps: []\neither: []", "")]
        [InlineData("steps: []\neither: {}", "MissingKey 'either'")]
        [InlineData("steps: []\nset: [[], {}]", "")]
        [InlineData("steps: []\nset: [{}, [], {}]", "RepeatedItem 'set[2]'")]
        [InlineData("steps: []\nnames: {a: {b: 1, c: 2}}", "UnknownKey 'names.a.c'")]
        public void An_error_says_where_it_is(string text, string expected)
        {
            const string Schema = """
                {
                  "$defs": {
                    "Doc": { "type": "object", "additionalProperties": false, "required": ["steps"], "properties": {
                      "steps": { "type": "array", "items": { "$ref": "#/$defs/Step" } },
                      "either": { "anyOf": [{ "type": "array", "items": { "type": "string" } }, { "$ref": "#/$defs/Pair" }] },
                      "set": { "type": "array", "uniqueItems": true, "items": { "anyOf": [{ "type": "array", "items": { "type": "string" } }, { "$ref": "#/$defs/Source" }] } },
                      "names": { "type": "object", "additionalProperties": { "$ref": "#/$defs/Step" } } } },
                    "Pair": { "type": "object", "additionalProperties": false, "required": ["left"], "properties": { "left": { "type": "string" } } },
                    "Source": { "type": "object", "additionalProperties": false, "properties": { "id": { "type": "string" } } },
                    "Step": { "type": "object", "additionalProperties": false, "properties": { "a": { "type": "integer" }, "b": { "type": "string" }, "source": { "$ref": "#/$defs/Source" } },
                      "oneOf": [{ "required": ["a"] }, { "required": ["b"] }] }
                  }
                }
                """;
            const string Errors = """
                string.Join("; ", compiled.Problems.Select(p => p.Detail).OfType<DocParser.DocumentError>().Select(e => $"{e.GetType().Name} '{e.Path}'"))
                """;
            Assert.Equal(expected, RunRooted(Source(Errors.Trim(), "", ", Roots = new[] { \"Doc\" }"), Schema).Show(text).Split('\n')[0]);
        }

        /// <summary>The keys an unknown one could have been are all of them; those still free leave out what another key rules out.</summary>
        [Theory]
        [InlineData("steps: [{source: {id: a}, x: 1}]", "key source where group_by sort fields")]
        [InlineData("steps: [{x: 1, step: a}]", "step key where group_by sort fields")]
        [InlineData("steps: [{x: 1}]", "step key source join where group_by sort fields")]
        [InlineData("x: 1", "params steps")]
        public void An_unknown_key_gives_the_keys_its_mapping_can_have(string text, string expected)
        {
            const string Available = "string.Join(\" \", compiled.Problems.Select(p => p.Detail).OfType<DocParser.UnknownKey>().Single().Available)";
            Assert.Equal(expected, RunRooted(Source(Available, "", ", Roots = new[] { \"Query\", \"ReportDoc\" }"), StepsAsSchema).Show(text).Split('\n')[0]);
        }

        /// <summary>What the lexer reports has a YamlError as its Detail.</summary>
        [Theory]
        [InlineData("a: x\na: y\n", "DuplicateKey")]
        [InlineData("a: [x\n", "UnclosedFlow")]
        [InlineData("a: x\n---\na: y\n", "ManyDocuments")]
        [InlineData("a: *x\n", "Alias")]
        public void Gives_the_lexers_errors_as_yaml_errors(string text, string expected)
        {
            var language = Run(Expand("PROPS\"a\": { \"type\": \"string\" }END"), "string.Join(\" \", compiled.Problems.Select(p => p.Detail).OfType<YamlError>().Select(e => e.GetType().Name))");
            Assert.Equal(expected, language.Show(text).Split('\n')[0]);
        }

        /// <summary>A quoted value's node covers its quotes, and a token's span doesn't. A problem in a folded value is where its characters are.</summary>
        [Fact]
        public void An_expression_in_quotes_or_a_block_has_the_yamls_positions()
        {
            var language = Run(Expand("PROPS\"total\": { \"$ebnf\": \"Sum\" }END"), "doc.Total?.Node.Span.ToString() ?? \"-\"", Labels);
            Assert.Equal("[7..14)", language.Show("total: 'a + b'\n"));
            Assert.Equal("[7..12)", language.Show("total: a + b\n"));
            Assert.EndsWith("\n23 Lexical: Can't read '%'", language.Show("total: >-\n    a +\n    4%\n"));
        }

        // ------------------------------------------------------------ running

        private static string Source(string expression, string labels, string parser = "", string compiler = "", string binds = "", string extra = "", bool strict = false) => Language
            .Replace("LEXER)", (labels.Length > 0 ? ", ExtraTerminals = new[] { \"Name\", \"Number\" }" : "") + (strict ? ", StrictEmptyValues = true" : "") + ")")
            .Replace("PARSER)", parser + ")")
            .Replace("COMPILER)", compiler + ")")
            .Replace("LABELS", labels)
            .Replace("BINDS", binds)
            .Replace("EXPRESSION", expression)
            .Replace("public static partial class DocLexer { }", "public static partial class DocLexer { }\n" + extra);

        private static Runner Run(string schema, string expression, string labels = "", string parser = "", string compiler = "", string binds = "", string extra = "", bool strict = false)
        {
            var (compilation, diagnostics) = Generate(Source(expression, labels, parser, compiler, binds, extra, strict), schema, Grammar);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            return new Runner(compilation);
        }

        private sealed class Runner
        {
            private readonly System.Type _compiler;

            public Runner(Compilation compilation, byte[]? other = null)
            {
                using var stream = new MemoryStream();
                var emit = compilation.Emit(stream);
                Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
                var context = new AssemblyLoadContext("schema", isCollectible: true);
                if (other != null)
                {
                    context.LoadFromStream(new MemoryStream(other));
                }

                stream.Position = 0;
                _compiler = context.LoadFromStream(stream).GetType("Demo.DocCompiler")!;
            }

            public string Show(string text) => (string)_compiler.GetMethod("Show")!.Invoke(null, new object[] { text })!;

            public string Expected(string text, int offset) => (string)_compiler.GetMethod("Expected")!.Invoke(null, new object[] { text, offset })!;
        }

        private static readonly ImmutableArray<MetadataReference> References =
            ((string)System.AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", System.StringComparison.Ordinal) || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll")
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .Append(MetadataReference.CreateFromFile(typeof(YamlLexer).Assembly.Location))
                .ToImmutableArray();

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string source, string? schema, string? grammar, MetadataReference? other = null)
        {
            // A test that names Ebnf itself says what it wants.
            if (schema?.Contains("\"$ebnf\"") == true && !source.Contains("Ebnf ="))
            {
                source = source.Replace("GeneratedYamlLexer(\"doc.schema.json\"", "GeneratedYamlLexer(\"doc.schema.json\", Ebnf = \"doc.ebnf\"");
            }

            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                other is null ? "Doc" : "Doc.Parser",
                new[] { CSharpSyntaxTree.ParseText(source, parse) },
                other is null ? References : References.Add(other),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var files = new List<AdditionalText>();
            if (schema != null)
            {
                files.Add(new TextFile("doc.schema.json", schema));
            }

            if (grammar != null)
            {
                files.Add(new TextFile("doc.ebnf", grammar));
            }

            var driver = CSharpGeneratorDriver.Create(
                new[] { new ParserGenerator().AsSourceGenerator(), new Generator.YamlLexGenerator().AsSourceGenerator() },
                files,
                parse);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out compilation, out var diagnostics);
            return (compilation, diagnostics);
        }

        private sealed class TextFile : AdditionalText
        {
            private readonly string _text;

            public TextFile(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }
    }
}
