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
    /// class; the hooks after <see cref="BindingUnits"/> are optional, and a language host sets them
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

        /// <summary>
        /// Compiles a whole document as its file name says, for a language whose parser has more than
        /// one start: the start is the one whose ending the name has. Null for a language with one.
        /// </summary>
        public Func<string, string, DocumentAnalysis>? AnalyzeFile { get; init; }

        /// <summary>The generated <c>ExpectedAt(text, offset, fileName)</c>, as <see cref="ExpectedAt"/>, for the start the file name says; null with one start.</summary>
        public Func<string, int, string, IReadOnlyList<string>>? ExpectedAtFile { get; init; }

        /// <summary>The productions whose nodes are document symbols: <c>[GeneratedCompiler]</c>'s <c>BindingUnits</c>.</summary>
        public ImmutableHashSet<string> BindingUnits { get; init; } = ImmutableHashSet<string>.Empty;

        /// <summary>A word the language reads as one token, which completion puts at the cursor when no word is there.</summary>
        public string CompletionWord { get; init; } = "x";

        /// <summary>
        /// What completion puts at the cursor instead of <see cref="CompletionWord"/> when only
        /// spaces come before the word on its line; null for the same word. In YAML a line starts with
        /// a key, so a YAML language's is <c>x:</c>, which <see cref="GeneratedLanguage.Create(System.Type, string, System.Func{string, object})"/>
        /// sets for a lexer marked [GeneratedYamlLexer].
        /// </summary>
        public string? LineStartCompletionWord { get; init; }

        /// <summary>The kind of a symbol; null gives the default, File for the root and Object for the rest.</summary>
        public Func<SyntaxNode, SymbolKind?> SymbolKindOf { get; init; } = _ => null;

        /// <summary>
        /// The semantic token of a keyword or a named terminal, with the nodes that hold it,
        /// innermost last; null gives the default: <c>keyword</c> for a keyword, and for a named
        /// terminal a number, a string or a variable by its terminal's name. A host tells the two
        /// apart by the token's <see cref="SyntaxToken.Kind"/>, which is <c>Keyword</c> for a
        /// keyword. Punctuation doesn't reach it. A class's type and modifiers must be in the
        /// server's legend (<see cref="Features.Highlighting.Legend"/>), which lists every standard one.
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
        /// path and text, the client, and the token that cancels it.
        /// </summary>
        public Func<CheckRequest, CancellationToken, Task<ImmutableArray<TextProblem>>>? Check { get; init; }

        /// <summary>How long the text must go unchanged before <see cref="Check"/> runs.</summary>
        public TimeSpan CheckDelay { get; init; } = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// Runs a document and gives its output, such as what a program prints; none by default.
        /// A client asks with <c>minidsl/run</c>, which the server answers when the language has a
        /// run, and says so with <c>run</c> in the experimental capabilities of its <c>initialize</c>
        /// result. It gets the document's path and text, the client, and the token that cancels it.
        /// </summary>
        public Func<RunRequest, CancellationToken, Task<RunResult>>? Run { get; init; }
    }

    /// <summary>What a check gets: the document's path and text, and the client, which a check may ask for what the server can't get itself.</summary>
    public sealed record CheckRequest(string Path, string Text, Server.DslClient Client);

    /// <summary>What a run gets: the document's path and text, and the client.</summary>
    public sealed record RunRequest(string Path, string Text, Server.DslClient Client)
    {
        /// <summary>
        /// The files in other languages that the client has open on the server, such as code that
        /// a run builds with the document. A playground opens an example's companion files. An
        /// editor opens only the language's documents on its server, so a run there gets none.
        /// </summary>
        public ImmutableArray<OpenFile> OtherFiles { get; init; } = ImmutableArray<OpenFile>.Empty;
    }

    /// <summary>A file open in another language: its path, its LSP language ID, such as <c>csharp</c>, and its text.</summary>
    public sealed record OpenFile(string Path, string LanguageId, string Text);

    /// <summary>What a run gives: its output, as text, and whether it succeeded.</summary>
    public sealed record RunResult(string Output, bool Succeeded);

    /// <summary>A semantic token type and its modifiers, from the server's legend (<see cref="Highlighting.Legend"/>).</summary>
    public readonly record struct TokenClass(SemanticTokenType Type, ImmutableArray<SemanticTokenModifier> Modifiers)
    {
        /// <summary>The modifiers; empty for a default array.</summary>
        public ImmutableArray<SemanticTokenModifier> Modifiers { get; init; } = Modifiers.IsDefault ? ImmutableArray<SemanticTokenModifier>.Empty : Modifiers;

        public static implicit operator TokenClass(SemanticTokenType type) => new(type, ImmutableArray<SemanticTokenModifier>.Empty);

        public TokenClass With(SemanticTokenModifier modifier) => new(Type, Modifiers.Add(modifier));
    }
}
