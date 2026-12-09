using System.Collections.Generic;
using System.Collections.Immutable;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Features
{
    /// <summary>
    /// Semantic tokens from the tree. A keyword or a named terminal is what the language's
    /// <see cref="DslLanguage.Classify"/> says, from the nodes around it; or else a keyword is a
    /// keyword, and a named terminal goes by its terminal's name. Punctuation is an operator.
    /// Layout and tokens the lexer couldn't read get none.
    /// </summary>
    public static class Highlighting
    {
        /// <summary>
        /// The token types and modifiers the server can give, in legend order: every standard one,
        /// since a host's <see cref="DslLanguage.Classify"/> may give any of them.
        /// </summary>
        public static readonly SemanticTokensLegend Legend = new()
        {
            TokenTypes = new Container<SemanticTokenType>(
                SemanticTokenType.Keyword,
                SemanticTokenType.Operator,
                SemanticTokenType.Number,
                SemanticTokenType.String,
                SemanticTokenType.Variable,
                SemanticTokenType.Function,
                SemanticTokenType.Type,
                SemanticTokenType.Namespace,
                SemanticTokenType.EnumMember,
                SemanticTokenType.Property,
                SemanticTokenType.Parameter,
                SemanticTokenType.Method,
                SemanticTokenType.Macro,
                SemanticTokenType.Comment,
                SemanticTokenType.Class,
                SemanticTokenType.Enum,
                SemanticTokenType.Interface,
                SemanticTokenType.Struct,
                SemanticTokenType.TypeParameter,
                SemanticTokenType.Event,
                SemanticTokenType.Modifier,
                SemanticTokenType.Regexp,
                new SemanticTokenType("decorator"),
                new SemanticTokenType("label")),
            TokenModifiers = new Container<SemanticTokenModifier>(
                SemanticTokenModifier.Declaration,
                SemanticTokenModifier.Readonly,
                SemanticTokenModifier.DefaultLibrary,
                SemanticTokenModifier.Definition,
                SemanticTokenModifier.Static,
                SemanticTokenModifier.Deprecated,
                SemanticTokenModifier.Abstract,
                SemanticTokenModifier.Async,
                SemanticTokenModifier.Modification,
                SemanticTokenModifier.Documentation),
        };

        /// <summary>A token to highlight: where it is, on one line, and its class.</summary>
        public readonly record struct Highlight(int Line, int Character, int Length, TokenClass Class);

        /// <summary>The document's highlights in order. A token over several lines gives one for each line.</summary>
        public static ImmutableArray<Highlight> Of(Document document)
        {
            var highlights = ImmutableArray.CreateBuilder<Highlight>();
            Walk(document, document.Analysis.Root, ImmutableArray<SyntaxNode>.Empty, highlights);
            return highlights.ToImmutable();
        }

        private static void Walk(Document document, SyntaxNode node, ImmutableArray<SyntaxNode> outer, ImmutableArray<Highlight>.Builder highlights)
        {
            var path = outer.Add(node);
            foreach (var child in node.Children)
            {
                if (child is SyntaxNode inner)
                {
                    Walk(document, inner, path, highlights);
                }
                else if (child is SyntaxToken token && token.Span.Length > 0 && ClassOf(document.Language, token, path) is { } kind)
                {
                    Add(document.Lines, token.Span, kind, highlights);
                }
            }
        }

        public static TokenClass? ClassOf(DslLanguage language, SyntaxToken token, ImmutableArray<SyntaxNode> path) => token.Kind switch
        {
            _ when token.IsLayout => null,
            "Error" => null,
            "Keyword" => language.Classify(token, path) ?? SemanticTokenType.Keyword,
            "Punctuation" => SemanticTokenType.Operator,
            _ => language.Classify(token, path) ?? ByName(token.Kind),
        };

        /// <summary>A named terminal's class from its name: Number and Integer are numbers, String a string, the rest variables.</summary>
        private static TokenClass ByName(string kind) =>
            kind.Contains("Number") || kind.Contains("Integer") ? SemanticTokenType.Number
            : kind.Contains("String") || kind.Contains("CodeBlock") ? SemanticTokenType.String
            : SemanticTokenType.Variable;

        private static void Add(TextLines lines, TextSpan span, TokenClass kind, ImmutableArray<Highlight>.Builder highlights)
        {
            var first = lines.LineOf(span.Start);
            var last = lines.LineOf(span.End);
            for (var line = first; line <= last; line++)
            {
                var start = line == first ? span.Start : lines.LineStart(line);
                var end = line == last ? span.End : lines.LineEnd(line);
                if (end > start)
                {
                    highlights.Add(new Highlight(line, start - lines.LineStart(line), end - start, kind));
                }
            }
        }

        /// <summary>The highlights in LSP's encoding: five numbers each, relative to the one before.</summary>
        public static int[] Encode(IEnumerable<Highlight> highlights)
        {
            var types = new List<SemanticTokenType>(Legend.TokenTypes);
            var modifiers = new List<SemanticTokenModifier>(Legend.TokenModifiers);
            var data = new List<int>();
            var (line, character) = (0, 0);
            foreach (var highlight in highlights)
            {
                var bits = 0;
                foreach (var modifier in highlight.Class.Modifiers)
                {
                    bits |= 1 << modifiers.IndexOf(modifier);
                }

                data.Add(highlight.Line - line);
                data.Add(highlight.Line == line ? highlight.Character - character : highlight.Character);
                data.Add(highlight.Length);
                data.Add(types.IndexOf(highlight.Class.Type));
                data.Add(bits);
                (line, character) = (highlight.Line, highlight.Character);
            }

            return data.ToArray();
        }
    }
}
