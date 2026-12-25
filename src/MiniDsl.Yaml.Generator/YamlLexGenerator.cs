using System;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Yaml.Generator
{
    /// <summary>
    /// Writes Lex for a class marked [GeneratedYamlLexer]: YamlLexer reads the YAML, and an adapter
    /// gives it the lexer's tokens, LexRange and problems. MiniDsl writes the declaration of Lex and
    /// LexRange, and reports a lexer whose file isn't a JSON Schema.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class YamlLexGenerator : IIncrementalGenerator
    {
        /// <summary>What a schema's name ends with, as MiniDsl tests it.</summary>
        private const string SchemaExtension = ".schema.json";

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var lexers = context.SyntaxProvider.ForAttributeWithMetadataName(
                "MiniDsl.Yaml.GeneratedYamlLexerAttribute",
                (node, _) => node is ClassDeclarationSyntax,
                (ctx, _) => Read((INamedTypeSymbol)ctx.TargetSymbol, ctx.Attributes[0]))
                .Where(lexer => lexer != null)
                .Select((lexer, _) => lexer!);

            context.RegisterSourceOutput(lexers, (output, lexer) =>
                output.AddSource(lexer.HintName + ".Yaml.g.cs", SourceText.From(Emit(lexer), Encoding.UTF8)));
        }

        /// <summary>The lexer, or null for a nested class, or one of another file, which MiniDsl reports.</summary>
        private static Lexer? Read(INamedTypeSymbol symbol, AttributeData attribute) =>
            symbol.ContainingType != null
                || attribute.ConstructorArguments.Length == 0
                || !(attribute.ConstructorArguments[0].Value is string schema && schema.EndsWith(SchemaExtension, StringComparison.OrdinalIgnoreCase))
                ? null
                : new Lexer(
                    symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString(),
                    symbol.Name,
                    symbol.IsStatic,
                    symbol.DeclaredAccessibility == Accessibility.Public ? "public" : "internal");

        private static string Emit(Lexer lexer)
        {
            const string yaml = "global::MiniDsl.Yaml";
            const string list = "global::System.Collections.Generic.IReadOnlyList";
            var lex = $$"""
                    /// <summary>
                    /// The tokens of <paramref name="text"/>, YAML, ending with an EndOfFile token: its layout,
                    /// a KEY before each key, and one Scalar token for each scalar, keys included. What a scalar
                    /// holds depends on its place in the schema, so the parser reads that, with
                    /// <see cref="LexScalar"/>. YAML that can't be read is reported in <paramref name="problems"/>.
                    /// </summary>
                    {{lexer.Accessibility}} static partial {{list}}<Token> Lex(string text, Problems problems) =>
                        {{yaml}}.YamlLexer.Lex(text, new YamlTokens(problems));

                    /// <summary>The tokens LexRange reads in one <paramref name="scalar"/> of <see cref="Lex"/>, with spans in <paramref name="text"/>.</summary>
                    {{lexer.Accessibility}} static {{list}}<Token> LexScalar(string text, Token scalar, Problems problems) =>
                        {{yaml}}.YamlLexer.LexScalar(text, new {{yaml}}.YamlSpan(scalar.Extent.Start, scalar.Extent.Length), scalar.Text, IsQuoted(text, scalar), new YamlTokens(problems));

                    /// <summary>Whether <paramref name="scalar"/>, of <see cref="Lex"/>, is in quotes in <paramref name="text"/>. A plain scalar can't start with one.</summary>
                    {{lexer.Accessibility}} static bool IsQuoted(string text, Token scalar) => scalar.Extent.Length > 0 && text[scalar.Extent.Start] is '"' or '\'';
                """;
            var body = $$"""
                {{(lexer.Static ? "static " : "")}}partial class {{lexer.ClassName}}
                {
                {{lex}}

                    /// <summary>This lexer's tokens, LexRange and problems, for YamlLexer.</summary>
                    private sealed class YamlTokens : {{yaml}}.IYamlTokens<Token>
                    {
                        private readonly Problems _problems;

                        public YamlTokens(Problems problems) => _problems = problems;

                        public Token Layout({{yaml}}.YamlLayout layout, {{yaml}}.YamlSpan span) => new Token(layout switch
                        {
                            {{yaml}}.YamlLayout.Newline => TokenKind.Newline,
                            {{yaml}}.YamlLayout.Indent => TokenKind.Indent,
                            {{yaml}}.YamlLayout.Dedent => TokenKind.Dedent,
                            {{yaml}}.YamlLayout.Key => TokenKind.KEY,
                            {{yaml}}.YamlLayout.Error => TokenKind.Error,
                            _ => TokenKind.EndOfFile,
                        }, layout == {{yaml}}.YamlLayout.Newline ? "\n" : "", Of(span));

                        public Token Scalar(string value, {{yaml}}.YamlSpan span, {{yaml}}.YamlSpan extent) => new Token(TokenKind.Scalar, value, Of(span), Of(extent));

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

        private sealed record Lexer(string? Namespace, string ClassName, bool Static, string Accessibility)
        {
            public string HintName => Namespace is null ? ClassName : Namespace + "." + ClassName;
        }
    }
}
