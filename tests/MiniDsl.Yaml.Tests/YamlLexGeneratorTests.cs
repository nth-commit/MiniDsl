using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>
    /// A lexer marked [GeneratedYamlLexer]: MiniDsl writes its tokens and LexRange, and
    /// YamlLexGenerator writes Lex over YamlLexer.
    /// </summary>
    public class YamlLexGeneratorTests
    {
        private const string Schema = """
            {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "items": { "type": "object", "additionalProperties": { "$ebnf": "Price" } }
              },
              "additionalProperties": false
            }
            """;

        private const string Grammar = """
            Price  ::= Number Word?

            Word   ::= [a-z]+
            Number ::= [0-9]+
            """;

        /// <summary>A lexer of the schema, with Show, which gives the tokens Lex reads, the first number's LexScalar, and the problems.</summary>
        private const string Lexer = """
            using System.Linq;
            using MiniDsl;
            using MiniDsl.Yaml;

            namespace Demo
            {
                ATTRIBUTES
                public static partial class ShopLexer
                {
                    public static string Show(string text)
                    {
                        var problems = new Problems();
                        var lexed = Lex(text, problems);
                        var read = lexed.Where(t => char.IsDigit(t.Text.FirstOrDefault())).Take(1).SelectMany(t => LexScalar(text, t, problems));
                        var tokens = lexed.Concat(read).Select(t => t.Extent == t.Span ? $"{t.Kind} '{t.Text.Replace("\n", "\\n")}' {t.Span.Start}" : $"{t.Kind} '{t.Text}' {t.Span.Start} in {t.Extent}");
                        return string.Join(" | ", tokens.Concat(problems.Reported.Select(p => $"{p.Span.Start}: {p.Message}")));
                    }

                    LEX
                }
            }
            """;

        private static readonly ImmutableArray<MetadataReference> References =
            ((string)System.AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", System.StringComparison.Ordinal) || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll")
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .Append(MetadataReference.CreateFromFile(typeof(YamlLexer).Assembly.Location))
                .ToImmutableArray();

        [Fact]
        public void Writes_Lex_over_MiniDsl_Yaml()
        {
            var (compilation, diagnostics) = Generate();
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Equal(
                "KEY '' 0 | Scalar 'name' 0 | Scalar 'shop' 7 in [6..12) | Newline '\\n' 13 | KEY '' 13 | Scalar 'items' 13 | Indent '' 22 | KEY '' 22 | Scalar 'apples' 22 | Scalar '3 kg' 31 in [30..36) | Dedent '' 37 | EndOfFile '' 37 | Number '3' 31 in [30..32) | Word 'kg' 33 in [33..36)",
                Invoke(compilation, "name: 'shop'\nitems:\n  apples: '3 kg'\n"));
        }

        [Fact]
        public void Reports_what_LexRange_cant_read_at_its_place()
        {
            var (compilation, _) = Generate();
            Assert.Equal(
                "KEY '' 0 | Scalar 'items' 0 | Indent '' 9 | KEY '' 9 | Scalar 'ab' 9 | Scalar '3%' 13 | Dedent '' 16 | EndOfFile '' 16 | Number '3' 13 | Error '%' 14 | 14: Can't read '%'",
                Invoke(compilation, "items:\n  ab: 3%\n"));
        }

        [Fact]
        public void Reads_extra_terminals_from_constants()
        {
            var (compilation, diagnostics) = Generate(
                "[GeneratedYamlLexer(\"shop.schema.json\", Ebnf = \"shop.ebnf\", ExtraTerminals = new[] { ShopLexer.Word, \"Number\" })]",
                "private const string Word = \"Word\";");
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.StartsWith("KEY '' 0 | Scalar 'name' 0 | Scalar 'shop' 6", Invoke(compilation, "name: shop\n"));
        }

        [Fact]
        public void Reports_a_class_with_MiniDsls_lexer_attribute_too()
        {
            var (_, diagnostics) = Generate(Yaml + "\n[GeneratedLexer(\"shop.ebnf\")]");
            Assert.Equal(
                "PG008: A class has both [GeneratedYamlLexer] and [GeneratedLexer]; each stage is a class of its own, so keep one",
                string.Join("\n", diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}")));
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

        private const string Yaml = "[GeneratedYamlLexer(\"shop.schema.json\", Ebnf = \"shop.ebnf\", ExtraTerminals = new[] { \"Word\", \"Number\" })]";

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Generate(string attributes = Yaml, string lex = "")
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                "YamlLexer",
                new[] { CSharpSyntaxTree.ParseText(Lexer.Replace("ATTRIBUTES", attributes).Replace("LEX", lex), parse) },
                References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create(new[] { new ParserGenerator().AsSourceGenerator(), new MiniDsl.Yaml.Generator.YamlLexGenerator().AsSourceGenerator() }, ImmutableArray.Create<AdditionalText>(new Text("/demo/shop.schema.json", Schema), new Text("/demo/shop.ebnf", Grammar)), parse)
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
