using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// A choice whose options share their first token, here <c>@</c>: when no option fits, the error
    /// is at the token after it, and says what each option expects there.
    /// </summary>
    public class SharedTokenErrorTests
    {
        /// <summary>One option starts with the token through a production, and one is a line with a block under it.</summary>
        private const string Grammar = """
            Doc     ::= Entry ( NEWLINE Entry )*
            Entry   ::= '@' 'field' Name
                      | '@' 'where' INDENT Other ( NEWLINE Other )* DEDENT
                      | Other
            Other   ::= '@' Name Name?
            Name    ::= [a-z]+
            """;

        private const string Source = """
            using System.Linq;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("demo.ebnf", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Name" })]
                public static partial class DemoLexer
                {
                }

                [GeneratedParser(typeof(DemoLexer))]
                public static partial class DemoParser
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(DemoLexer.Token token) => null;

                    public static string Show(string text) =>
                        string.Join(" | ", Parse(text, new DemoLexer.Problems()).Diagnostics.Select(d => $"{d.Span}: {d.Message}"));
                }
            }
            """;

        [Theory]
        [InlineData("@field a\n@where\n  @x y\n@z\n", "")]
        [InlineData("@field a\n@@\n@field b\n", "[10..11): Expected 'field', 'where' or Name, found '@'")]
        [InlineData("@field a\n@@\n", "[10..11): Expected 'field', 'where' or Name, found '@'")]
        public void An_error_after_a_shared_token_says_what_each_option_expects(string text, string expected) => Assert.Equal(expected, Show(text));

        private static string Show(string text)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "Shared",
                new[] { CSharpSyntaxTree.ParseText(Source, parse) },
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(new[] { new ParserGenerator().AsSourceGenerator() }, ImmutableArray.Create<AdditionalText>(new Text()), parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out var diagnostics);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            var context = new AssemblyLoadContext("shared", isCollectible: true);
            try
            {
                stream.Position = 0;
                return (string)context.LoadFromStream(stream).GetType("Demo.DemoParser")!.GetMethod("Show")!.Invoke(null, new object[] { text })!;
            }
            finally
            {
                context.Unload();
            }
        }

        private sealed class Text : AdditionalText
        {
            public override string Path => "/demo/demo.ebnf";

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(Grammar);
        }
    }
}
