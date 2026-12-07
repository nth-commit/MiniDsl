using System.Collections.Generic;
using System.Collections.Immutable;

namespace MiniDsl.LanguageServer
{
    /// <summary>A span of a document: where it starts, and how long it is.</summary>
    public readonly record struct TextSpan(int Start, int Length)
    {
        public int End => Start + Length;

        /// <summary>Whether <paramref name="offset"/> is in the span or at its end, as a cursor after a name still names it.</summary>
        public bool Touches(int offset) => Start <= offset && offset <= End;

        public override string ToString() => $"[{Start}..{End})";
    }

    /// <summary>
    /// A node or a token of a document's tree, read from the tree the generated parser built,
    /// with the names the grammar gives its kinds.
    /// </summary>
    public abstract record SyntaxElement(TextSpan Span);

    /// <param name="Kind">The production, as the generated <c>Kind</c> names it, or Error or Misplaced.</param>
    public sealed record SyntaxNode(string Kind, TextSpan Span, ImmutableArray<SyntaxElement> Children) : SyntaxElement(Span)
    {
        /// <summary>Every token under the node, in order.</summary>
        public IEnumerable<SyntaxToken> Tokens()
        {
            foreach (var child in Children)
            {
                if (child is SyntaxToken token)
                {
                    yield return token;
                }
                else if (child is SyntaxNode node)
                {
                    foreach (var inner in node.Tokens())
                    {
                        yield return inner;
                    }
                }
            }
        }

        // A node is itself: two nodes with the same kind and span are still two places in the tree.
        public bool Equals(SyntaxNode? other) => ReferenceEquals(this, other);

        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

        public override string ToString() => $"{Kind} {Span}";
    }

    /// <param name="Kind">The token's kind, as the generated <c>TokenKind</c> names it: Keyword, Punctuation, Error, EndOfFile, or a terminal such as Name.</param>
    /// <param name="Terminal">What the parser read the token as, as the grammar writes it ('let', Name, NEWLINE); null in an Error node.</param>
    public sealed record SyntaxToken(string Kind, string? Terminal, string Text, TextSpan Span) : SyntaxElement(Span)
    {
        /// <summary>Whether the token is layout or the end of the input: Newline, Indent, Dedent or EndOfFile.</summary>
        public bool IsLayout => Kind is "Newline" or "Indent" or "Dedent" or "EndOfFile";

        /// <summary>Whether the parser read the token as a named terminal, such as Name, and not as a quoted literal or layout.</summary>
        public bool IsNamed => Terminal is { Length: > 0 } terminal && terminal[0] != '\'' && !IsLayout;
    }

    /// <summary>A problem the compile reported: the generated <c>Problem</c>.</summary>
    /// <param name="Stage">Lexical, Syntax or Semantic.</param>
    public sealed record TextProblem(string Stage, TextSpan Span, string Message, bool IsError, string? Code);

    /// <summary>A place where the text names a node, which binding recorded: the generated <c>Reference</c>.</summary>
    public sealed record TextReference(TextSpan Span, SyntaxNode Target);

    /// <summary>What compiling a document gave: its tree, its problems, and its references.</summary>
    public sealed record DocumentAnalysis(SyntaxNode Root, ImmutableArray<TextProblem> Problems, ImmutableArray<TextReference> References)
    {
        /// <summary>The nodes from the root down to the innermost one that holds <paramref name="offset"/>.</summary>
        public ImmutableArray<SyntaxNode> PathTo(int offset)
        {
            var path = ImmutableArray.CreateBuilder<SyntaxNode>();
            var node = Root;
            while (true)
            {
                path.Add(node);
                SyntaxNode? next = null;
                foreach (var child in node.Children)
                {
                    if (child is SyntaxNode inner && inner.Span.Touches(offset) && inner.Span.Length > 0)
                    {
                        next = inner;
                        break;
                    }
                }

                if (next == null)
                {
                    return path.ToImmutable();
                }

                node = next;
            }
        }
    }
}
