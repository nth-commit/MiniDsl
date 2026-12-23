using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// A parser whose lexer is in another assembly: it reads the grammar from the lexer's Grammar
    /// const, and takes only a lexer the same MiniDsl generated.
    /// </summary>
    public class ForeignLexerTests
    {
        private const string Grammar = "List ::= Name ( NEWLINE Name )*\n";

        /// <summary>A lexer of names, a line each, in an assembly of its own with the grammar file.</summary>
        private const string Lexer = """
            using System.Collections.Generic;
            using MiniDsl;

            namespace Words
            {
                [GeneratedLexer("words.ebnf", Terminals = new[] { "Name", "NEWLINE" })]
                public static partial class WordsLexer
                {
                    public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
                    {
                        var tokens = new List<Token>();
                        var at = 0;
                        foreach (var line in text.Split('\n'))
                        {
                            if (tokens.Count > 0)
                            {
                                tokens.Add(new Token(TokenKind.Newline, "\n", new Span(at - 1, 1)));
                            }

                            tokens.Add(new Token(TokenKind.Name, line, new Span(at, line.Length)));
                            at += line.Length + 1;
                        }

                        tokens.Add(new Token(TokenKind.EndOfFile, "", new Span(at, 0)));
                        return tokens;
                    }
                }
            }
            """;

        /// <summary>A parser and a compiler of the lexer's tokens, in an assembly without the grammar file.</summary>
        private const string Language = """
            using System.Linq;
            using MiniDsl;
            using Words;

            namespace Language
            {
                [GeneratedParser(typeof(WordsLexer))]
                public static partial class WordsParser
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(WordsLexer.Token token) => null;
                }

                [GeneratedCompiler(typeof(WordsParser), Binds = typeof(string))]
                public static partial class WordsCompiler
                {
                    public static string Run(string text) => Compile<string>(text, sweep: false).Value ?? "";

                    private static partial Bound<string> Process(BindingUnit unit, Binding binding) =>
                        unit is WordsParser.ListSyntax list
                            ? Bound<string>.Of(string.Join(", ", list.Node.Children.OfType<WordsParser.Leaf>().Where(l => l.Terminal == "Name").Select(l => l.Token.Text)))
                            : Bound<string>.Absent;
                }
            }
            """;

        /// <summary>The parser and the compiler, with only the parser's hooks: enough for the generator's diagnostics.</summary>
        private const string Stages = """
            namespace Language
            {
                [MiniDsl.GeneratedParser(typeof(Words.WordsLexer))]
                public static partial class WordsParser
                {
                }

                [MiniDsl.GeneratedCompiler(typeof(WordsParser))]
                public static partial class WordsCompiler
                {
                }
            }
            """;

        /// <summary>
        /// A lexer of names marked by a format's attribute, [GeneratedNamesLexer], whose class carries
        /// MiniDsl's marker. <see cref="NamesLex"/> writes its Lex, as a format's generator would.
        /// </summary>
        private const string FormatLexer = """
            using System;
            using MiniDsl;

            namespace MiniDsl
            {
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class GeneratedLexerFormatAttribute : Attribute
                {
                    public string[] Layout { get; set; } = new string[0];
                }
            }

            namespace Words
            {
                [GeneratedLexerFormat(Layout = new[] { "NEWLINE" })]
                public sealed class GeneratedNamesLexerAttribute : Attribute
                {
                    public GeneratedNamesLexerAttribute(string grammar) { }

                    public string[] ExtraTerminals { get; set; } = new string[0];
                }

                [GeneratedNamesLexer("words.ebnf", ExtraTerminals = new[] { "Name" })]
                public static partial class WordsLexer
                {
                }
            }
            """;

        /// <summary>The grammar, with a production for Name, which the format's Lex reads with LexRange.</summary>
        private const string FormatGrammar = Grammar + "Name ::= [a-z]+\n";

        private static readonly string Version = typeof(ParserGenerator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        [Fact]
        public void Parses_with_a_lexer_from_another_assembly()
        {
            var lexer = Compile("Words", new[] { Lexer }, new[] { new Text("/words/words.ebnf", Grammar) }, Enumerable.Empty<MetadataReference>(), out var lexerDiagnostics);
            Assert.Empty(lexerDiagnostics.Select(d => d.ToString()));

            var language = Compile("Language", new[] { Language }, Enumerable.Empty<AdditionalText>(), new[] { MetadataReference.CreateFromImage(lexer) }, out var diagnostics);
            Assert.Empty(diagnostics.Select(d => d.ToString()));

            var context = new Context();
            context.Add(lexer);
            var run = context.Add(language).GetType("Language.WordsCompiler")!.GetMethod("Run")!;
            Assert.Equal("ant, bee, cat", run.Invoke(null, new object[] { "ant\nbee\ncat" }));
        }

        [Fact]
        public void Parses_with_a_format_lexer_from_another_assembly()
        {
            var lexer = Compile("Words", new[] { FormatLexer }, new[] { new Text("/words/words.ebnf", FormatGrammar) }, Enumerable.Empty<MetadataReference>(), out var lexerDiagnostics, format: new NamesLex());
            Assert.Empty(lexerDiagnostics.Select(d => d.ToString()));

            var language = Compile("Language", new[] { Language }, Enumerable.Empty<AdditionalText>(), new[] { MetadataReference.CreateFromImage(lexer) }, out var diagnostics);
            Assert.Empty(diagnostics.Select(d => d.ToString()));

            var context = new Context();
            context.Add(lexer);
            var run = context.Add(language).GetType("Language.WordsCompiler")!.GetMethod("Run")!;
            Assert.Equal("ant, bee, cat", run.Invoke(null, new object[] { "ant\nbee\ncat" }));
        }

        /// <summary>
        /// A lexer another MiniDsl generated, or one from before lexers kept their version, may not
        /// make the tokens this MiniDsl's parser reads. The parser reports it, and the compiler that
        /// takes the parser says nothing more.
        /// </summary>
        [Theory]
        [InlineData("public const string GeneratorVersion = \"0.0.1-other\";", "MiniDsl 0.0.1-other")]
        [InlineData("", "an earlier MiniDsl")]
        public void Reports_a_lexer_another_MiniDsl_generated(string version, string generatedBy)
        {
            // Written as a generated lexer would be, without running the generator, to name another version.
            var lexer = Compile(
                "Words",
                new[]
                {
                    $$"""
                    namespace MiniDsl
                    {
                        internal sealed class GeneratedLexerAttribute : System.Attribute
                        {
                            public GeneratedLexerAttribute(string grammar) { }

                            public string[] Terminals { get; set; } = new string[0];
                        }
                    }

                    namespace Words
                    {
                        [MiniDsl.GeneratedLexer("words.ebnf", Terminals = new[] { "Name", "NEWLINE" })]
                        public static class WordsLexer
                        {
                            public const string Grammar = "List ::= Name ( NEWLINE Name )*\n";

                            {{version}}
                        }
                    }
                    """,
                },
                Enumerable.Empty<AdditionalText>(),
                Enumerable.Empty<MetadataReference>(),
                out _,
                generate: false);

            Compile("Language", new[] { Stages }, Enumerable.Empty<AdditionalText>(), new[] { MetadataReference.CreateFromImage(lexer) }, out var diagnostics);

            Assert.Equal(
                new[] { $"PG015: [GeneratedParser] takes Words.WordsLexer, which {generatedBy} generated, but this is MiniDsl {Version}; build both with the same MiniDsl" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>
        /// Compiles <paramref name="sources"/> to an assembly's image, after the generator runs,
        /// and gives the generator's diagnostics. The compile must succeed unless the generator is
        /// left out or reports something.
        /// </summary>
        private static ImmutableArray<byte> Compile(
            string name,
            IEnumerable<string> sources,
            IEnumerable<AdditionalText> texts,
            IEnumerable<MetadataReference> references,
            out ImmutableArray<Diagnostic> diagnostics,
            bool generate = true,
            IIncrementalGenerator? format = null)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            Compilation compilation = CSharpCompilation.Create(
                name,
                sources.Select(s => CSharpSyntaxTree.ParseText(s, parse)),
                TestReferences.Platform.AddRange(references),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            diagnostics = ImmutableArray<Diagnostic>.Empty;
            if (generate)
            {
                var generators = new[] { new ParserGenerator().AsSourceGenerator() }.Concat(format is null ? Enumerable.Empty<ISourceGenerator>() : new[] { format.AsSourceGenerator() });
                CSharpGeneratorDriver.Create(generators, texts, parse)
                    .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out diagnostics);
            }

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success || diagnostics.Length > 0, string.Join("\n", emit.Diagnostics));
            return stream.ToArray().ToImmutableArray();
        }

        /// <summary>
        /// The format's generator for [GeneratedNamesLexer]: it writes WordsLexer's Lex, a name a line.
        /// Its output, unlike source, isn't what MiniDsl sees, so MiniDsl leaves Lex to it.
        /// </summary>
        private sealed class NamesLex : IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context) =>
                context.RegisterSourceOutput(context.CompilationProvider, (output, _) => output.AddSource("WordsLexer.Names.g.cs", """
                    using System.Collections.Generic;

                    namespace Words
                    {
                        static partial class WordsLexer
                        {
                            public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
                            {
                                var tokens = new List<Token>();
                                var at = 0;
                                foreach (var line in text.Split('\n'))
                                {
                                    if (tokens.Count > 0)
                                    {
                                        tokens.Add(new Token(TokenKind.Newline, "\n", new Span(at - 1, 1)));
                                    }

                                    tokens.AddRange(LexRange(text, at, line.Length, problems));
                                    at += line.Length + 1;
                                }

                                tokens.Add(new Token(TokenKind.EndOfFile, "", new Span(at, 0)));
                                return tokens;
                            }
                        }
                    }
                    """));
        }

        /// <summary>Loads the test's assemblies together, so one finds the other by name.</summary>
        private sealed class Context : AssemblyLoadContext
        {
            private readonly Dictionary<string, Assembly> _loaded = new Dictionary<string, Assembly>();

            public Context()
                : base(isCollectible: true)
            {
            }

            public Assembly Add(ImmutableArray<byte> image)
            {
                var assembly = LoadFromStream(new MemoryStream(image.ToArray()));
                _loaded[assembly.GetName().Name!] = assembly;
                return assembly;
            }

            protected override Assembly? Load(AssemblyName name) => _loaded.GetValueOrDefault(name.Name!);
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
