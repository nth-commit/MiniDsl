using System.Linq;

namespace MiniDsl.Tests
{
    /// <summary>
    /// The YAML query in samples/YamlQuery: SharpYaml reads the YAML, a written Lex turns its
    /// events into tokens, and LexRange reads the expressions in the scalars. A field can use the
    /// fields above it, and positions are the YAML's own.
    /// </summary>
    public class YamlQuerySampleTests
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
                + "  4:17 Semantic: 'orders' has no column 'totl'\n"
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

        /// <summary>A quoted key's token covers its quotes, so the field starts where the key does.</summary>
        [Fact]
        public void Gives_a_quoted_key_its_quotes()
        {
            var text = "from: orders\nfields:\n  \"change\": orders.total\n";
            var token = YamlQuery.QueryLexer.Lex(text, new YamlQuery.QueryLexer.Problems()).Single(t => t.Text == "change");
            Assert.Equal(text.IndexOf('"'), token.Span.Start);
            Assert.Equal("\"change\"".Length, token.Span.Length);
        }

        [Fact]
        public void Reports_YAML_that_SharpYaml_cant_read()
        {
            Assert.Equal(
                "  4:6 Lexical: While parsing a flow sequence, did not find expected ',' or ']'.",
                Run("from: orders\nfields:\n  current: [orders.total\nwhere: current > 1\n"));
        }

        [Fact]
        public void Reports_a_key_the_grammar_has_no_place_for()
        {
            Assert.StartsWith("  2:1 Syntax:", Run("from: orders\nselect: 1\n"));
        }

        private static string Run(string text) => YamlQuery.Program.Run(text);
    }
}
