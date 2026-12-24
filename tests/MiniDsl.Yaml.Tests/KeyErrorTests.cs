using System.Linq;
using Xunit;

namespace MiniDsl.Yaml.Tests
{
    public class KeyErrorTests
    {
        [Fact]
        public void A_key_no_option_allows_names_the_key_and_the_keys_allowed()
        {
            // TaskKey's Unknown starts with KEY too, through a production: the error is still at the key.
            var result = TaskParser.Parse("name: a\ntitle: b\n", new TaskLexer.Problems(), TaskParser.Start.TaskDoc);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("Expected 'name', 'steps', 'range', 'labels', 'owner', 'note' or Word, found 'title'", diagnostic.Message);
            Assert.Equal(8, diagnostic.Span.Start);
        }

        [Fact]
        public void A_key_in_a_mapping_of_literal_keys_lists_them()
        {
            var result = TaskParser.Parse("title: a\nname: b\n", new TaskLexer.Problems(), TaskParser.Start.PlanDoc);

            Assert.Equal("Expected 'title', 'task' or 'then', found 'name'", Assert.Single(result.Diagnostics).Message);
        }
    
        [Theory]
        [InlineData("columns:\n  week: { field: a, by: week, label: x }\n", 39)]
        [InlineData("columns:\n  week:\n    field: a\n    label: x\n", 34)]
        public void A_key_no_option_allows_is_reported_where_one_option_is_a_line_with_a_block(string text, int at)
        {
            // ColumnKey's where option is a line with a block under it; a key that fits no option isn't read as one.
            var result = ColumnParser.Parse(text, new ColumnLexer.Problems(), ColumnParser.Start.Doc);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("Expected 'field', 'by', 'where' or Word, found 'label'", diagnostic.Message);
            Assert.Equal(at, diagnostic.Span.Start);
        }

        [Fact]
        public void A_keyword_in_a_document_of_unknown_keys_is_reported_at_the_key()
        {
            var result = ColumnParser.Parse("columns: x\n", new ColumnLexer.Problems(), ColumnParser.Start.LooseDoc);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("Expected Word, found 'columns'", diagnostic.Message);
            Assert.Equal((0, 7), (diagnostic.Span.Start, diagnostic.Span.Length));
        }
    }
}
