using System.Linq;

namespace MiniDsl.Tests
{
    /// <summary>
    /// The YAML query in samples/YamlPlus: SharpYaml reads the YAML, a written Lex turns its
    /// events into tokens, and LexRange reads the expressions in the scalars. A field can use the
    /// fields above it, and positions are the YAML's own.
    /// </summary>
    public class YamlPlusSampleTests
    {
        [Fact]
        public void Binds_fields_that_use_the_fields_above()
        {
            Assert.Equal(
                "from orders, filtered\n  current: Number\n  previous: Number\n  change: Number",
                Run("""
                    from: orders
                    fields:
                      current: orders.total
                      previous: orders.previous_total
                      change: percent_change(current, previous)
                    where: change > 10
                    """));
        }

        /// <summary>A section key is a field's name or a column's where a field or a path reads a name.</summary>
        [Fact]
        public void Reads_a_section_key_as_a_name_in_a_field_and_a_path()
        {
            Assert.Equal(
                "from orders, limit 10\n  limit: Number\n  where: Number",
                Run("""
                    from: orders
                    fields:
                      limit: orders.limit
                      where: limit + 1
                    limit: 10
                    """));
        }

        /// <summary>Any other key is a section the compiler doesn't know, and says which one was meant.</summary>
        [Fact]
        public void Reports_an_unknown_section_with_the_one_it_is_closest_to()
        {
            Assert.Equal(
                "  2:1 Semantic: Unknown section 'limt'. Did you mean 'limit'?\n  3:1 Semantic: Unknown section 'sort'",
                Run("""
                    from: orders
                    limt: 10
                    sort: orders.total
                    """));
        }

        /// <summary>Quoted keys, quoted values, folded blocks and flow maps are SharpYaml's to read.</summary>
        [Fact]
        public void Reads_any_YAML_form()
        {
            Assert.Equal(
                "from orders\n  a: Number\n  b: Number\n  c: Number",
                Run("""
                    "from": orders
                    fields: { "a": 'orders.total', b: abs(a) }
                    'fields':
                      c: >-
                        a
                        + b
                    """));
        }

        /// <summary>Each line gets one problem, at the place in the YAML where it is.</summary>
        [Fact]
        public void Reports_a_problem_a_line_at_its_place()
        {
            Assert.Equal(
                "  3:10 Semantic: 'later' is defined below; define it before using it\n"
                + "  4:17 Semantic: 'orders' has no column 'totl'. Did you mean 'total'?\n"
                + "  6:8 Semantic: Only numbers add, but this is a Text\n"
                + "  7:11 Semantic: 'abs' takes 1 argument, but has 2\n"
                + "  8:18 Lexical: Can't read '??'\n"
                + "  9:8 Semantic: 'where' must be a comparison, but this is a Number",
                Run("""
                    from: orders
                    fields:
                      early: later + 1
                      later: orders.totl
                      label: orders.status
                      sum: label + 2
                      odd: abs(1, 2)
                      ratio: current ?? 3
                    where: 1 + 2
                    """));
        }

        /// <summary>
        /// The lexer gives nested mappings as blocks, with NEWLINE between entries, so the parser
        /// goes on after an entry it can't read, and the entries after it are checked.
        /// </summary>
        [Fact]
        public void Checks_the_entries_after_one_it_cant_read()
        {
            Assert.Equal(
                "  3:23 Lexical: Can't read '??'\n  5:8 Semantic: 'where' must be a comparison, but this is a Number",
                Run("from: orders\nfields:\n  ratio: orders.total ?? 3\n  x: 1\nwhere: 1 + 2\n"));
        }

        /// <summary>
        /// A value that isn't in the YAML as it stands, such as a folded block or a double-quoted
        /// value with escapes, still reports each problem where its characters are.
        /// </summary>
        [Fact]
        public void Reports_problems_in_blocks_and_escapes_at_their_place()
        {
            Assert.Equal(
                "  6:7 Semantic: There is no field 'nope'\n  7:27 Lexical: Can't read '?'",
                Run("""
                    from: orders
                    fields:
                      current: orders.total
                      flagged: >-
                        abs(current)
                        + nope
                      esc: "abs(\u0063urrent) ?"
                    """));
        }

