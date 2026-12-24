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
    }
}
