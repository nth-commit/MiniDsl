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

        /// <summary>A lexer whose class leaves Lex to the generator, which writes it from the grammar's Name and Number.</summary>
        private const string CalcWrittenLexerClass = """
            namespace Demo
            {
                [MiniDsl.GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
                internal static partial class CalcLexer
                {
                }
            }
            """;

        /// <summary>The compiler: Compile and ExpectedAt, and with Binds and BindingUnits, the Process hook and the binding.</summary>
        private const string CalcCompilerClass = """
            namespace Demo
            {
                [MiniDsl.GeneratedCompiler(typeof(Calc), Binds = typeof(string), BindingUnits = new[] { "File", "Line" })]
                internal static partial class CalcCompiler
                {
                    private static partial Bound<string> Process(BindingUnit unit, Binding binding) => Bound<string>.Absent;
                }
            }
            """;

        /// <summary>
        /// A compiler with an error type of its own, the union CalcError: each stage's problems get one of its
        /// cases, from LexicalError, SyntaxError, and the Bound.Error of Process.
        /// </summary>
        private const string CalcErrorsCompilerClass = """
            #nullable enable
            using System.Linq;
            using MiniDsl;
            using static Demo.Calc;

            namespace Demo
            {
                internal sealed record UnreadableText(int Length);

                internal sealed record MissingValue;

                internal sealed record InvalidSyntax(string Expected, string Found);

                internal sealed record UndefinedName(string Name);

                internal union CalcError(UnreadableText, MissingValue, InvalidSyntax, UndefinedName);

                [GeneratedCompiler(typeof(Calc), Binds = typeof(string), BindingUnits = new[] { "File", "Line" }, Error = typeof(CalcError))]
                internal static partial class CalcCompiler
                {
                    private static partial CalcError LexicalError(CalcLexer.Problem problem) => new UnreadableText(problem.Span.Length);

                    private static partial CalcError SyntaxError(Diagnostic error) => error.At switch
                    {
                        Position.Let_Equals => new MissingValue(),
                        _ => new InvalidSyntax(error.Expected, error.Found),
                    };

                    private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
                    {
                        FileSyntax file => Bound.All(file.Lines, line => line is LineSyntax read ? binding.Read<string>(read) : Bound<string>.Failed)
                            .Select(lines => string.Join("; ", lines)),
                        LineSyntax line => line.Choice switch
                        {
                            LetSyntax { Name: { } name, Number: { } number } => Bound<string>.Of(name.Text + " = " + number.Text),
                            PrintSyntax { Name: { Text: "pi" } } => Bound<string>.Of("3.14"),
                            PrintSyntax { Name: { } name } => Bound<string>.Error(name.Span, $"No variable is named '{name.Text}'", new UndefinedName(name.Text)),
                            _ => Bound<string>.Failed,
                        },
                    };
                }
            }
            """;

        /// <summary>
        /// The lexer's token types, Matches, the Lex hook and the types every stage shares; and
        /// the attributes, which every compilation gets.
        /// </summary>
        [Fact]
        public Task Calc_lexer() =>
            VerifyGenerated(new[] { CalcLexerClass }, "calc.ebnf", Calc, compiles: true, attributes: true);

        /// <summary>The lexer, with the Lex the generator writes from the grammar's lexical productions.</summary>
        [Fact]
        public Task Calc_generated_lexer() =>
            VerifyGenerated(new[] { CalcWrittenLexerClass }, "calc.ebnf", Calc + "\nName   ::= [A-Za-z] [A-Za-z0-9]*\nNumber ::= [0-9]+ ( '.' [0-9]+ )?\n", compiles: true);

        /// <summary>
        /// A lexer with layout and brackets: the Lex the generator writes makes INDENT and DEDENT
        /// from the lines' indentation, and none inside brackets.
        /// </summary>
        [Fact]
        public Task Outline_generated_lexer() =>
            VerifyGenerated(
                new[]
                {
                    """
                    namespace Demo
                    {
                        [MiniDsl.GeneratedLexer("outline.ebnf", Terminals = new[] { "Name", "NEWLINE", "INDENT", "DEDENT" }, Brackets = new[] { "()" })]
                        internal static partial class OutlineLexer
                        {
                        }
                    }
                    """,
                },
                "outline.ebnf",
                "File  ::= Item ( NEWLINE Item )*\nItem  ::= Name ( '(' Name* ')' )? Block?\nBlock ::= INDENT Item ( NEWLINE Item )* DEDENT\nName  ::= [a-z]+\n",
                compiles: true);

        /// <summary>A lexer that keeps whitespace: the Lex the generator writes skips nothing.</summary>
        [Fact]
        public Task Template_generated_lexer() =>
            VerifyGenerated(
                new[]
                {
                    """
                    namespace Demo
                    {
                        [MiniDsl.GeneratedLexer("template.ebnf", Terminals = new[] { "Text" }, SkipWhitespace = false)]
                        internal static partial class TemplateLexer
                        {
                        }
                    }
                    """,
                },
                "template.ebnf",
                "Template ::= ( Text | Hole )*\nHole     ::= '{' Text '}'\nText     ::= [^{}]+\n",
                compiles: true);

        /// <summary>
        /// A small grammar, with a choice of productions, recovery by lines, a union for Line,
        /// and the types the compiler needs for unions.
        /// </summary>
        [Fact]
        public Task Calc_parser() =>
            VerifyGenerated(new[] { CalcLexerClass, CalcClass }, "calc.ebnf", Calc, compiles: true, skip: new[] { "CalcLexer." });

        /// <summary>The compiler of the parser, with what it adds for Binds and BindingUnits.</summary>
        [Fact]
        public Task Calc_compiler() =>
            VerifyGenerated(new[] { CalcLexerClass, CalcClass, CalcCompilerClass }, "calc.ebnf", Calc, compiles: true, skip: new[] { "CalcLexer.", "Calc.", "UnionTypes." });

        /// <summary>The compiler with Error: a Problem of its own, the hooks that give its Error, and a Bound that takes one.</summary>
        [Fact]
        public Task Calc_compiler_with_errors() =>
            VerifyGenerated(
                new[] { CalcLexerClass, CalcClass, CalcErrorsCompilerClass },
                "calc.ebnf",
                Calc,
                compiles: true,
                skip: new[] { "CalcLexer.", "Calc.", "UnionTypes." });

        /// <param name="compiles">Whether the source and the generated code compile on their own, which the test checks.</param>
        /// <param name="skip">The starts of the names of generated files other tests keep.</param>
        /// <param name="attributes">Whether to keep the attributes the generator adds to every compilation, which one test keeps.</param>
        private static Task VerifyGenerated(string[] sources, string grammarName, string grammar, bool compiles, string[]? skip = null, bool attributes = false)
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
                .Where(s => skip == null || !skip.Any(start => s.HintName.StartsWith(start, System.StringComparison.Ordinal)))
                .Where(s => attributes || !(s.HintName.StartsWith("MiniDslAttributes.", System.StringComparison.Ordinal) || s.HintName.StartsWith("Microsoft.CodeAnalysis.", System.StringComparison.Ordinal)))
                .OrderBy(s => s.HintName, System.StringComparer.Ordinal)
                .Select(s => new Target("cs", s.SourceText.ToString(), Path.GetFileNameWithoutExtension(s.HintName)));
            // A lexer keeps the generator's version, which changes with each commit.
            var version = typeof(MiniDsl.ParserGenerator).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
            return Verify(targets).UseDirectory("GeneratedCode").AddScrubber(code => code.Replace(version, "VERSION"));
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
