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
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));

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
