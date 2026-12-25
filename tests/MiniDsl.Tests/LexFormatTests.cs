using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// A lexer marked by a format's attribute, whose class carries [GeneratedLexerFormat]: the
    /// generator writes the declaration of Lex and LexRange, for the format's generator to write Lex
    /// over, and reports (PG024) why that can't work.
    /// </summary>
    public class LexFormatTests
    {
        private const string Schema = """{ "type": "object", "properties": { "price": { "$ebnf": "Price" } }, "additionalProperties": false }""";

        private const string Grammar = """
            Price  ::= Number Word?

            Word   ::= [a-z]+
            Number ::= [0-9]+
            """;

        private const string Lexer = """
            using System;
            using MiniDsl;

            namespace MiniDsl
            {
                // A format package's copy of the marker; MiniDsl finds it by its full name.
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class GeneratedLexerFormatAttribute : Attribute
                {
                    public string[] Layout { get; set; } = new string[0];
                }
            }

            namespace Demo
            {
                [GeneratedLexerFormat(Layout = new[] { "NEWLINE", "INDENT", "DEDENT" })]
                public sealed class GeneratedOutlineLexerAttribute : Attribute
                {
                    public GeneratedOutlineLexerAttribute(string schema) { }

                    public string? Ebnf { get; set; }

                    public string[] ExtraTerminals { get; set; } = new string[0];
                }

                ATTRIBUTES
                public static partial class ShopLexer
                {
                    LEX
                }
            }
            """;

        [Fact]
        public void Declares_Lex_and_writes_LexRange_for_the_formats_generator()
        {
            var (compilation, diagnostics) = Generate();
            Assert.Empty(diagnostics);
            var lexer = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("ShopLexer.Tokens.g.cs")).ToString();
            Assert.Contains("public static partial global::System.Collections.Generic.IReadOnlyList<Token> Lex(string text, global::Demo.ShopLexer.Problems problems);", lexer);
            Assert.Contains("public static global::System.Collections.Generic.IReadOnlyList<Token> LexRange(string text, int start, int length, global::Demo.ShopLexer.Problems problems)", lexer);
        }

        [Fact]
        public void Reports_a_class_that_writes_Lex_too()
        {
            var (_, diagnostics) = Generate(lex: "public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) => new Token[0];");
            Assert.Equal(
                "PG024: ShopLexer has [GeneratedOutlineLexer], whose generator writes Lex, but the class writes Lex too; leave it out",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_a_terminal_LexRange_cant_read()
        {
            var (_, diagnostics) = Generate(grammar: Grammar.Replace("Word   ::= [a-z]+", "Word   ::= [a-z] Word?"));
            Assert.Equal(
                "PG024: ShopLexer has [GeneratedOutlineLexer], whose generator writes Lex, but that Lex reads with LexRange, and MiniDsl can't write LexRange: the terminal Word's production refers to itself, through Word > Word",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_a_class_with_MiniDsls_lexer_attribute_too()
        {
            var (_, diagnostics) = Generate(Outline + "\n[GeneratedLexer(\"shop.ebnf\")]");
            Assert.Equal(
                "PG008: A class has both [GeneratedOutlineLexer] and [GeneratedLexer]; each stage is a class of its own, so keep one",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_a_grammar_in_place_of_the_schema()
        {
            var (_, diagnostics) = Generate("[GeneratedOutlineLexer(\"shop.ebnf\")]", parser: "[GeneratedParser(typeof(ShopLexer))] public static partial class ShopParser { }");
            Assert.Equal(
                "PG033: shop.ebnf: [GeneratedOutlineLexer] takes a JSON Schema, a file whose name ends with .schema.json; the grammar of the values goes in Ebnf",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Gives_a_parser_the_tokens_of_a_format_lexer()
        {
            var (compilation, diagnostics) = Generate(parser: "[GeneratedParser(typeof(ShopLexer))] public static partial class ShopParser { }");
            Assert.Empty(diagnostics);
            Assert.Contains(compilation.SyntaxTrees, t => t.FilePath.EndsWith("ShopParser.Parser.g.cs"));
        }

        private const string Outline = "[GeneratedOutlineLexer(\"shop.schema.json\", Ebnf = \"shop.ebnf\", ExtraTerminals = new[] { \"Word\", \"Number\" })]";

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string attributes = Outline, string lex = "", string grammar = Grammar, string parser = "")
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "FormatLexer",
                new[] { CSharpSyntaxTree.ParseText((Lexer + "\nnamespace Demo { " + parser + " }").Replace("ATTRIBUTES", attributes).Replace("LEX", lex), parse) },
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(new[] { new ParserGenerator().AsSourceGenerator() }, ImmutableArray.Create<AdditionalText>(new Text("/demo/shop.schema.json", Schema), new Text("/demo/shop.ebnf", grammar)), parse)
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
