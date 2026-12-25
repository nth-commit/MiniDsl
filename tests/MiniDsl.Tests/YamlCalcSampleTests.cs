using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using YamlCalc;

namespace MiniDsl.Tests
{
    /// <summary>
    /// The YAML calculation in samples/YamlCalc, written schema-first: calc.schema.json gives the
    /// YAML's structure, and calc.ebnf the expressions in its scalars. A let can use the params and
    /// the lets above it, and positions are the YAML's own.
    /// </summary>
    public class YamlCalcSampleTests
    {
        private const string Loan = """
            params:
              principal:
                type: number
                default: 250000
              rate:
                type: number
                default: 0.05
              years:
                type: integer
                default: 30
              currency:
                type: text
                default: NZD

            let:
              monthly_rate: rate / 12
              months: years * 12
              payment: principal * monthly_rate / (1 - pow(1 + monthly_rate, -months))
              total: payment * months
              interest: total - principal

            print:
              - round(payment, 2)
              - round(interest, 2)
              - currency + ' ' + round(total, 2)
            """;

        [Fact]
        public void Prints_what_the_lets_compute_from_the_params()
        {
            Assert.Equal(
                "round(payment, 2): 1342.05\nround(interest, 2): 233139.46\ncurrency + ' ' + round(total, 2): NZD 483139.46",
                Run(Loan));
        }

        [Fact]
        public void Runs_with_the_params_it_is_given()
        {
            Assert.Equal(
                "round(payment, 2): 1610.75\nround(interest, 2): 233226.05\ncurrency + ' ' + round(total, 2): NZD 483226.05",
                Program.Run(Loan, new Dictionary<string, string> { ["rate"] = "0.06", ["years"] = "25" }));
        }

        [Fact]
        public void Reports_a_given_value_of_the_wrong_type_and_a_param_with_no_value()
        {
            Assert.Equal(
                "'2.5' isn't an integer, so it can't be years\n'tax' has no default, so it needs a value",
                Program.Run("params:\n  years:\n    type: integer\n    default: 1\n  tax:\n    type: number\nprint:\n  - years + tax\n", new Dictionary<string, string> { ["years"] = "2.5" }));
        }

        /// <summary>The schema's keys are only keys where it has them, so a param, a let or a name in an expression can be named after one.</summary>
        [Fact]
        public void Reads_a_key_of_the_schema_as_a_name_in_a_param_a_let_and_an_expression()
        {
            Assert.Equal(
                "type * 2: 6\nprint + 1: 7",
                Run("params:\n  type:\n    type: number\n    default: 3\nlet:\n  print: type * 2\nprint:\n  - type * 2\n  - print + 1\n"));
        }

        /// <summary>Quoted keys, quoted values, folded blocks and flow maps are SharpYaml's to read.</summary>
        [Fact]
        public void Reads_any_YAML_form()
        {
            Assert.Equal(
                "c: 9",
                Run("""
                    "params": { "a": { type: number, 'default': 4 } }
                    'let':
                      b: 'a + 1'
                      c: >-
                        a
                        + b
                    print: [ c ]
                    """));
        }

        /// <summary>A repeated key is one problem, and the first key's value is the one that counts.</summary>
        [Fact]
        public void Keeps_the_first_of_a_repeated_key()
        {
            Assert.Equal(
                "3:3 Lexical: The key 'b' appears more than once here",
                Run("""
                    let:
                      b: 2
                      b:
                        - 1
                        - { c: 3 }
                    print: [ b ]
                    """));
        }

        /// <summary>Each line gets one problem, at the place in the YAML where it is.</summary>
        [Fact]
        public void Reports_a_problem_a_line_at_its_place()
        {
            Assert.Equal(
                "2:10 Semantic: 'later' is defined below; define it before using it\n"
                + "3:14 Semantic: Only numbers subtract, but this is text\n"
                + "4:11 Semantic: 'abs' takes 1 argument, but has 2\n"
                + "5:12 Lexical: Can't read '?'",
                Run("""
                    let:
                      early: later + 1
                      later: 1 - 'one'
                      odd: abs(1, 2)
                      ratio: 1 ? 3
                    """));
        }

        /// <summary>
        /// The parser goes on after an entry it can't read, and the entries after it are checked.
        /// </summary>
        [Fact]
        public void Checks_the_entries_after_one_it_cant_read()
        {
            Assert.Equal(
                "2:12 Lexical: Can't read '?'\n5:5 Semantic: There is no param or value 'total'",
                Run("let:\n  ratio: 1 ? 3\n  x: 1\nprint:\n  - total\n"));
        }

        /// <summary>
        /// A value that isn't in the YAML as it stands, such as a folded block or a double-quoted
        /// value with escapes, still reports each problem where its characters are.
        /// </summary>
        [Fact]
        public void Reports_problems_in_blocks_and_escapes_at_their_place()
        {
            Assert.Equal(
                "5:7 Semantic: There is no param or value 'nope'\n6:27 Lexical: Can't read '?'",
                Run("""
                    let:
                      current: 1
                      flagged: >-
                        abs(current)
                        + nope
                      esc: "abs(\u0063urrent) ?"
                    """));
        }

