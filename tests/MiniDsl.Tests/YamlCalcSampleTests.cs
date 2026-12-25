using System.Collections.Generic;
using System.Linq;
using YamlCalc;

namespace MiniDsl.Tests
{
    /// <summary>
    /// The YAML calculation in samples/YamlCalc: SharpYaml reads the YAML, a written Lex turns its
    /// events into tokens, and LexRange reads the expressions in the scalars. A let can use the
    /// params and the lets above it, and positions are the YAML's own.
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

        /// <summary>A param, a let or a name in an expression can be named after a keyword: KeywordsAllowedAs reads it as a Name there.</summary>
        [Fact]
        public void Reads_a_keyword_as_a_name_in_a_param_a_let_and_an_expression()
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
        /// The lexer gives nested mappings as blocks, with NEWLINE between entries, so the parser
        /// goes on after an entry it can't read, and the entries after it are checked.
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
            var let = Nodes(result.Syntax.Node).Single(n => n.Kind == CalcParser.Kind.Let);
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
                + "27:16 Syntax: Expected '-', Number, Text, Name or '(', found the end of the mapping\n"
                + "31:5 Semantic: There is no param or value 'intrest'. Did you mean 'interest'?",
                Run(System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "samples/YamlCalc/examples/broken.yaml"))));
        }

        [Fact]
        public void Reports_a_section_the_grammar_has_no_place_for()
        {
            Assert.Equal("1:1 Semantic: Unknown section 'lets'. Did you mean 'let'?", Run("lets:\n  a: 1\n"));
        }

        /// <summary>CalcSchema, which MiniDsl.Yaml writes from calc.ebnf: params and let are mappings of any names, print a sequence, and no other key.</summary>
        [Fact]
        public void Gives_the_JSON_Schema_of_a_calculation()
        {
            const string s = """{"type":["string","number","boolean"]}""";
            var schema = CalcSchema.Of();
            Assert.Equal("""["params","let","print"]""", new System.Text.Json.Nodes.JsonArray(schema["properties"]!.AsObject().Select(p => (System.Text.Json.Nodes.JsonNode?)p.Key).ToArray()).ToJsonString());
            Assert.Equal("false", schema["additionalProperties"]!.ToJsonString());
            Assert.Equal($$$"""{"type":"object","properties":{"type":{{{s}}},"default":{{{s}}}},"additionalProperties":false}""", schema["properties"]!["params"]!["additionalProperties"]!.ToJsonString());
            Assert.Equal($$$"""{"type":"object","additionalProperties":{{{s}}}}""", schema["properties"]!["let"]!.ToJsonString());
            Assert.Equal($$$"""{"type":"array","items":{{{s}}}}""", schema["properties"]!["print"]!.ToJsonString());
        }

        /// <summary>CalcSchemaHooks: descriptions, the types a param can have, a param's required type, and the calculation's own names.</summary>
        [Fact]
        public void Adds_descriptions_types_and_the_calculation_s_names_to_the_schema()
        {
            var schema = CalcSchema.For(Loan);
            var param = schema["properties"]!["params"]!["additionalProperties"]!;
            Assert.Equal("""["number","integer","text"]""", param["properties"]!["type"]!["enum"]!.ToJsonString());
            Assert.Equal("""["type"]""", param["required"]!.ToJsonString());
            Assert.Equal(
                """["principal","rate","years","currency","monthly_rate","months","payment","total","interest"]""",
                schema["properties"]!["print"]!["items"]!["examples"]!.ToJsonString());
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
