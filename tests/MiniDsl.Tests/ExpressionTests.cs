using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// A language of one-line expressions, with a production for each level of precedence, built
    /// with the generator and run: the lexer and parser alone, with a walk of the tree.
    /// </summary>
    public class ExpressionTests
    {
        private const string Grammar = """
            Expression  ::= Either ( '??' Either )*
            Either      ::= Both ( '||' Both )*
            Both        ::= Comparison ( '&&' Comparison )*
            Comparison  ::= Sum ( Comparator Sum )?
            Comparator  ::= '==' | '!=' | '<=' | '>=' | '<' | '>'
            Sum         ::= Product ( SumOperator Product )*
            SumOperator ::= '+' | '-'
            Product     ::= Unary ( ProductOperator Unary )*
            ProductOperator ::= '*' | '/'
            Unary       ::= Prefix? Path
            Prefix      ::= '!' | '-'
            Path        ::= Primary Member*
            Member      ::= '.' Name Arguments?
            Arguments   ::= '(' ( Expression ( ',' Expression )* )? ')'
            Primary     ::= Number | Text | Literal | Call | Group
            Literal     ::= 'true' | 'false'
            Call        ::= Name Arguments?
            Group       ::= '(' Expression ')'
            Name        ::= [a-z_] [a-z0-9_]*
            Number      ::= [0-9]+ ( '.' [0-9]+ )?
            Text        ::= '"' [^"#xA]* '"'
            """;

        private const string Language = """
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("expression.ebnf", Terminals = new[] { TERMINALS })]
                public static partial class ExpressionLexer
                {
                }

                [GeneratedParser(typeof(ExpressionLexer)OPTIONS)]
                public static partial class ExpressionParser
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(ExpressionLexer.Token token) => null;
                }
            }
            """;

        /// <summary>A choice of punctuation reads as an enum, so a walk can tell which operator the text has.</summary>
        [Fact]
        public void Reads_operators_as_enums()
        {
            var run = Run("", """
                var sum = ExpressionParser.SumSyntax.From(Find(root, ExpressionParser.Kind.Sum))!;
                var comparison = ExpressionParser.ComparisonSyntax.From(Find(root, ExpressionParser.Kind.Comparison))!;
                return string.Join(" ", sum.SumOperators) + ", " + comparison.Comparator;
                """);

            Assert.Equal("Plus Minus Plus, LessThanEquals", run("a + b - c + d <= 5"));
            Assert.Equal(", ", run("a"));
        }

        /// <summary>
        /// A text nests as deep as MaxDepth, 64 unless the attribute gives another, and a deeper
        /// one gets one syntax error, where its first level too many starts. The tree still holds
        /// every token.
        /// </summary>
        [Theory]
        [InlineData("", 64)]
        [InlineData(", MaxDepth = 3", 3)]
        public void Limits_how_deep_a_text_nests(string options, int limit)
        {
            var run = Run(options, """
                var errors = result.Diagnostics.Select(d => $"{d.Span.Start} {d.Message} {d.TooDeep} '{d.Expected}' {d.At}");
                return string.Join("\n", errors) + (Text(root) == text ? "" : " lost tokens");
                """);

            foreach (var (open, at) in new[] { ("(", "Group_Expression"), ("f(", "Arguments_OpenParen_Expression") })
            {
                string Nested(int levels) => string.Concat(Enumerable.Repeat(open, levels)) + "1" + new string(')', levels);

                Assert.Equal("", run(Nested(limit)));
                var expected = $"{open.Length * (limit + 1)} Nested more than {limit} deep True '' {at}";
                Assert.Equal(expected, run(Nested(limit + 1)));
                Assert.Equal(expected, run(Nested(20000)));
                // With no closing brackets, the depth is still the one error.
                Assert.Equal(expected, run(string.Concat(Enumerable.Repeat(open, 20000))));
            }

            // Long isn't deep.
            Assert.Equal("", run("(1)" + string.Concat(Enumerable.Repeat("+(1)", 500))));
        }

        /// <summary>Indented blocks nest too: each line that is too deep gets an error, and the lines after it are read.</summary>
        [Fact]
        public void Limits_how_deep_blocks_nest()
        {
            var run = Run(
                ", MaxDepth = 2",
                """
                return string.Join("\n", result.Diagnostics.Select(d => $"{d.Span.Start} {d.Message}")) + "\n" + Text(root).Trim();
                """,
                "File ::= Item ( NEWLINE Item )*\nItem ::= Name Block?\nBlock ::= INDENT Item ( NEWLINE Item )* DEDENT\nName ::= [a-z0-9]+\n",
                "\"Name\", \"NEWLINE\", \"INDENT\", \"DEDENT\"");

            Assert.Equal(
                new[] { "18 Nested more than 2 deep", "37 Nested more than 2 deep" },
                run("a\n  b\n    c\n      d1\n        e\n      d2\n    c2\n  b2\na2").Split('\n').Take(2));
        }

        /// <summary>The default limit fits in a small stack, so a text can't end the process.</summary>
        [Fact]
        public void The_default_depth_fits_in_a_small_stack()
        {
            var run = Run("", "return result.Diagnostics.Count.ToString();");
            string? count = null;
            var thread = new Thread(() => count = run(string.Concat(Enumerable.Repeat("f(", 20000))), maxStackSize: 512 * 1024);
            thread.Start();
            thread.Join();

            Assert.Equal("1", count);
        }

        /// <summary>
        /// With Operators, a level that reads no operator makes no node: the tree holds only the
        /// levels the text uses, and the top.
        /// </summary>
        [Theory]
        [InlineData("1", "Expression(Primary(1))")]
        [InlineData("a + b * 2 - c", "Expression(Sum(Primary(Call(a)) SumOperator(+) Product(Primary(Call(b)) ProductOperator(*) Primary(2)) SumOperator(-) Primary(Call(c))))")]
        [InlineData("a ?? b", "Expression(Primary(Call(a)) ?? Primary(Call(b)))")]
        [InlineData("-(a.b)", "Expression(Unary(Prefix(-) Primary(Group(( Expression(Path(Primary(Call(a)) Member(. b))) )))))")]
        public void Leaves_out_the_levels_that_read_no_operator(string text, string expected)
        {
            Assert.Equal(expected, Run(Operators, "return Dump(root);")(text));
        }

        /// <summary>Every level of operators reads through one view, so a walk has one case for them all.</summary>
        [Theory]
        [InlineData("1", "1")]
        [InlineData("a + b * 2 - c", "(a Plus (b Asterisk 2) Minus c)")]
        [InlineData("a ?? b || c && d == e + f / g", "(a QuestionQuestion (b BarBar (c AmpersandAmpersand (d EqualsEquals (e Plus (f Slash g))))))")]
        [InlineData("(a + b) * -c.d", "((a Plus b) Asterisk Minus c.d)")]
        [InlineData("((a))", "a")]
        [InlineData("!f(a + 1, b).c", "Exclamation f((a Plus 1), b).c")]
        public void Reads_every_level_through_one_view(string text, string expected)
        {
            Assert.Equal(expected, Run(Operators, Walk)(text));
        }

        /// <summary>
        /// A text that stops early keeps what it read, through the same views, and its tree has no
        /// level without an operator either.
        /// </summary>
        [Theory]
        [InlineData("a +", "(a Plus ?)", "Expression(Sum(Primary(Call(a)) SumOperator(+) Error()))")]
        [InlineData("a + b *", "(a Plus (b Asterisk ?))", "Expression(Sum(Primary(Call(a)) SumOperator(+) Product(Primary(Call(b)) ProductOperator(*) Error())))")]
        [InlineData("a b", "a", "Expression(Primary(Call(a)) Error(b))")]
        [InlineData("a + b c", "(a Plus b)", "Expression(Sum(Primary(Call(a)) SumOperator(+) Primary(Call(b))) Error(c))")]
        [InlineData("-", "Minus ?", "Expression(Unary(Prefix(-) Error()))")]
        [InlineData("(a", "a", "Expression(Primary(Group(( Expression(Primary(Call(a))) Error())))")]
        [InlineData("*", "?", "Expression(Error(*))")]
        public void Reads_what_a_broken_text_holds(string text, string expected, string tree)
        {
            Assert.Equal(expected, Run(Operators, Walk)(text));
            Assert.Equal(tree, Run(Operators, "return Dump(root);")(text));
        }

        /// <summary>An operator's span is its own, for an error about it, and an operand gives its node.</summary>
        [Fact]
        public void Gives_the_spans_of_operators_and_operands()
        {
            var run = Run(Operators, """
                var operation = root.Children.Select(ExpressionParser.ExpressionOperationSyntax.From).Single()!;
                return operation.First.Node.Span + " " + string.Join(" ", operation.Rest.Select(part => part.OperatorSpan + " " + part.Operand!.Value.Node.Span));
                """);

            Assert.Equal("[0..2) [3..4) [5..11) [12..13) [14..15)", run("aa + bb * 1 - c"));
        }

        /// <summary>A long operation is one node, so it uses no depth, and the limit is still one level per bracket.</summary>
        [Fact]
        public void Operators_take_no_depth()
        {
            var run = Run(Operators, "return result.Diagnostics.Count + \" \" + root.Children.Count + \" \" + Text(root).Length;");

            Assert.Equal("0 1 4001", run("a" + string.Concat(Enumerable.Repeat("+b", 2000))));
            Assert.Equal("0 1 129", run(new string('(', 64) + "a" + new string(')', 64)));
            Assert.StartsWith("1 ", run(new string('(', 65) + "a" + new string(')', 65)));
        }

        /// <summary>
        /// A level can read something other than operators between two operands. It has a view of
        /// its own, in the same union, whose properties find their operands whatever level each is.
        /// </summary>
        private const string MixedGrammar = """
            Filter      ::= Rule
            Rule        ::= 'when' Expression | 'sum' Sum
            Expression  ::= Conditional
            Conditional ::= Either ( '?' Expression ':' Conditional )?
            Either      ::= Test ( 'or' Test )*
            Test        ::= Sum ( Comparison | 'between' Sum 'and' Sum | 'in' '(' Sum ( ',' Sum )* ')' )?
            Comparison  ::= ( '==' | 'is' 'not' /*= IsNot */ ) Sum
            Sum         ::= Product ( '+' Product | '-' Product /*= Subtract */ )*
            Product     ::= Unary ( ( '*' | '/' ) Unary )*
            Unary       ::= '-' Unary | '!' Unary | Power
            Power       ::= Primary ( '^' Unary )?
            Primary     ::= Number | Name | '(' Expression ')' /*= Group */
            Name        ::= [a-z]+
            Number      ::= [0-9]+
            """;

        [Theory]
        [InlineData("when a", "a")]
        [InlineData("when a ? b + 1 : c ? d : -e", "(a ? (b Plus 1) : (c ? d : Minus e))")]
        [InlineData("when a + 1 between -b and c * 2 or d", "(((a Plus 1) between Minus b and (c Asterisk 2)) Or d)")]
        [InlineData("when a in (1, b - 2, !c)", "(a in 1, (b Subtract 2), Exclamation c)")]
        [InlineData("when a * 2 is not b / c", "((a Asterisk 2) IsNot (b Slash c))")]
        [InlineData("when 2 ^ 3 ^ -x", "(2 Caret (3 Caret Minus x))")]
        [InlineData("when - 2 ^ 3", "Minus (2 Caret 3)")]
        [InlineData("when (a == b)", "(a EqualsEquals b)")]
        [InlineData("sum a + b", "(a Plus b)")]
        [InlineData("sum a", "a")]
        [InlineData("when a ? b", "(a ? b : ?)")]
        [InlineData("when a ?", "(a ? ? : ?)")]
        [InlineData("when a between b", "(a between b and ?)")]
        [InlineData("when a in (b,", "(a in b)")]
        [InlineData("when a is", "(a  ?)")]
        public void Reads_levels_that_are_more_than_operators(string text, string expected)
        {
            var run = Run(
                Operators,
                """
                    return ExpressionParser.FilterSyntax.From(root)!.Rule!.Choice switch
                    {
                        ExpressionParser.WhenRuleSyntax rule => Show(rule.Expression?.Choice),
                        ExpressionParser.SumRuleSyntax sum => Show(sum.Sum),
                        null => "nothing",
                    };
                }

                private static string Show(ExpressionParser.ExpressionChoice? expression) => expression switch
                {
                    ExpressionParser.ExpressionOperationSyntax operation => "(" + Show(operation.First) + string.Concat(operation.Rest.Select(part => $" {part.Operator} {Show(part.Operand)}")) + ")",
                    ExpressionParser.ConditionalSyntax conditional => $"({Show(conditional.Either)} ? {Show(conditional.Expression?.Choice)} : {Show(conditional.Conditional)})",
                    ExpressionParser.TestSyntax { Comparison: { } comparison } test => $"({Show(test.Sums[0])} {comparison.Kind} {Show(comparison.Sum)})",
                    ExpressionParser.TestSyntax test when test.Node.HasRun("'between'") => $"({Show(test.Sums[0])} between {Show(test.Sums[1])} and {(test.Sums.Count > 2 ? Show(test.Sums[2]) : "?")})",
                    ExpressionParser.TestSyntax test when test.Node.HasRun("'in'") => $"({Show(test.Sums[0])} in {string.Join(", ", test.Sums.Skip(1).Select(sum => Show(sum)))})",
                    ExpressionParser.TestSyntax test => Show(test.Sums[0]),
                    ExpressionParser.UnarySyntax unary => unary.Kind + " " + Show(unary.Unary),
                    ExpressionParser.PrimarySyntax primary => primary.Choice switch
                    {
                        ExpressionParser.NumberToken number => number.Text,
                        ExpressionParser.NameToken name => name.Text,
                        ExpressionParser.GroupPrimarySyntax group => Show(group.Expression?.Choice),
                        null => "?",
                    },
                    null => "?",
                };

                private static void Unused()
                {
                """,
                MixedGrammar,
                "\"Name\", \"Number\"");

            Assert.Equal(expected, run(text));
        }

        /// <summary>
        /// With lines, what is wrong with a line stays in it, and the next line is read. Each
        /// production Operators names has levels of its own, and one can be the operand of another.
        /// </summary>
        [Fact]
        public void Reads_levels_on_lines_and_under_each_other()
        {
            var run = Run(
                ", Operators = new[] { \"Condition\", \"Expression\" }",
                """
                    return string.Join("; ", ExpressionParser.FileSyntax.From(root)!.Lines.Select(line => line switch
                    {
                        ExpressionParser.ConditionSyntax condition => Show(condition.Choice),
                        ExpressionParser.ErrorSyntax => "error",
                        _ => "other",
                    })) + " | " + string.Join("; ", result.Diagnostics.Select(d => d.Span.Start + " " + d.Message));
                }

                private static string Show(ExpressionParser.ConditionChoice? condition) => condition switch
                {
                    ExpressionParser.ConditionOperationSyntax operation => "(" + Show(operation.First) + string.Concat(operation.Rest.Select(part => $" {part.Operator} {Show(part.Operand)}")) + ")",
                    ExpressionParser.NotSyntax not => "Not " + Show(not.Not),
                    ExpressionParser.ExpressionSyntax expression => Show(expression.Choice),
                    null => "?",
                };

                private static string Show(ExpressionParser.ExpressionChoice? expression) => expression switch
                {
                    ExpressionParser.ExpressionOperationSyntax operation => "[" + Show(operation.First) + string.Concat(operation.Rest.Select(part => $" {part.Operator} {Show(part.Operand)}")) + "]",
                    ExpressionParser.PrimarySyntax primary => Text(primary.Node),
                    null => "?",
                };

                private static void Unused()
                {
                """,
                """
                File       ::= Condition ( NEWLINE Condition )*
                Condition  ::= And ( 'or' And )*
                And        ::= Not ( 'and' Not )*
                Not        ::= 'not' Not | Expression
                Expression ::= Sum ( '==' Sum )?
                Sum        ::= Primary ( '+' Primary )*
                Primary    ::= Name | Number
                Name       ::= [a-z]+
                Number     ::= [0-9]+
                """,
                "\"Name\", \"Number\", \"NEWLINE\"");

            Assert.Equal(
                "(a Or (Not b And [[c Plus 1] EqualsEquals d])); a; [a Plus ?]; error; b | "
                + "28 Expected the end of the line, found Name 'b'; "
                + "33 Expected Name or Number, found the end of the line; "
                + "34 Expected 'not', Name or Number, found '=='",
                run("a or not b and c + 1 == d\na b\na +\n== 2\nb"));
        }

        private const string Operators = ", Operators = new[] { \"Expression\" }";

        /// <summary>The expression as text, with a bracket around each operation: a walk of the typed tree.</summary>
        private const string Walk = """
                return Show(ExpressionParser.ExpressionSyntax.From(root)!.Choice);
            }

            private static string Show(ExpressionParser.ExpressionChoice? expression) => expression switch
            {
                ExpressionParser.ExpressionOperationSyntax operation => "(" + Show(operation.First) + string.Concat(operation.Rest.Select(part => $" {part.Operator} {Show(part.Operand)}")) + ")",
                ExpressionParser.UnarySyntax unary => unary.Prefix + " " + Show(unary.Path),
                ExpressionParser.PathSyntax path => Show(path.Primary) + string.Concat(path.Members.Select(member => "." + member.Name)),
                ExpressionParser.PrimarySyntax primary => Show(primary),
                null => "?",
            };

            private static string Show(ExpressionParser.PrimarySyntax? primary) => primary?.Choice switch
            {
                ExpressionParser.NumberToken number => number.Text,
                ExpressionParser.TextToken text => text.Text,
                ExpressionParser.Literal literal => literal.ToString(),
                ExpressionParser.CallSyntax call => call.Name + (call.Arguments is { } arguments ? "(" + string.Join(", ", arguments.Expressions.Select(argument => Show(argument.Choice))) + ")" : ""),
                ExpressionParser.GroupSyntax group => Show(group.Expression?.Choice),
                null => "?",
            };

            private static void Unused()
            {
            """;

        /// <summary>
        /// The language of <paramref name="grammar"/> with <paramref name="options"/> on its parser, and a method that parses a
        /// text and runs <paramref name="body"/> on it, with the parse's result and its root.
        /// </summary>
        private static Func<string, string> Run(string options, string body, string grammar = Grammar, string terminals = "\"Name\", \"Number\", \"Text\"")
        {
            var driver = $$"""
                using System.Collections.Generic;
                using System.Linq;

                namespace Demo
                {
                    public static class Driver
                    {
                        public static string Run(string text)
                        {
                            var result = ExpressionParser.Parse(text, new ExpressionLexer.Problems());
                            var root = result.Root;
                            {{body}}
                        }

                        /// <summary>The text of the tokens in the tree.</summary>
                        private static string Text(ExpressionParser.Element element) => element switch
                        {
                            ExpressionParser.Node node => string.Concat(node.Children.Select(Text)),
                            ExpressionParser.Leaf leaf => leaf.Token.Text,
                            _ => "",
                        };

                        /// <summary>The tree: each node's kind, with its children in brackets, and each token's text.</summary>
                        private static string Dump(ExpressionParser.Element element) => element switch
                        {
                            ExpressionParser.Node node => node.Kind + "(" + string.Join(" ", node.Children.Select(Dump)) + ")",
                            ExpressionParser.Leaf leaf => leaf.Token.Text,
                            _ => "",
                        };

                        /// <summary>The first node of the kind, outermost first.</summary>
                        private static ExpressionParser.Node? Find(ExpressionParser.Node node, ExpressionParser.Kind kind) =>
                            node.Kind == kind ? node : node.Children.OfType<ExpressionParser.Node>().Select(child => Find(child, kind)).FirstOrDefault(found => found != null);
                    }
                }
                """;
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var compilation = CSharpCompilation.Create(
                "Expression" + Guid.NewGuid().ToString("N"),
                new[] { Language.Replace("OPTIONS", options).Replace("TERMINALS", terminals), driver }.Select(source => CSharpSyntaxTree.ParseText(source, parse)),
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(
                    new[] { new ParserGenerator().AsSourceGenerator() },
                    ImmutableArray.Create<AdditionalText>(new GrammarText(grammar)),
                    parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            var errors = string.Join("\n", output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.True(errors.Length == 0, errors);

            using var stream = new MemoryStream();
            Assert.True(output.Emit(stream).Success);
            return Assembly.Load(stream.ToArray()).GetType("Demo.Driver")!.GetMethod("Run")!.CreateDelegate<Func<string, string>>();
        }

        private sealed class GrammarText(string text) : AdditionalText
        {
            public override string Path => "/repo/expression.ebnf";

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
        }
    }
}
