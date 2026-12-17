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
                [GeneratedLexer("expression.ebnf", Terminals = new[] { "Name", "Number", "Text" })]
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
        /// The language with <paramref name="options"/> on its parser, and a method that parses a
        /// text and runs <paramref name="body"/> on it, with the parse's result and its root.
        /// </summary>
        private static Func<string, string> Run(string options, string body)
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

                        /// <summary>The first node of the kind, outermost first.</summary>
                        private static ExpressionParser.Node? Find(ExpressionParser.Node node, ExpressionParser.Kind kind) =>
                            node.Kind == kind ? node : node.Children.OfType<ExpressionParser.Node>().Select(child => Find(child, kind)).FirstOrDefault(found => found != null);
                    }
                }
                """;
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var compilation = CSharpCompilation.Create(
                "Expression" + Guid.NewGuid().ToString("N"),
                new[] { Language.Replace("OPTIONS", options), driver }.Select(source => CSharpSyntaxTree.ParseText(source, parse)),
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(
                    new[] { new ParserGenerator().AsSourceGenerator() },
                    ImmutableArray.Create<AdditionalText>(new GrammarText()),
                    parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));

            using var stream = new MemoryStream();
            Assert.True(output.Emit(stream).Success);
            return Assembly.Load(stream.ToArray()).GetType("Demo.Driver")!.GetMethod("Run")!.CreateDelegate<Func<string, string>>();
        }

        private sealed class GrammarText : AdditionalText
        {
            public override string Path => "/repo/expression.ebnf";

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(Grammar);
        }
    }
}
