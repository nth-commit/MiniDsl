using System.Collections.Generic;
using System.Linq;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>
    /// YamlLexer under a generated parser: the grammar types the YAML's shape, the shop's own
    /// terminals read its values, and the nodes have the YAML's positions.
    /// </summary>
    public class ShopTests
    {
        [Fact]
        public void Parses_the_YAML_with_the_grammar()
        {
            Assert.Equal(
                "Shop [0..68) | Entry [0..10) | Entry [11..48) | Item [20..37) | Price [28..37) | Item [40..48) | Price [47..48) | Entry [49..68)",
                Show("name: shop\nitems:\n  apples: 3 + 4 + 5\n  pears: 2\ntags: [fresh, local]\n", out var problems));
            Assert.Empty(problems);
        }

        /// <summary>A key the grammar quotes is a keyword, and with KeywordsAllowedAs a word where an item's name stands.</summary>
        [Fact]
        public void Reads_a_keyword_key_as_an_items_word()
        {
            var text = "name: shop\nitems:\n  name: 2\n  tags: 3\n";
            var result = ShopParser.Parse(text, new ShopLexer.Problems());
            Assert.Empty(result.Diagnostics);
            var words = result.Root.Children.OfType<ShopParser.Node>().Skip(1).First()
                .Children.OfType<ShopParser.Node>().Select(item => ((ShopParser.Leaf)item.Children[0]).Token)
                .Select(t => $"{t.Kind} '{t.Text}' {t.Span}");
            Assert.Equal(new[] { "Word 'name' [20..24)", "Word 'tags' [30..34)" }, words);
        }

        /// <summary>A quoted value's node covers its quotes; its token's span doesn't.</summary>
        [Fact]
        public void Gives_a_quoted_values_node_its_quotes()
        {
            var text = "name: 'shop'\n";
            var result = ShopParser.Parse(text, new ShopLexer.Problems());
            var entry = result.Root.Children.OfType<ShopParser.Node>().Single();
            var word = entry.Children.OfType<ShopParser.Leaf>().Single(l => l.Terminal == "Word");
            Assert.Equal(new ShopLexer.Span(0, text.Length - 1), entry.Span);
            Assert.Equal(new ShopLexer.Span(7, 4), word.Span);
        }

        /// <summary>An entry the grammar has no place for is reported, and the entries after it still parse.</summary>
        [Fact]
        public void Recovers_after_a_broken_entry()
        {
            Show("name: shop\nitems:\n  apples: many\n  pears: 2\ntags: [fresh]\n", out var problems);
            Assert.Equal(new[] { "3:11: Syntax" }, problems);
        }

        /// <summary>What the shop's terminals can't read is a lexical error, at its place, and the parser says nothing more of it.</summary>
        [Fact]
        public void Reports_a_value_the_terminals_cant_read_at_its_place()
        {
            Show("name: shop\nitems:\n  apples: >-\n    3 +\n    4%\n", out var problems);
            Assert.Equal(new[] { "5:6: Lexical" }, problems);
        }

        private static string Show(string text, out List<string> problems)
        {
            var reported = new ShopLexer.Problems();
            var tokens = ShopLexer.Lex(text, reported);
            var result = ShopParser.Parse(tokens);
            var lexical = reported.Reported.Select(p => (p.Span.Start, Stage: "Lexical"));
            var syntax = result.Diagnostics.Select(d => (d.Span.Start, Stage: "Syntax"));
            problems = lexical.Concat(syntax).Select(p => $"{Line(text, p.Start)}: {p.Stage}").ToList();
            return string.Join(" | ", Nodes(result.Root).Select(n => $"{n.Kind} {n.Span}"));
        }

        private static string Line(string text, int offset)
        {
            var before = text.Substring(0, offset);
            return $"{before.Count(c => c == '\n') + 1}:{offset - before.LastIndexOf('\n')}";
        }

        private static IEnumerable<ShopParser.Node> Nodes(ShopParser.Node node) =>
            node.Children.OfType<ShopParser.Node>().SelectMany(Nodes).Prepend(node);
    }
}
