using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Yaml.Generator
{
    /// <summary>
    /// Writes Lex for a class marked [GeneratedYamlLexer]: YamlLexer reads the YAML, and an adapter
    /// gives it the lexer's tokens, keywords, LexRange and problems. MiniDsl writes the declaration
    /// of Lex and LexRange.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class YamlLexGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var lexers = context.SyntaxProvider.ForAttributeWithMetadataName(
                "MiniDsl.Yaml.GeneratedYamlLexerAttribute",
                (node, _) => node is ClassDeclarationSyntax,
                (ctx, _) => Read((INamedTypeSymbol)ctx.TargetSymbol))
                .Where(lexer => lexer != null)
                .Select((lexer, _) => lexer!);

            context.RegisterSourceOutput(lexers, (output, lexer) =>
                output.AddSource(lexer.HintName + ".Yaml.g.cs", SourceText.From(Emit(lexer), Encoding.UTF8)));
        }

        /// <summary>The lexer, or null for a nested class, which MiniDsl reports.</summary>
        private static Lexer? Read(INamedTypeSymbol symbol) =>
            symbol.ContainingType != null
                ? null
                : new Lexer(
                    symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString(),
                    symbol.Name,
                    symbol.IsStatic,
                    symbol.DeclaredAccessibility == Accessibility.Public ? "public" : "internal",
                    symbol.GetAttributes()
                        .Where(a => a.AttributeClass?.ToDisplayString() == "MiniDsl.Yaml.GeneratedYamlLexerAttribute")
                        .SelectMany(a => a.NamedArguments.Where(n => n.Key == "ExtraTerminals" && !n.Value.IsNull).SelectMany(n => n.Value.Values))
                        .Any(v => v.Value as string == "KEY"));

        private static string Emit(Lexer lexer)
        {
            const string yaml = "global::MiniDsl.Yaml";
            const string list = "global::System.Collections.Generic.IReadOnlyList";
            var body = $$"""
                {{(lexer.Static ? "static " : "")}}partial class {{lexer.ClassName}}
                {
                    /// <summary>
                    /// The tokens of <paramref name="text"/>, YAML, ending with an EndOfFile token: what
                    /// MiniDsl.Yaml's YamlLexer gives. A mapping or a sequence inside another is a block,
                    /// INDENT to DEDENT, with NEWLINE between its entries. A key the grammar quotes is that
                    /// keyword. Each other scalar is what LexRange reads in its value, with spans in the
                    /// YAML. YAML that can't be read is reported in <paramref name="problems"/>.
                    /// </summary>
                    {{lexer.Accessibility}} static partial {{list}}<Token> Lex(string text, Problems problems) =>
                        {{yaml}}.YamlLexer.Lex(text, new YamlTokens(problems));

                    /// <summary>This lexer's tokens, keywords, LexRange and problems, for YamlLexer.</summary>
                    private sealed class YamlTokens : {{yaml}}.IYamlTokens<Token>
                    {
                        private readonly Problems _problems;

                        public YamlTokens(Problems problems) => _problems = problems;

                        public Token Layout({{yaml}}.YamlLayout layout, {{yaml}}.YamlSpan span) => new Token(layout switch
                        {
                            {{yaml}}.YamlLayout.Newline => TokenKind.Newline,
                            {{yaml}}.YamlLayout.Indent => TokenKind.Indent,
                            {{yaml}}.YamlLayout.Dedent => TokenKind.Dedent,
                            {{yaml}}.YamlLayout.Error => TokenKind.Error,{{(lexer.MarksKeys ? $"\n                {yaml}.YamlLayout.Key => TokenKind.KEY," : "")}}
                            _ => TokenKind.EndOfFile,
                        }, layout == {{yaml}}.YamlLayout.Newline ? "\n" : "", Of(span));

                        public bool MarksKeys => {{(lexer.MarksKeys ? "true" : "false")}};

                        public bool IsKeyword(string text) => {{lexer.ClassName}}.IsKeyword(text);

                        public Token Keyword(string text, {{yaml}}.YamlSpan span) => new Token(TokenKind.Keyword, text, Of(span));

                        public {{list}}<Token> LexRange(string text, int start, int length, global::System.Collections.Generic.IList<{{yaml}}.YamlProblem> problems)
                        {
                            var own = new Problems { Stage = _problems.Stage };
                            var tokens = {{lexer.ClassName}}.LexRange(text, start, length, own);
                            foreach (var problem in own.Reported)
                            {
                                problems.Add(new {{yaml}}.YamlProblem(new {{yaml}}.YamlSpan(problem.Span.Start, problem.Span.Length), problem.Message, problem.Detail));
                            }

                            return tokens;
                        }

                        public {{yaml}}.YamlSpan SpanOf(Token token) => new {{yaml}}.YamlSpan(token.Span.Start, token.Span.Length);

                        public {{yaml}}.YamlSpan ExtentOf(Token token) => new {{yaml}}.YamlSpan(token.Extent.Start, token.Extent.Length);

                        public Token Moved(Token token, {{yaml}}.YamlSpan span, {{yaml}}.YamlSpan extent) => new Token(token.Kind, token.Text, Of(span), Of(extent));

                        public void Error({{yaml}}.YamlSpan span, string message, object? detail) => _problems.Error(Of(span), message, null, detail);
                    }

                    /// <summary>
                    /// Checks the keys of <paramref name="text"/>, YAML, against <paramref name="keys"/>, the
                    /// keys its grammar allows at each mapping: call it from a compiler's <c>Check</c>.
                    /// A syntax error at a key its mapping doesn't allow gets a
                    /// <see cref="{{yaml}}.YamlError.UnknownKey"/> as its Detail, which keeps the parser's
                    /// Diagnostic. A mapping that breaks an [ExclusiveKeys] group is a semantic error, with a
                    /// <see cref="{{yaml}}.YamlError.TooManyKeys"/> or <see cref="{{yaml}}.YamlError.MissingKey"/>.
                    /// </summary>
                    {{lexer.Accessibility}} static void CheckKeys(string text, {{yaml}}.YamlKeys keys, Problems problems)
                    {
                        foreach (var problem in global::System.Linq.Enumerable.ToList(problems.Reported))
                        {
                            if (problem.Stage == Stage.Syntax && keys.UnknownKeyAt(text, problem.Span.Start, problem.Detail) is { } unknown)
                            {
                                problems.Replace(problem, new Problem(problem.Stage, problem.Span, problem.Message, problem.IsError, problem.Code, unknown));
                            }
                        }

                        foreach (var group in keys.Check(text))
                        {
                            problems.Report(new Problem(Stage.Semantic, Of(group.Span), group.Message, true, null, group));
                        }
                    }

                    private static Span Of({{yaml}}.YamlSpan span) => new Span(span.Start, span.Length);
                }
                """;
            var text = new StringBuilder("// <auto-generated/>\n#nullable enable\n\n");
            if (lexer.Namespace is null)
            {
                text.Append(body).Append('\n');
            }
            else
            {
                text.Append("namespace ").Append(lexer.Namespace).Append("\n{\n");
                foreach (var line in body.Split('\n'))
                {
                    text.Append(line.Length == 0 ? "" : "    " + line).Append('\n');
                }

                text.Append("}\n");
            }

            return text.ToString();
        }

        private sealed record Lexer(string? Namespace, string ClassName, bool Static, string Accessibility, bool MarksKeys)
        {
            public string HintName => Namespace is null ? ClassName : Namespace + "." + ClassName;
        }
    }
}
