using System.Linq;
using System.Text.Json.Nodes;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>What a key a mapping can't have could have meant, from the keys a schema allows at each mapping.</summary>
    public class YamlKeysTests
    {
        private static readonly YamlKeys Query = YamlKeys.Of((JsonObject)JsonNode.Parse("""
            {
              "properties": {
                "params": { "additionalProperties": { "$ref": "#/$defs/Param" } },
                "steps": { "items": { "$ref": "#/$defs/Step" } }
              },
              "$defs": {
                "Param": { "properties": { "type": {}, "items": { "$ref": "#/$defs/Param" }, "default": {} } },
                "Step": {
                  "properties": {
                    "step": {},
                    "key": {},
                    "source": { "properties": { "id": {}, "period": {} } },
                    "join": { "properties": { "left": { "properties": { "step": {}, "key": {} } }, "right": { "properties": { "step": {} } } } },
                    "where": { "anyOf": [{ "properties": { "field": {} } }, { "items": { "properties": { "field": {} } } }] },
                    "sort": { "properties": { "field": {} } }
                  },
                  "allOf": [{ "oneOf": [{ "required": ["source"] }, { "required": ["step"] }, { "required": ["join"] }] }]
                }
              }
            }
            """)!);

        /// <summary>The places the marked key is allowed, <c>-</c> for none.</summary>
        private static string Elsewhere(string marked)
        {
            var offset = marked.IndexOf('|');
            var text = marked.Remove(offset, 1);
            var name = new string(text.Skip(offset).TakeWhile(char.IsLetter).ToArray());
            return Query.UnknownAt(text, offset, name, new[] { "allowed" }).Elsewhere is { } places ? string.Join(" ", places) : "-";
        }

        [Fact]
        public void Gives_the_keys_it_is_given_and_the_closest()
        {
            var unknown = Query.UnknownAt("steps:\n  - soruce: a\n", 11, "soruce", new[] { "step", "source" });
            Assert.Equal("soruce", unknown.Name);
            Assert.Equal(new[] { "step", "source" }, unknown.Visible);
            Assert.Equal("source", unknown.Closest);
            Assert.Null(unknown.Elsewhere);
        }

        [Theory]
        [InlineData("steps: [{|params: x}]", "''")]
        [InlineData("|period: x", "'steps[*].source'")]
        [InlineData("params: {a: {|period: x}}", "'steps[*].source'")]
        [InlineData("steps: [{}, {join: {right: {|key: x}}}]", "'steps[*].join.left'")]
        [InlineData("|key: x", "'steps[*]' 'steps[*].join.left'")]
        [InlineData("steps: [{|id: x}]", "'steps[*].source'")]
        [InlineData("|nothing: x", "-")]
        public void Gives_the_places_that_share_most_of_its_path(string marked, string expected) => Assert.Equal(expected, Elsewhere(marked));

        [Fact]
        public void Gives_no_places_when_more_are_as_close() => Assert.Equal("", Elsewhere("steps: [{|field: x}]"));

        /// <summary>A definition inside itself, such as a param's items, is read twice down one path.</summary>
        [Fact]
        public void Reads_a_definition_inside_itself() => Assert.Equal("'params.*.items' 'params.*'", Elsewhere("|default: x"));

        [Theory]
        [InlineData("steps: [{join: {}, |period: x}]", "'steps[*].source' (not with join)")]
        [InlineData("steps: [{source: {}, |period: x}]", "'steps[*].source'")]
        [InlineData("steps: [{sort: {}, |period: x}]", "'steps[*].source'")]
        [InlineData("steps: [{|period: x, step: a}]", "'steps[*].source' (not with step)")]
        public void Gives_the_key_that_rules_a_place_out(string marked, string expected) => Assert.Equal(expected, Elsewhere(marked));

        [Fact]
        public void Gives_no_places_where_no_key_starts() => Assert.Equal("-", Elsewhere("steps: [{step: |period}]"));
    }
}