        /// <summary>
        /// A quoted key's token is the key's text, and its extent takes in the quotes, so the let
        /// starts where the key does while the key's highlight leaves the quotes out.
        /// </summary>
        [Fact]
        public void Gives_a_quoted_key_its_quotes_as_extent()
        {
            var text = "let:\n  \"change\": 1\n";
            var token = CalcLexer.Lex(text, new CalcLexer.Problems()).Single(t => t.Text == "change");
            Assert.Equal(text.IndexOf('"') + 1, token.Span.Start);
            Assert.Equal("change".Length, token.Span.Length);
            Assert.Equal(text.IndexOf('"'), token.Extent.Start);
            Assert.Equal("\"change\"".Length, token.Extent.Length);
        }

        /// <summary>
        /// A let whose quoted value ends in text the lexer can't read still ends at the closing
        /// quote, while the error stays on the unread text.
        /// </summary>
        [Fact]
        public void Ends_a_let_with_a_broken_quoted_value_at_its_closing_quote()
        {
            var text = "let:\n  esc: \"abs(\\u0031) ?\"\n";
            var result = CalcCompiler.Compile<BoundCalc>(text, sweep: true);
            var let = Nodes(result.Syntax.Node).Single(n => n.Kind == CalcParser.Kind.LetEntry);
            Assert.Equal(text.LastIndexOf('"') + 1, let.Span.End);
            Assert.Equal(text.IndexOf('?'), Assert.Single(result.Problems).Span.Start);
        }

        private static IEnumerable<CalcParser.Node> Nodes(CalcParser.Node node) =>
            node.Children.OfType<CalcParser.Node>().SelectMany(child => Nodes(child).Prepend(child));

        [Fact]
        public void Reports_YAML_that_SharpYaml_cant_read()
        {
            Assert.Equal(
                "5:6 Lexical: While parsing a flow sequence, did not find expected ',' or ']'.",
                Run("params:\n  rate:\n    type: number\n    default: [0.05\nprint:\n  - rate\n"));
        }

        /// <summary>The example in MiniDsl.Yaml's README and samples/YamlCalc/examples/broken.yaml: a problem a line, each with the name it is closest to.</summary>
        [Fact]
        public void Reports_the_README_example()
        {
            Assert.Equal(
                "6:11 Semantic: Unknown type 'nunber'. Did you mean 'number'?\n"
                + "10:14 Semantic: 'thirty' isn't an integer\n"
                + "13:5 Semantic: Unknown key 'defualt'. Did you mean 'default'?\n"
                + "21:24 Semantic: There is no param or value 'monthly_rt'. Did you mean 'monthly_rate'?\n"
                + "22:20 Semantic: There is no param or value 'monthz'. Did you mean 'months'?\n"
                + "23:33 Semantic: 'fees' is defined below; define it before using it\n"
                + "25:15 Semantic: 'round' takes 2 arguments, but has 1\n"
                + "26:22 Semantic: Only numbers divide, but this is text\n"
                + "27:16 Syntax: Expected '-', Number, Text, Name or '(', found the end of the value\n"
                + "31:5 Semantic: There is no param or value 'intrest'. Did you mean 'interest'?",
                Run(System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "samples/YamlCalc/examples/broken.yaml"))));
        }

        [Fact]
        public void Reports_a_section_the_schema_has_no_place_for()
        {
            Assert.Equal("1:1 Semantic: Unknown section 'lets'. Did you mean 'let'?", Run("lets:\n  a: 1\n"));
        }

        /// <summary>A default is checked against the type beside it, which the schema can't do. A text default is any scalar.</summary>
        [Theory]
        [InlineData("number", "-1.5", "a: -1.5")]
        [InlineData("integer", "2.5", "4:14 Semantic: '2.5' isn't an integer")]
        [InlineData("number", ".nan", "4:14 Semantic: '.nan' isn't a number")]
        [InlineData("text", "New Zealand", "a: New Zealand")]
        [InlineData("text", "5", "a: 5")]
        [InlineData("number", "[1]", "4:15 Semantic: Expected a value, found a sequence")]
        public void Checks_a_default_against_its_type(string type, string value, string expected)
        {
            Assert.Equal(expected, Run($"params:\n  a:\n    type: {type}\n    default: {value}\nprint:\n  - a\n"));
        }

        [Fact]
        public void Reports_a_param_with_no_type()
        {
            Assert.Equal("2:3 Semantic: 'a' needs a type: number, integer or text", Run("params:\n  a:\n    default: 3\nprint:\n  - a\n"));
        }

        [Fact]
        public void Reports_a_section_of_the_wrong_shape()
        {
            Assert.Equal(
                "1:9 Semantic: Expected a mapping, found '3'\n3:3 Semantic: Expected a sequence, found a mapping",
                Run("params: 3\nprint:\n  a: 1\n"));
        }

        /// <summary>For(calculation) adds the calculation's own names to the authored schema.</summary>
        [Fact]
        public void Adds_the_calculation_s_names_to_the_schema()
        {
            Assert.Equal(
                """["principal","rate","years","currency","monthly_rate","months","payment","total","interest"]""",
                CalcSchema.For(Loan)["$defs"]!["Expression"]!["examples"]!.ToJsonString());
        }

        /// <summary>Without a calculation it is calc.schema.json as written.</summary>
        [Fact]
        public void Gives_the_authored_schema()
        {
            var authored = JsonNode.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "samples/YamlCalc/calc.schema.json")));
            Assert.True(JsonNode.DeepEquals(authored, CalcSchema.For()));
        }

        private static string Run(string text) => Program.Run(text);

        private static string Root()
        {
            var directory = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (!System.IO.File.Exists(System.IO.Path.Combine(directory!.FullName, "MiniDsl.slnx")))
            {
                directory = directory.Parent;
            }

            return directory.FullName;
        }
    }
}
