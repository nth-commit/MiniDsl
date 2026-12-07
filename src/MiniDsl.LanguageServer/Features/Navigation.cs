using System.Collections.Immutable;
using System.Linq;

namespace MiniDsl.LanguageServer.Features
{
    /// <summary>
    /// Go to definition and find references, from the references binding recorded: each time a
    /// processor read a node with <c>binding.Read&lt;T&gt;(node, span)</c>, the name at the span
    /// refers to the node.
    /// </summary>
    public static class Navigation
    {
        /// <summary>The node the name at <paramref name="offset"/> refers to; null when no reference is there.</summary>
        public static SyntaxNode? DefinitionAt(DocumentAnalysis analysis, int offset) =>
            analysis.References.FirstOrDefault(r => r.Span.Touches(offset))?.Target;

        /// <summary>
        /// The names that refer to the node at <paramref name="offset"/>, in the order of the text:
        /// the node a reference there refers to, or else the innermost node holding the offset that
        /// something refers to.
        /// </summary>
        public static (SyntaxNode? Target, ImmutableArray<TextReference> References) ReferencesAt(DocumentAnalysis analysis, int offset)
        {
            var target = DefinitionAt(analysis, offset)
                ?? analysis.PathTo(offset).Reverse().FirstOrDefault(n => analysis.References.Any(r => r.Target == n));
            return target == null
                ? (null, ImmutableArray<TextReference>.Empty)
                : (target, analysis.References.Where(r => r.Target == target).OrderBy(r => r.Span.Start).ToImmutableArray());
        }

        /// <summary>
        /// The span of a node's name: the first token in it that the parser read as a named
        /// terminal, such as the Name in <c>let x = 1</c>; the node's span when it has none.
        /// </summary>
        public static TextSpan NameSpanOf(SyntaxNode node) =>
            node.Tokens().FirstOrDefault(t => t.IsNamed)?.Span ?? node.Span;
    }
}
