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
    /// A lexer with Format = "yaml": the generator writes Lex over MiniDsl.Yaml, with LexRange for
    /// the scalars, and reports (PG021) why it can't.
    /// </summary>
    public class YamlFormatTests
    {
        private const string Grammar = """
            Shop  ::= Entry ( NEWLINE Entry )*
            Entry ::= 'name' Word | 'items' INDENT Item ( NEWLINE Item )* DEDENT
            Item  ::= Word Number

            Word   ::= [a-z]+
            Number ::= [0-9]+
            """;

        private const string Terminals = "\"NEWLINE\", \"INDENT\", \"DEDENT\", \"Word\", \"Number\"";

        /// <summary>A lexer of the grammar, with Show, which gives the tokens Lex reads and the problems it reports.</summary>
        private const string Lexer = """
            using System.Linq;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("shop.ebnf", Terminals = new[] { TERMINALS }OPTIONS)]
                public static partial class ShopLexer
                {
                    public static string Show(string text)
                    {
                        var problems = new Problems();
                        var tokens = Lex(text, problems).Select(t => t.Extent == t.Span ? $"{t.Kind} '{t.Text.Replace("\n", "\\n")}' {t.Span.Start}" : $"{t.Kind} '{t.Text}' {t.Span.Start} in {t.Extent}");
                        return string.Join(" | ", tokens.Concat(problems.Reported.Select(p => $"{p.Span.Start}: {p.Message}")));
                    }

                    LEX
                }
            }
            """;

        private static readonly MetadataReference Yaml = MetadataReference.CreateFromFile(typeof(MiniDsl.Yaml.YamlLexer).Assembly.Location);

        [Fact]
        public void Writes_Lex_over_MiniDsl_Yaml()
        {
            var (compilation, diagnostics) = Generate(", Format = \"yaml\"");
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Equal(
                "Keyword 'name' 0 | Word 'shop' 7 in [6..12) | Newline '\\n' 13 | Keyword 'items' 13 | Indent '' 22 | Word 'apples' 22 | Number '3' 30 | Dedent '' 32 | EndOfFile '' 32",
                Invoke(compilation, "name: 'shop'\nitems:\n  apples: 3\n"));
        }

        [Fact]
        public void Reports_what_LexRange_cant_read_at_its_place()
        {
            var (compilation, _) = Generate(", Format = \"yaml\"");
            Assert.Equal(
                "Keyword 'name' 0 | Word 'shop' 6 | Newline '\\n' 11 | Keyword 'items' 11 | Indent '' 20 | Word 'ab' 20 | Number '3' 24 | Error '%' 25 | Dedent '' 27 | EndOfFile '' 27 | 25: Can't read '%'",
                Invoke(compilation, "name: shop\nitems:\n  ab: 3%\n"));
        }

        [Theory]
        [InlineData("json", Terminals, "", "the only format is \"yaml\"")]
        [InlineData("yaml", Terminals, "public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) => new Token[0];", "the class writes Lex, which the format writes; leave one out")]
        public void Reports_a_format_it_cant_write_Lex_for(string format, string terminals, string lex, string reason)
        {
            var (_, diagnostics) = Generate($", Format = \"{format}\"", terminals, lex);
            Assert.Equal(string.Join("\n", new[] { $"PG021: ShopLexer has Format = \"{format}\", but {reason}" }), string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_terminals_without_the_layout_it_gives()
        {
            var (_, diagnostics) = Generate(", Format = \"yaml\"", "\"NEWLINE\", \"Word\", \"Number\"", grammar: Grammar.Replace("'items' INDENT Item ( NEWLINE Item )* DEDENT", "'items' Item"));
            Assert.Equal(
                "PG021: ShopLexer has Format = \"yaml\", but the terminals don't list INDENT, DEDENT, which it gives the YAML's structure as",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_a_compilation_without_MiniDsl_Yaml()
        {
            var (_, diagnostics) = Generate(", Format = \"yaml\"", yaml: false);
            Assert.Equal(
                "PG021: ShopLexer has Format = \"yaml\", but the compilation doesn't reference MiniDsl.Yaml, which reads the YAML; add the MiniDsl.Yaml package",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Reports_a_terminal_LexRange_cant_read()
        {
            var (_, diagnostics) = Generate(", Format = \"yaml\"", grammar: Grammar.Replace("Word   ::= [a-z]+", "Word   ::= [a-z] Word?"));
            Assert.Equal(
                "PG021: ShopLexer has Format = \"yaml\", but it reads each scalar with LexRange, and the generator can't write LexRange: the terminal Word's production refers to itself, through Word > Word",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        [Fact]
        public void Warns_that_SkipWhitespace_does_nothing_with_a_format()
        {
            var (_, diagnostics) = Generate(", Format = \"yaml\", SkipWhitespace = false");
            Assert.Equal("PG018: SkipWhitespace does nothing: Format = \"yaml\" reads the text", string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
        }

        private static string Invoke(Compilation compilation, string text)
        {
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));

            var context = new AssemblyLoadContext("yaml-lexer", isCollectible: true);
            try
            {
                stream.Position = 0;
                var show = context.LoadFromStream(stream).GetType("Demo.ShopLexer")!.GetMethod("Show")!;
                return (string)show.Invoke(null, new object[] { text })!;
            }
            finally
            {
                context.Unload();
            }
        }

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string options, string terminals = Terminals, string lex = "", bool yaml = true, string grammar = Grammar)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "YamlLexer",
                new[] { CSharpSyntaxTree.ParseText(Lexer.Replace("TERMINALS", terminals).Replace("OPTIONS", options).Replace("LEX", lex), parse) },
                yaml ? TestReferences.Platform.Add(Yaml) : TestReferences.Platform,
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
