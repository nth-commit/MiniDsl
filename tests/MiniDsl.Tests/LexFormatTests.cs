using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// A lexer with a Format: the generator writes the declaration of Lex and LexRange, for the
    /// format's generator to write Lex over, and reports (PG021) why that can't work.
    /// </summary>
    public class LexFormatTests
    {
        private const string Grammar = """
            Shop  ::= Entry ( NEWLINE Entry )*
            Entry ::= 'name' Word | 'items' INDENT Item ( NEWLINE Item )* DEDENT
            Item  ::= Word Number

            Word   ::= [a-z]+
            Number ::= [0-9]+
            """;

        private const string Lexer = """
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("shop.ebnf", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Word", "Number" }OPTIONS)]
                public static partial class ShopLexer
                {
                    LEX
                }
            }
            """;

        [Fact]
        public void Declares_Lex_and_writes_LexRange_for_the_formats_generator()
        {
            var (compilation, diagnostics) = Generate(", Format = \"yaml\"");
            Assert.Empty(diagnostics);
            var lexer = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("ShopLexer.Tokens.g.cs")).ToString();
            Assert.Contains("public static partial global::System.Collections.Generic.IReadOnlyList<Token> Lex(string text, global::Demo.ShopLexer.Problems problems);", lexer);
            Assert.Contains("public static global::System.Collections.Generic.IReadOnlyList<Token> LexRange(string text, int start, int length, global::Demo.ShopLexer.Problems problems)", lexer);
        }

        [Fact]
        public void Reports_a_class_that_writes_Lex_too()
        {
            var (_, diagnostics) = Generate(", Format = \"yaml\"", lex: "public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) => new Token[0];");
            Assert.Equal(
                "PG021: ShopLexer has Format = \"yaml\", but the class writes Lex, which the format's generator writes; leave one out",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_a_terminal_LexRange_cant_read()
        {
            var (_, diagnostics) = Generate(", Format = \"yaml\"", grammar: Grammar.Replace("Word   ::= [a-z]+", "Word   ::= [a-z] Word?"));
            Assert.Equal(
                "PG021: ShopLexer has Format = \"yaml\", but the format's Lex reads with LexRange, and the generator can't write LexRange: the terminal Word's production refers to itself, through Word > Word",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Warns_that_SkipWhitespace_does_nothing_with_a_format()
        {
            var (_, diagnostics) = Generate(", Format = \"yaml\", SkipWhitespace = false");
            Assert.Equal(
                "PG018: SkipWhitespace does nothing: Format = \"yaml\" reads the text",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string options, string lex = "", string grammar = Grammar)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "FormatLexer",
                new[] { CSharpSyntaxTree.ParseText(Lexer.Replace("OPTIONS", options).Replace("LEX", lex), parse) },
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(new[] { new ParserGenerator().AsSourceGenerator() }, ImmutableArray.Create<AdditionalText>(new Text("/demo/shop.ebnf", grammar)), parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out var diagnostics);
            return (compilation, diagnostics);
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
