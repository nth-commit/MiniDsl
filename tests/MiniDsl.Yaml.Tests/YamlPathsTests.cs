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

        /// <summary>A value left empty at the end of the text is where the collections it is in end, too.</summary>
        [Theory]
        [InlineData("m:\n  a:", "m.a")]
        [InlineData("m:\n  - a: 1\n    b:", "m[0].b")]
        [InlineData("m:\n  -", "m[0]")]
        [InlineData("a:", "a")]
        [InlineData("m:\n  a: 1\nb: 2", "b", 11)]
        [InlineData("m:\n  a:\nb: 2", "b", 8)]
        public void Names_an_empty_value_at_the_end(string text, string path, int? at = null)
        {
            Assert.Equal(path, YamlPaths.At(text, at ?? text.Length));
        }

        [Fact]
        public void Is_empty_at_the_documents_own_level()
        {
            Assert.Equal("", YamlPaths.At("# notes\nfrom: a\n", 0));
            Assert.Equal("[0]", YamlPaths.At("- a\n", 2));
            Assert.Equal("", YamlPaths.At("", 0));
        }

        [Fact]
        public void Names_a_place_after_an_error_by_the_place_it_is_in()
        {
            var text = "params:\n  rate: [0.05\nprint: x\n";
            Assert.Equal("params.rate[0]", YamlPaths.At(text, text.IndexOf("0.05")));
        }
    }
}
