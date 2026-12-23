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
    /// A token's extent, which a Lex the class writes can give apart from its span: the parser
    /// builds each node from its tokens' extents, and the token keeps its span for highlights
    /// and errors.
    /// </summary>
    public class TokenExtentTests
    {
        private const string Grammar = "List ::= Item+\nItem ::= Name\n";

        /// <summary>
        /// A lexer of names, where a quoted name's token is the name, and its extent takes in the
        /// quotes; with a parser, and Show, which gives each node's span and each leaf's.
        /// </summary>
        private const string Source = """
            using System.Collections.Generic;
            using System.Linq;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("demo.ebnf", Terminals = new[] { "Name" })]
                public static partial class DemoLexer
                {
                    public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
                    {
                        var tokens = new List<Token>();
                        var at = 0;
                        foreach (var word in text.Split(' '))
                        {
                            tokens.Add(word.StartsWith("\"")
                                ? new Token(TokenKind.Name, word.Trim('"'), new Span(at + 1, word.Length - 2), new Span(at, word.Length))
                                : new Token(TokenKind.Name, word, new Span(at, word.Length)));
                            at += word.Length + 1;
                        }

                        tokens.Add(new Token(TokenKind.EndOfFile, "", new Span(text.Length, 0)));
                        return tokens;
                    }
                }

                [GeneratedParser(typeof(DemoLexer))]
                public static partial class DemoParser
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(DemoLexer.Token token) => null;

                    public static string Show(string text) => string.Join(" | ", Lines(Parse(text, new DemoLexer.Problems()).Root));

                    private static IEnumerable<string> Lines(Element element) => element switch
                    {
                        Node node => node.Children.SelectMany(Lines).Prepend($"{node.Kind} {node.Span}"),
                        Leaf leaf => new[] { $"{leaf.Token.Text} {leaf.Span} in {leaf.Token.Extent}" },
                        _ => Enumerable.Empty<string>(),
                    };
                }
            }
            """;

        [Fact]
        public void Builds_nodes_from_the_tokens_extents()
        {
            Assert.Equal(
                "List [0..9) | Item [0..5) | ant [1..4) in [0..5) | Item [6..9) | bee [6..9) in [6..9)",
                Show("\"ant\" bee"));
        }

        [Fact]
        public void Gives_a_token_its_span_as_extent_unless_the_lexer_gives_more()
        {
            Assert.Equal(
                "List [0..7) | Item [0..3) | ant [0..3) in [0..3) | Item [4..7) | bee [4..7) in [4..7)",
                Show("ant bee"));
        }

        private static string Show(string text)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "Extents",
                new[] { CSharpSyntaxTree.ParseText(Source, parse) },
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(new[] { new ParserGenerator().AsSourceGenerator() }, new[] { new Text("/demo/demo.ebnf", Grammar) }, parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out var diagnostics);
            Assert.Empty(diagnostics.Select(d => d.ToString()));

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));

            var context = new AssemblyLoadContext(null, isCollectible: true);
            try
            {
                stream.Position = 0;
                var show = context.LoadFromStream(stream).GetType("Demo.DemoParser")!.GetMethod("Show")!;
                return (string)show.Invoke(null, new object[] { text })!;
            }
            finally
            {
                context.Unload();
            }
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
