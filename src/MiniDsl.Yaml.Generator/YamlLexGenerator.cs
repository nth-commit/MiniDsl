using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Yaml.Generator
{
    /// <summary>
    /// Writes Lex for a lexer with <c>Format = "yaml"</c>: YamlLexer reads the YAML, and an adapter
    /// gives it the lexer's tokens, keywords, LexRange and problems. MiniDsl writes the declaration
    /// of Lex and LexRange.
    /// </summary>
    /// <remarks>
    /// MiniDsl generates GeneratedLexerAttribute, and a generator can't see another's output, so
    /// this one finds the attribute by its name and reads its arguments from the syntax.
    /// </remarks>
    [Generator(LanguageNames.CSharp)]
    public sealed class YamlLexGenerator : IIncrementalGenerator
    {
        private static readonly string[] Layout = { "NEWLINE", "INDENT", "DEDENT" };

        private static readonly DiagnosticDescriptor MissingLayout = new DiagnosticDescriptor(
            "MDY001", "Layout terminals missing", "{0} has Format = \"yaml\", but its terminals don't list {1}, which give the YAML's structure", "MiniDsl.Yaml", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var lexers = context.SyntaxProvider.CreateSyntaxProvider(
                (node, _) => node is AttributeSyntax attribute && IsGeneratedLexer(attribute),
                (syntax, _) => Read((AttributeSyntax)syntax.Node))
                .Where(lexer => lexer != null)
                .Select((lexer, _) => lexer!);

            context.RegisterSourceOutput(lexers, (output, lexer) =>
            {
                var missing = Layout.Where(t => !lexer.Terminals.Contains(t)).ToList();
                if (missing.Count > 0)
                {
                    output.ReportDiagnostic(Diagnostic.Create(MissingLayout, lexer.Location.ToLocation(), lexer.ClassName, string.Join(", ", missing)));
                    return;
                }

                output.AddSource(lexer.HintName + ".Yaml.g.cs", SourceText.From(Emit(lexer), Encoding.UTF8));
            });
        }

        private static bool IsGeneratedLexer(AttributeSyntax attribute)
        {
            var name = attribute.Name switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
                SimpleNameSyntax simple => simple.Identifier.Text,
                _ => "",
            };
            return name is "GeneratedLexer" or "GeneratedLexerAttribute";
        }

        /// <summary>The lexer an attribute marks, when it has Format = "yaml" on a top-level class; otherwise null.</summary>
        private static Lexer? Read(AttributeSyntax attribute)
        {
            if (attribute.Parent?.Parent is not ClassDeclarationSyntax type || type.Parent is TypeDeclarationSyntax || attribute.ArgumentList is null)
            {
                return null;
            }

            string? format = null;
            var terminals = ImmutableArray<string>.Empty;
            foreach (var argument in attribute.ArgumentList.Arguments)
            {
                var name = argument.NameEquals?.Name.Identifier.Text;
                if (name == "Format" && argument.Expression is LiteralExpressionSyntax literal && literal.Token.Value is string value)
                {
                    format = value;
                }
                else if (name == "Terminals")
                {
                    terminals = argument.Expression.DescendantNodes()
                        .OfType<LiteralExpressionSyntax>()
                        .Select(l => l.Token.Value as string)
                        .Where(t => t != null)
                        .Select(t => t!.Trim())
                        .ToImmutableArray();
                }
            }

            if (format != "yaml")
            {
                return null;
            }

            var space = type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString()).Reverse().ToList();
            var span = type.Identifier.GetLocation().GetLineSpan();
            return new Lexer(
                space.Count == 0 ? null : string.Join(".", space),
                type.Identifier.Text,
                type.Modifiers.Any(SyntaxKind.StaticKeyword),
                type.Modifiers.Any(SyntaxKind.PublicKeyword) ? "public" : "internal",
                new EquatableArray(terminals),
                new LocationInfo(span.Path, type.Identifier.Span, span.Span));
        }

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
                            {{yaml}}.YamlLayout.Error => TokenKind.Error,
                            _ => TokenKind.EndOfFile,
                        }, layout == {{yaml}}.YamlLayout.Newline ? "\n" : "", Of(span));

                        public bool IsKeyword(string text) => {{lexer.ClassName}}.IsKeyword(text);

                        public Token Keyword(string text, {{yaml}}.YamlSpan span) => new Token(TokenKind.Keyword, text, Of(span));

                        public {{list}}<Token> LexRange(string text, int start, int length, global::System.Collections.Generic.IList<{{yaml}}.YamlProblem> problems)
                        {
                            var own = new Problems { Stage = _problems.Stage };
                            var tokens = {{lexer.ClassName}}.LexRange(text, start, length, own);
                            foreach (var problem in own.Reported)
                            {
                                problems.Add(new {{yaml}}.YamlProblem(new {{yaml}}.YamlSpan(problem.Span.Start, problem.Span.Length), problem.Message));
                            }

                            return tokens;
                        }

                        public {{yaml}}.YamlSpan SpanOf(Token token) => new {{yaml}}.YamlSpan(token.Span.Start, token.Span.Length);

                        public {{yaml}}.YamlSpan ExtentOf(Token token) => new {{yaml}}.YamlSpan(token.Extent.Start, token.Extent.Length);

                        public Token Moved(Token token, {{yaml}}.YamlSpan span, {{yaml}}.YamlSpan extent) => new Token(token.Kind, token.Text, Of(span), Of(extent));

                        public void Error({{yaml}}.YamlSpan span, string message) => _problems.Error(Of(span), message);

                        private static Span Of({{yaml}}.YamlSpan span) => new Span(span.Start, span.Length);
                    }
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

        private sealed record Lexer(string? Namespace, string ClassName, bool Static, string Accessibility, EquatableArray Terminals, LocationInfo Location)
        {
            public string HintName => Namespace is null ? ClassName : Namespace + "." + ClassName;
        }

        /// <summary>Where a lexer is declared, kept apart from the syntax tree so the pipeline caches.</summary>
        private sealed record LocationInfo(string Path, TextSpan Span, LinePositionSpan Lines)
        {
            public Location ToLocation() => Location.Create(Path, Span, Lines);
        }

        /// <summary>Strings compared by value, for the pipeline's cache.</summary>
        private sealed class EquatableArray : IEquatable<EquatableArray>
        {
            private readonly ImmutableArray<string> _items;

            public EquatableArray(ImmutableArray<string> items) => _items = items;

            public bool Contains(string item) => _items.Contains(item);

            public bool Equals(EquatableArray? other) => other != null && _items.SequenceEqual(other._items);

            public override bool Equals(object? obj) => Equals(obj as EquatableArray);

            public override int GetHashCode() => _items.Aggregate(17, (hash, item) => hash * 31 + item.GetHashCode());
        }
    }
}
