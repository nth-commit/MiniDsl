using System.Linq;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>
    /// The keys steps.ebnf allows at each mapping, from StepsSchema.Keys: what a key a mapping
    /// doesn't have could have meant, and the mappings that break an exclusive group.
    /// </summary>
    public class YamlKeysTests
    {
        private static readonly string[] StepKeys = { "step", "key", "source", "join", "where", "group_by", "sort", "fields" };

        private static readonly YamlKeys Query = StepsSchema.Keys(StepsParser.Start.Query);

        private static UnknownName Unknown(string path, params string[] present) => Query.Unknown(path, present);

        private static NamePlace[]? Places(UnknownName name) => name.Elsewhere?.ToArray();

        [Fact]
        public void Gives_the_keys_of_a_mapping_by_its_path()
        {
            Assert.Equal(new[] { "params", "steps" }, Query.Allowed(""));
            Assert.Equal(StepKeys, Query.Allowed("steps[3]"));
            Assert.Equal(new[] { "left", "right" }, Query.Allowed("steps[1].join"));
            Assert.Null(Query.Allowed("steps[0].source.id"));
        }

        [Fact]
        public void Gives_a_misspelt_key_the_key_it_meant()
        {
            var unknown = Unknown("steps[0].soruce");
            Assert.Equal("soruce", unknown.Name);
            Assert.Equal(StepKeys, unknown.Visible);
            Assert.Equal("source", unknown.Closest);
            Assert.Null(unknown.Elsewhere);
        }

        [Fact]
        public void Gives_a_key_of_the_top_level_its_place()
        {
            var unknown = Unknown("steps[0].params");
            Assert.Equal(new[] { new NamePlace("") }, Places(unknown));
        }

        [Fact]
        public void Gives_a_key_the_places_that_share_most_of_its_path()
        {
            Assert.Equal(new[] { new NamePlace("steps[*].join.left") }, Places(Unknown("steps[2].join.right.key")));
            Assert.Equal(new[] { "step" }, Unknown("steps[2].join.right.key").Visible);
            Assert.Equal(new[] { new NamePlace("steps[*].source") }, Places(Unknown("period")));
        }

        [Fact]
        public void Gives_two_places_as_close()
        {
            Assert.Equal(new[] { new NamePlace("steps[*]"), new NamePlace("steps[*].join.left") }, Places(Unknown("params.key")));
        }

        [Fact]
        public void Gives_no_places_when_more_are_as_close()
        {
            // field is a key of a step's where, any, group_by, sort and fields.
            Assert.Equal(new NamePlace[0], Places(Unknown("steps[0].field")));
        }

        [Fact]
        public void Gives_an_entry_of_a_mapping_of_names_that_mappings_keys()
        {
            Assert.Equal(new[] { "field", "sum" }, Unknown("steps[0].fields.total.avg").Visible);
            Assert.Equal(new[] { "type", "items", "default", "value" }, Unknown("params.properties.period.format").Visible);
        }

        /// <summary>A production inside itself, such as a condition's any, is read twice down one path.</summary>
        [Fact]
        public void Reads_a_production_inside_itself()
        {
            Assert.Equal(new[] { "field", "any" }, Unknown("steps[0].where[0].any[1].op").Visible);
            Assert.Equal(new[] { "type", "items", "default", "value" }, Unknown("params.properties.a.items.x").Visible);

            // Twice down one path, and no further.
            Assert.Null(Unknown("params.properties.a.items.items.x").Visible);
        }

        [Fact]
        public void Knows_no_keys_where_the_grammar_has_no_mapping()
        {
            var unknown = Unknown("steps[0].source.id.name");
            Assert.Null(unknown.Visible);
            Assert.Null(unknown.Closest);
            Assert.Null(unknown.Elsewhere);
        }

        [Fact]
        public void Gives_the_key_that_rules_a_place_out()
        {
            Assert.Equal(new[] { new NamePlace("steps[*].source", "join") }, Places(Unknown("steps[2].period", "join", "fields")));
        }

        [Fact]
        public void Rules_no_place_out_when_the_mapping_has_the_key_its_under()
        {
            Assert.Equal(new[] { new NamePlace("steps[*].source") }, Places(Unknown("steps[0].period", "source", "fields")));
        }

        [Fact]
        public void Takes_the_keys_a_language_gives()
        {
            var unknown = Query.Unknown("steps[1].key", new string[0], new[] { "step", "join" });
            Assert.Equal(new[] { "step", "join" }, unknown.Visible);
            Assert.Equal(new[] { new NamePlace("steps[*].join.left") }, Places(unknown));
        }

        [Fact]
        public void Gives_the_places_of_a_document_inside_another_within_its_key()
        {
            var report = StepsSchema.Keys(StepsParser.Start.ReportDoc);
            Assert.Equal(new[] { new NamePlace("") }, Places(report.Unknown("query.steps[0].join.name", new string[0])));
            Assert.Equal(new[] { new NamePlace("query.steps[*].join.left") }, Places(report.Unknown("query.steps[3].join.right.key", new string[0])));
            Assert.Equal(new[] { "left", "right" }, report.Unknown("query.steps[0].join.name", new string[0]).Visible);
        }

        [Fact]
        public void Knows_nothing_without_a_grammar()
        {
            var unknown = YamlKeys.None.Unknown("steps[0].soruce", new string[0], new[] { "source" });
            Assert.Equal("source", unknown.Closest);
            Assert.Null(unknown.Elsewhere);
            Assert.Null(YamlKeys.None.Allowed(""));
            Assert.Empty(YamlKeys.None.Check("steps:\n  - id: a\n"));
        }

        [Fact]
        public void Reads_the_key_at_an_offset_and_the_others_its_mapping_has()
        {
            var text = "steps:\n  - join:\n      left: { step: a }\n    period: x\n";
            var unknown = Query.UnknownKeyAt(text, text.IndexOf("    period"), "the parser's")!;
            Assert.Equal("period", unknown.Name);
            Assert.Equal("steps[0].period", unknown.KeyPath);
            Assert.Equal(new[] { "join" }, unknown.Present);
            Assert.Equal("the parser's", unknown.Syntax);
            Assert.Equal(StepKeys, unknown.Facts.Visible);
            Assert.Equal(new[] { new NamePlace("steps[*].source", "join") }, Places(unknown.Facts));
            Assert.Null(Query.UnknownKeyAt(text, text.IndexOf("  - join")));
            Assert.Null(Query.UnknownKeyAt(text, text.IndexOf("a }")));
        }

        [Fact]
        public void Gives_any_key_as_unknown_without_a_grammar()
        {
            var unknown = YamlKeys.None.UnknownKeyAt("name: a\nsteps: []\n", "name: a\n".Length)!;
            Assert.Equal("steps", unknown.KeyPath);
            Assert.Equal(new[] { "name" }, unknown.Present);
        }

        [Fact]
        public void Reports_a_mapping_with_more_than_one_key_of_a_group()
        {
            var text = "steps:\n  - source: { id: a }\n    join: { left: { step: a } }\n    step: b\n";
            var problem = Assert.IsType<YamlError.TooManyKeys>(Assert.Single(Query.Check(text)));
            Assert.Equal("steps[0]", problem.MappingPath);
            Assert.Equal(new[] { "source", "step", "join" }, problem.Group);
            Assert.Equal(new[] { "source", "join", "step" }, problem.Present);
            Assert.Equal(text.IndexOf("join"), problem.Span.Start);
            Assert.Equal("join".Length, problem.Span.Length);
        }

        [Fact]
        public void Reports_a_mapping_with_no_key_of_a_required_group()
        {
            var text = "steps:\n  - source: { id: a }\n  - fields: {}\n    key: k\n";
            var problem = Assert.IsType<YamlError.MissingKey>(Assert.Single(Query.Check(text)));
            Assert.Equal("steps[1]", problem.MappingPath);
            Assert.Equal(new[] { "source", "step", "join" }, problem.Group);
            Assert.Equal(text.IndexOf("fields"), problem.Span.Start);
        }

        [Fact]
        public void Allows_a_mapping_none_of_a_group_it_neednt_have()
        {
            var text = "params:\n  properties:\n    a:\n      type: number\n    b:\n      default: 1\n      value: 2\n";
            var problem = Assert.IsType<YamlError.TooManyKeys>(Assert.Single(Query.Check(text)));
            Assert.Equal("params.properties.b", problem.MappingPath);
            Assert.Equal(new[] { "default", "value" }, problem.Present);
        }

        [Fact]
        public void Checks_a_document_inside_another_within_its_key()
        {
            var report = StepsSchema.Keys(StepsParser.Start.ReportDoc);
            var problem = Assert.Single(report.Check("name: a\nquery:\n  steps:\n    - key: k\n"));
            Assert.Equal("query.steps[0]", problem.MappingPath);
        }

        /// <summary>A key of another mapping, a keyword of the grammar, reads as the catch-all's, so a binder can say where it goes.</summary>
        [Fact]
        public void Parses_a_misplaced_keyword_key_as_the_catch_alls()
        {
            var text = "period: a\nsteps:\n  - source:\n      id: a\n      steps: b\n    params: c\n";
            var result = StepsParser.Parse(text, new StepsLexer.Problems(), StepsParser.Start.Query);
            Assert.Empty(result.Diagnostics.Select(d => d.ToString()));
        }
    }
}