        /// <summary>
        /// A quoted key's token is the key's text, and its extent takes in the quotes, so the field
        /// starts where the key does while the key's highlight leaves the quotes out.
        /// </summary>
        [Fact]
        public void Gives_a_quoted_key_its_quotes_as_extent()
        {
            var text = "from: orders\nfields:\n  \"change\": orders.total\n";
            var token = YamlPlus.QueryLexer.Lex(text, new YamlPlus.QueryLexer.Problems()).Single(t => t.Text == "change");
            Assert.Equal(text.IndexOf('"') + 1, token.Span.Start);
            Assert.Equal("change".Length, token.Span.Length);
            Assert.Equal(text.IndexOf('"'), token.Extent.Start);
            Assert.Equal("\"change\"".Length, token.Extent.Length);
        }

        /// <summary>
        /// A field whose quoted value ends in text the lexer can't read still ends at the closing
        /// quote, while the error stays on the unread text.
        /// </summary>
        [Fact]
        public void Ends_a_field_with_a_broken_quoted_value_at_its_closing_quote()
        {
            var text = "from: orders\nfields:\n  esc: \"abs(\\u0063urrent) ?\"\n";
            var result = YamlPlus.QueryCompiler.Compile<YamlPlus.BoundQuery>(text, sweep: true);
            var field = Nodes(result.Syntax.Node).Single(n => n.Kind == YamlPlus.QueryParser.Kind.Field);
            Assert.Equal(text.LastIndexOf('"') + 1, field.Span.End);
            Assert.Equal(text.IndexOf('?'), Assert.Single(result.Problems).Span.Start);
        }

        private static System.Collections.Generic.IEnumerable<YamlPlus.QueryParser.Node> Nodes(YamlPlus.QueryParser.Node node) =>
            node.Children.OfType<YamlPlus.QueryParser.Node>().SelectMany(child => Nodes(child).Prepend(child));

        [Fact]
        public void Reports_YAML_that_SharpYaml_cant_read()
        {
            Assert.Equal(
                "  4:6 Lexical: While parsing a flow sequence, did not find expected ',' or ']'.",
                Run("from: orders\nfields:\n  current: [orders.total\nwhere: current > 1\n"));
        }

        /// <summary>The example in MiniDsl.Yaml's README: a problem a line, each with the name it is closest to.</summary>
        [Fact]
        public void Reports_the_README_example()
        {
            Assert.Equal(
                "  4:20 Semantic: 'orders' has no column 'previous_totl'. Did you mean 'previous_total'?\n" +
                "  5:11 Semantic: There is no function 'percent_chnge'. Did you mean 'percent_change'?\n" +
                "  6:20 Semantic: There is no field 'curent'. Did you mean 'current'?\n" +
                "  7:20 Syntax: Expected Name or Number, found the end of the mapping\n" +
                "  8:1 Semantic: Unknown section 'wher'. Did you mean 'where'?",
                Run("""
                    from: orders
                    fields:
                      current: orders.total
                      previous: orders.previous_totl
                      change: percent_chnge(current, previous)
                      growth: change + curent
                      margin: current +
                    wher: change > 10
                    """));
        }

        [Fact]
        public void Reports_a_key_the_grammar_has_no_place_for()
        {
            Assert.Equal("  2:1 Semantic: Unknown section 'select'", Run("from: orders\nselect: 1\n"));
        }

        /// <summary>QuerySchema, which MiniDsl.Yaml writes from query.ebnf: each section a property, a field any key, and no other key.</summary>
        [Fact]
        public void Gives_the_JSON_Schema_of_a_query()
        {
            const string s = """{"type":["string","number","boolean"]}""";
            Assert.Equal(
                $$$"""{"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","properties":{"from":{{{s}}},"fields":{"type":"object","additionalProperties":{{{s}}}},"where":{{{s}}},"limit":{{{s}}}},"additionalProperties":false}""",
                YamlPlus.QuerySchema.Of().ToJsonString());
        }

        /// <summary>QuerySchemaHooks: descriptions, required sections, value types, and the sources and columns known when the schema is built.</summary>
        [Fact]
        public void Adds_descriptions_types_and_the_source_s_columns_to_the_schema()
        {
            var schema = YamlPlus.QuerySchema.For("orders");
            Assert.Equal("""["from","fields"]""", schema["required"]!.ToJsonString());
            Assert.Equal("""{"enum":["orders"],"description":"The source the query reads."}""", schema["properties"]!["from"]!.ToJsonString());
            Assert.Equal("""{"type":"integer","minimum":1,"description":"The most rows the query gives."}""", schema["properties"]!["limit"]!.ToJsonString());
            Assert.Equal(
                """["orders.limit","orders.previous_total","orders.status","orders.total"]""",
                schema["properties"]!["fields"]!["additionalProperties"]!["examples"]!.ToJsonString());
        }

        private static string Run(string text) => YamlPlus.Program.Run(text);
    }
}
