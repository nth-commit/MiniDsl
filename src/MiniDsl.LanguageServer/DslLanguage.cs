using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer
{
    /// <summary>
    /// What the server knows of a language: how to compile a document, and how to present its
    /// tree. <see cref="GeneratedLanguage.Create"/> makes one from a <c>[GeneratedCompiler]</c>
    /// class; the hooks after <see cref="Sections"/> are optional, and a language host sets them
    /// with <c>with</c>.
    /// </summary>
    public sealed record DslLanguage
    {
        /// <summary>The LSP language ID, such as <c>calc</c>, which a client gives each document.</summary>
        public required string Id { get; init; }

        /// <summary>Compiles a whole document: lex, parse and a sweeping bind.</summary>
        public required Func<string, DocumentAnalysis> Analyze { get; init; }

        /// <summary>The generated <c>ExpectedAt(text, offset)</c>: the terminals the grammar lets stand at the token at an offset.</summary>
        public required Func<string, int, IReadOnlyList<string>> ExpectedAt { get; init; }

        /// <summary>The productions whose nodes are document symbols: <c>[GeneratedCompiler]</c>'s <c>Sections</c>.</summary>
        public ImmutableHashSet<string> Sections { get; init; } = ImmutableHashSet<string>.Empty;

        /// <summary>A word the language reads as one token, which completion puts at the cursor when no word is there.</summary>
        public string CompletionWord { get; init; } = "x";

        /// <summary>The kind of a symbol; null gives the default, File for the root and Object for the rest.</summary>
        public Func<SyntaxNode, SymbolKind?> SymbolKindOf { get; init; } = _ => null;

        /// <summary>
        /// The semantic token of a token whose parser read it as a named terminal, with the nodes
        /// that hold it, innermost last; null gives the default for its terminal.
        /// </summary>
        public Func<SyntaxToken, ImmutableArray<SyntaxNode>, TokenClass?> Classify { get; init; } = (_, _) => null;

        /// <summary>
        /// Completions for a named terminal the grammar expects at the cursor, such as the names a
        /// <c>Name</c> may be; none by default. It gets the terminal, the document's analysis and
        /// the cursor's offset.
        /// </summary>
        public Func<string, DocumentAnalysis, int, IEnumerable<CompletionItem>> CompleteTerminal { get; init; } = (_, _, _) => Array.Empty<CompletionItem>();

        /// <summary>
        /// Problems that take longer to find than a compile, such as errors in code that the
        /// language embeds; none by default. The server runs it off the request path, once the
        /// text has gone unchanged for <see cref="CheckDelay"/>, and publishes its problems with
        /// the compile's. A change cancels a check that is running, and moves the last check's
        /// problems with the text until the next check replaces them. It gets the document's
        /// path, its text and the token that cancels it.
        /// </summary>
        public Func<string, string, CancellationToken, Task<ImmutableArray<TextProblem>>>? Check { get; init; }

        /// <summary>How long the text must go unchanged before <see cref="Check"/> runs.</summary>
        public TimeSpan CheckDelay { get; init; } = TimeSpan.FromMilliseconds(300);
    }

    /// <summary>A semantic token type and its modifiers, from the server's legend (<see cref="Highlighting.Legend"/>).</summary>
    public readonly record struct TokenClass(SemanticTokenType Type, ImmutableArray<SemanticTokenModifier> Modifiers)
    {
        /// <summary>The modifiers; empty for a default array.</summary>
        public ImmutableArray<SemanticTokenModifier> Modifiers { get; init; } = Modifiers.IsDefault ? ImmutableArray<SemanticTokenModifier>.Empty : Modifiers;

        public static implicit operator TokenClass(SemanticTokenType type) => new(type, ImmutableArray<SemanticTokenModifier>.Empty);

        public TokenClass With(SemanticTokenModifier modifier) => new(Type, Modifiers.Add(modifier));
    }
}
