using Xunit;

namespace MiniDsl.Yaml.Tests
{
    public class YamlPathsTests
    {
        private const string Query = "from: orders\nfields:\n  total: sum(amount)\n  total: count\nwhere:\n  - field: a\n    value: { a: 1, a: 2 }\nlast: [x, y]\n";

        [Theory]
        [InlineData("from", "from")]
        [InlineData("orders", "from")]
        [InlineData("fields", "fields")]
        [InlineData("total: sum", "fields.total")]
        [InlineData("total: count", "fields.total")]
        [InlineData("field: a", "where[0].field")]
        [InlineData("a: 2", "where[0].value.a")]
        [InlineData("y]", "last[1]")]
        public void Names_the_node_at_an_offset(string at, string path)
        {
            Assert.Equal(path, YamlPaths.At(Query, Query.IndexOf(at)));
        }

        [Fact]
        public void Is_empty_at_the_documents_own_level()
        {
            Assert.Equal("", YamlPaths.At("# notes\nfrom: a\n", 0));
            Assert.Equal("[0]", YamlPaths.At("- a\n", 2));
            Assert.Equal("", YamlPaths.At("", 0));
        }

        [Theory]
        [InlineData("from", "from")]
        [InlineData("  total: count", "total")]
        [InlineData("  - field", "field")]
        [InlineData("    value", "value")]
        [InlineData("a: 2", "a")]
        public void Gives_the_key_that_starts_at_an_offset_after_spaces_and_a_dash(string at, string key)
        {
            Assert.Equal(key, YamlPaths.KeyAt(Query, Query.IndexOf(at)));
        }

        [Fact]
        public void Gives_no_key_where_none_starts()
        {
            Assert.Null(YamlPaths.KeyAt(Query, Query.IndexOf("orders")));
            Assert.Null(YamlPaths.KeyAt(Query, Query.IndexOf("x, y")));
            Assert.Null(YamlPaths.KeyAt(Query, Query.Length));
        }

        [Fact]
        public void Gives_the_keys_of_the_mapping_at_a_path_in_order()
        {
            Assert.Equal(new[] { "from", "fields", "where", "last" }, YamlPaths.Keys(Query, ""));
            Assert.Equal(new[] { "total", "total" }, YamlPaths.Keys(Query, "fields"));
            Assert.Equal(new[] { "field", "value" }, YamlPaths.Keys(Query, "where[0]"));
            Assert.Equal(new[] { "a", "a" }, YamlPaths.Keys(Query, "where[0].value"));
            Assert.Empty(YamlPaths.Keys(Query, "last"));
            Assert.Empty(YamlPaths.Keys(Query, "nowhere"));
        }

        [Fact]
        public void Names_a_place_after_an_error_by_the_place_it_is_in()
        {
            var text = "params:\n  rate: [0.05\nprint: x\n";
            Assert.Equal("params.rate[0]", YamlPaths.At(text, text.IndexOf("0.05")));
        }
    }
}
