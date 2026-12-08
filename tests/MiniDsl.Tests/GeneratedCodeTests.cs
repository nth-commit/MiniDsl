using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using VerifyTests;
using static VerifyXunit.Verifier;

namespace MiniDsl.Tests
{
    /// <summary>
    /// The code the parser generator writes, kept in GeneratedCode/ as one snapshot per
    /// generated file: X#Y.Parser.g.verified.cs. A change to the generator shows up there
    /// as a diff. Run with UPDATE_SNAPSHOTS=1 to accept the new code.
    /// </summary>
    public class GeneratedCodeTests
    {
        private const string Calc = """
            File   ::= Line ( NEWLINE Line )*
            Line   ::= Let | Print
            Let    ::= 'let' Name '=' Number
            Print  ::= 'print' Name
            """;

        private const string CalcClass = """
            using MiniDsl;

            namespace Demo
            {
                [GeneratedParser(typeof(CalcLexer))]
                internal static partial class Calc
                {
                    private static partial string? ExpectedLabel(Expectation at) => at switch
                    {
                        Kind.Line => "a statement",
                        _ => null,
                    };

                    private static partial string? FoundLabel(CalcLexer.Token token) => null;
                }
            }
            """;

        /// <summary>The lexer: the token types, Matches and the Lex hook.</summary>
        private const string CalcLexerClass = """
            using System.Collections.Generic;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
                internal static partial class CalcLexer
                {
                    internal static partial IReadOnlyList<Token> Lex(string text, Problems problems) => throw new System.NotImplementedException();
                }
            }
            """;

        /// <summary>The lexer's token types, Matches and the Lex hook.</summary>
        [Fact]
        public Task Calc_lexer() =>
            VerifyGenerated(new[] { CalcLexerClass }, "calc.ebnf", Calc, compiles: true);

        /// <summary>
        /// A small grammar, with a choice of productions, recovery by lines, a union for Line,
        /// and the types the compiler needs for unions.
        /// </summary>
        [Fact]
        public Task Calc_parser() =>
            VerifyGenerated(new[] { CalcLexerClass, CalcClass }, "calc.ebnf", Calc, compiles: true, skip: "CalcLexer.");

        /// <param name="compiles">Whether the source and the generated code compile on their own, which the test checks.</param>
        /// <param name="skip">The start of the names of generated files another test keeps.</param>
        private static Task VerifyGenerated(string[] sources, string grammarName, string grammar, bool compiles, string? skip = null)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var compilation = CSharpCompilation.Create(
                "Generated",
                sources.Select(s => CSharpSyntaxTree.ParseText(s, parse)),
                TestReferences.Platform.Add(MetadataReference.CreateFromFile(typeof(TextSpan).Assembly.Location)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var driver = CSharpGeneratorDriver.Create(
                new[] { new MiniDsl.ParserGenerator().AsSourceGenerator() },
                ImmutableArray.Create<AdditionalText>(new Text("/repo/" + grammarName, grammar)),
                parse);
            var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
            var result = run.GetRunResult().Results.Single();

            Assert.Empty(result.Diagnostics.Select(d => d.ToString()));
            if (compiles)
            {
                Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            }

            var targets = result.GeneratedSources
                .Where(s => skip == null || !s.HintName.StartsWith(skip, System.StringComparison.Ordinal))
                .OrderBy(s => s.HintName, System.StringComparer.Ordinal)
                .Select(s => new Target("cs", s.SourceText.ToString(), Path.GetFileNameWithoutExtension(s.HintName)));
            return Verify(targets).UseDirectory("GeneratedCode");
        }

        private sealed class Text : AdditionalText
        {
            private readonly string _text;

            public Text(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }
    }
}
