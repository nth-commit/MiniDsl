using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace MiniDsl
{
    /// <summary>
    /// Writes the token types for one [GeneratedLexer] class, <c>Compile</c> for a
    /// [GeneratedCompiler] class, and for a [GeneratedParser] class the parser: a predictive recursive-descent
    /// parser that looks up to k tokens ahead, one method per production. It never backtracks:
    /// the generator writes no parser for a grammar with a choice that k tokens don't decide.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The generator writes the <c>Token</c> the parser reads: a readonly struct of a
    /// <c>TokenKind</c>, the token's text and its span. A partial part of it can add members,
    /// and can change how a syntax error names a token. TokenKind has a member per named terminal,
    /// and Keyword and Punctuation for the literals the grammar quotes, which the generated
    /// <c>Keywords</c> and <c>Punctuation</c> list for the lexer.
    /// </para>
    /// <para>
    /// The parser builds a tree of <c>Node</c>s, one per production, with a <c>Leaf</c> for
    /// each token. Layout makes recovery possible: NEWLINE, INDENT and DEDENT end and start
    /// lines. A production that only ever starts a line is a place to recover. When it
    /// fails, the parser reports the error, skips to the end of the line and the lines
    /// indented under it, and keeps an <c>Error</c> node in its place.
    /// </para>
    /// </remarks>
    internal sealed partial class Emitter
    {
        private const string Newline = "NEWLINE";
        private const string Indent = "INDENT";
        private const string Dedent = "DEDENT";
        private const string EndOfLine = "the end of the line";

        private static readonly HashSet<string> LineStarts = new HashSet<string> { Newline, Indent, GrammarAnalysis.StartOfFile };
        private static readonly HashSet<string> LineEnds = new HashSet<string> { Newline, Dedent, GrammarAnalysis.EndOfFile };

        private readonly ParserGenerator.Target _target;
        private readonly string _start;

        /// <summary>The productions a whole input can be: Starts on [GeneratedParser], or the first production; <see cref="_start"/> is the first.</summary>
        private readonly ImmutableArray<string> _starts;
        private readonly GrammarFile _file;
        private readonly ImmutableArray<string> _productions;
        private readonly ImmutableHashSet<string> _terminals;
        private readonly ImmutableDictionary<string, string> _kinds;
        private readonly GrammarAnalysis _analysis;
        private readonly Views _views;
        private readonly Positions _positions;
        private readonly StringBuilder _out = new StringBuilder();
        private int _indent;
        private int _fresh;

        private HashSet<(string From, string To)>? _recursions;

        /// <summary>The productions that stand on a line of their own somewhere: where a misplaced line may come from.</summary>
        private readonly HashSet<string> _lineProductions = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The productions that stand on a line of their own in each production, in the order they first occur.</summary>
        private readonly Dictionary<string, List<string>> _lineTargets = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        /// <summary>The productions that start with a line of their own.</summary>
        private readonly HashSet<string> _startsWithLine = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The productions whose <c>Expected_</c> method the parser calls: what a syntax error says it expected where one starts.</summary>
        private readonly HashSet<string> _expected = new HashSet<string>(StringComparer.Ordinal);

        public Emitter(
            ParserGenerator.Target target,
            GrammarFile file,
            ImmutableArray<string> productions,
            ImmutableDictionary<string, string> kinds,
            GrammarAnalysis? analysis,
            Views? views,
            SweepKinds? sweep = null,
            string? grammarText = null,
            LexPlan? lex = null,
            ImmutableDictionary<string, ImmutableArray<string>>? allowed = null)
        {
            _target = target;
            _lex = lex ?? LexPlan.WrittenAlone;
            _allowed = allowed ?? ImmutableDictionary<string, ImmutableArray<string>>.Empty;
            _grammarText = grammarText ?? "";
            _sweep = sweep;
            _file = file;
            _starts = target.StartsOf(file);
            _start = _starts[0];
            _productions = productions;
            _terminals = kinds.Keys.ToImmutableHashSet();
            _kinds = kinds;
            // A lexer's target gets the token types alone, which need neither.
            _analysis = analysis!;
            _views = views!;
            _positions = target.Stage > 0 ? Positions.Build(file, productions, _terminals.Contains) : null!;
        }

        /// <summary>Where the sweep goes, from BindingUnits; null when every node is a unit, and the sweep reads every node.</summary>
        private readonly SweepKinds? _sweep;

        /// <summary>The grammar's text, which a lexer keeps for a parser in another assembly.</summary>
        private readonly string _grammarText;

        /// <summary>Whether a lexer's Lex is generated, and how.</summary>
        private readonly LexPlan _lex;

        /// <summary>The keywords each KeywordsAllowedAs terminal stands for too, as the grammar quotes them.</summary>
        private readonly ImmutableDictionary<string, ImmutableArray<string>> _allowed;

        /// <summary>The lexer's Token: in full in a parser, which is another class.</summary>
        private string Token => _target.TokenType;

        /// <summary>The lexer class, in full: a parser calls its Lex and Matches.</summary>
        private string Lexer => Token.Substring(0, Token.Length - ".Token".Length);

        /// <summary>The lexer's TokenKind, in full in a parser.</summary>
        private string TokenKind => _target.Stage > 0 ? Lexer + ".TokenKind" : "TokenKind";

        /// <summary>
        /// The class that holds the types every stage shares, in full: the lexer, which writes
        /// Span, Stage, Problem and Problems for the parser and compiler that read its tokens.
        /// </summary>
        private string Shared => _target.Stage == 0 ? _target.FullName : Lexer;

        /// <summary>The parser class, in full: a compiler calls its Parse and binds its views.</summary>
        private string Parser => _target.Previous!;

        /// <summary>
        /// The productions that stand on lines of their own in each production, which the
        /// parser recovers line by line. It reads the grammar as the parser code does, without
        /// writing it.
        /// </summary>
        public ImmutableDictionary<string, LineTargets> Lines()
        {
            var length = _out.Length;
            var fresh = _fresh;
            foreach (var production in _productions)
            {
                Production(production);
            }

            _out.Length = length;
            _fresh = fresh;
            return _lineTargets.ToImmutableDictionary(
                p => p.Key,
                p => new LineTargets(p.Value.ToImmutableArray(), _startsWithLine.Contains(p.Key)),
                StringComparer.Ordinal);
        }

        /// <summary>
        /// The parser when the build has failed: the types its class's own methods name, and the
        /// declarations of those methods. Without them, C# reports each method too, which hides
        /// the error that says what to fix.
        /// </summary>
        public string EmitFailed() => Emit(() =>
        {
            Line("// The build failed, so this has only what the class's own methods need.");
            NodeKinds();
            Expectations();
        });

        public string Emit() => Emit(() =>
        {
            switch (_target.Stage)
            {
                case 0:
                    Tokens();
                    LexerMembers();
                    Line();
                    Lines(SharedTypes.Lexer);
                    break;
                case 1:
                    TokenTests();
                    Tree();
                    Views();
                    Runtime();
                    break;
                default:
                    Compiler();
                    break;
            }
        });

        private string Emit(Action members)
        {
            Line("// <auto-generated/>");
            Line("#nullable enable");
            Line("#pragma warning disable");
            if (_target.Namespace != null)
            {
                Line($"namespace {_target.Namespace}");
                Open();
            }

            Line($"{_target.Modifiers} {_target.ClassName}");
            Open();
            members();
            Close();

            if (_target.Namespace != null)
            {
                Close();
            }

            return _out.ToString();
        }

        // ------------------------------------------------------------ tokens

        /// <summary>The token kinds the generator always writes, besides one per named terminal.</summary>
        public static readonly ImmutableArray<string> FixedKinds = ImmutableArray.Create("EndOfFile", "Error", "Keyword", "Punctuation");

        /// <summary>The TokenKind member a named terminal is read as: NEWLINE, INDENT and DEDENT become Newline, Indent and Dedent.</summary>
        public static string KindName(string terminal) => terminal switch
        {
            Newline => "Newline",
            Indent => "Indent",
            Dedent => "Dedent",
            _ => terminal,
        };

        /// <summary>Whether a quoted literal is a keyword, like <c>'forbid'</c>, or punctuation, like <c>'('</c>.</summary>
        /// <summary>
        /// A name from the grammar as a C# identifier: a C# keyword gets an @, so a production
        /// named <c>class</c> is <c>Kind.@class</c> and a field <c>@class</c>.
        /// </summary>
        public static string Id(string name) =>
            Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None ? "@" + name : name;

        public static bool IsKeyword(string literal) =>
            literal.Length > 0
            && (char.IsLetter(literal[0]) || literal[0] == '_')
            && literal.All(c => char.IsLetterOrDigit(c) || c == '_');

        /// <summary>The literals the syntactic productions quote, in ordinal order.</summary>
        private IEnumerable<string> Literals() => Quoted(_file, _productions);

        /// <summary>The literals <paramref name="productions"/> quote, in ordinal order.</summary>
        internal static IEnumerable<string> Quoted(GrammarFile file, IEnumerable<string> productions) => productions
            .SelectMany(p => LiteralsOf(file.Productions[p]))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(l => l, StringComparer.Ordinal);

        private static IEnumerable<string> LiteralsOf(GrammarNode node) =>
            node is Literal literal ? new[] { literal.Text } : node.Children.SelectMany(LiteralsOf);

        /// <summary>
        /// TokenKind and Token, which a lexer for the grammar produces, and the keywords and
        /// punctuation it reads.
        /// </summary>
        private void Tokens()
        {
            var literals = Literals().ToList();
            var keywords = literals.Where(IsKeyword).ToList();
            var punctuation = literals.Where(l => !IsKeyword(l)).OrderByDescending(l => l.Length).ThenBy(l => l, StringComparer.Ordinal).ToList();
            var named = _kinds.Values.Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();

            Lines($$"""
                /// <summary>What a token is. A lexer for the grammar gives each token one of these.</summary>
                public enum TokenKind
                {
                    /// <summary>The end of the input. The token list ends with one.</summary>
                    EndOfFile,

                    /// <summary>Text the lexer couldn't read and has reported. A line with one gets no syntax error.</summary>
                    Error,

                    /// <summary>A word the grammar quotes, such as 'let': one of <see cref="Keywords"/>.</summary>
                    Keyword,

                    /// <summary>Punctuation the grammar quotes, such as '(': one of <see cref="Punctuation"/>.</summary>
                    Punctuation,
                """);
            _indent++;
            foreach (var kind in named)
            {
                var terminals = _kinds.Where(k => k.Value == kind).Select(k => k.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                Line();
                var defined = terminals.Where(t => _file.Productions.ContainsKey(t)).ToList();
                Line(defined.Count > 0
                    ? $"/// <summary>A token the grammar reads as {string.Join(" or ", defined.Select(t => $"<c>{Escape(t + " ::= " + GrammarAnalysis.Render(_file.Productions[t]))}</c>"))}.</summary>"
                    : $"/// <summary>A token the grammar reads as {Escape(string.Join(" or ", terminals))}.</summary>");
                Remarks(string.Join("\n\n", terminals.Select(CommentOf).Where(c => c != null)));
                Line($"{kind},");
            }

            _indent--;
            Lines($$"""
                }

                /// <summary>
                /// A token of the input: what it is, its text, where it is, and how much of the input
                /// it stands for in the nodes that hold it.
                /// </summary>
                public readonly partial struct Token : global::System.IEquatable<Token>
                {
                    private readonly string? _text;
                    private readonly {{Shared}}.Span? _extent;

                    public Token(TokenKind kind, string text, {{Shared}}.Span span)
                    {
                        Kind = kind;
                        _text = text;
                        Span = span;
                        _extent = null;
                    }

                    /// <summary>A token whose nodes cover <paramref name="extent"/>, which holds <paramref name="span"/>.</summary>
                    public Token(TokenKind kind, string text, {{Shared}}.Span span, {{Shared}}.Span extent)
                        : this(kind, text, span)
                    {
                        _extent = extent;
                    }

                    public TokenKind Kind { get; }

                    /// <summary>The token's text. A keyword or punctuation token matches a quoted literal with this text. Empty in a default Token.</summary>
                    public string Text => _text ?? "";

                    /// <summary>Where the token is in the input. A highlight or an error at the token covers this.</summary>
                    public {{Shared}}.Span Span { get; }

                    /// <summary>
                    /// The input the token stands for in a node: a node runs from its first token's
                    /// extent to its last one's. It is <see cref="Span"/> unless a lexer gives it
                    /// more, such as the quotes around text that another format holds, so a node
                    /// covers the quotes while the token's highlight doesn't.
                    /// </summary>
                    public {{Shared}}.Span Extent => _extent ?? Span;

                    /// <summary>The token, standing for <paramref name="extent"/> in its nodes.</summary>
                    public Token WithExtent({{Shared}}.Span extent) => new Token(Kind, Text, Span, extent);

                    /// <summary>Whether the token is of <paramref name="kind"/> and reads <paramref name="text"/>.</summary>
                    public bool Is(TokenKind kind, string text) => Kind == kind && Text == text;

                    /// <summary>Whether the token is the keyword <paramref name="text"/>.</summary>
                    public bool IsKeyword(string text) => Is(TokenKind.Keyword, text);

                    /// <summary>Whether the token is the punctuation <paramref name="text"/>.</summary>
                    public bool IsPunctuation(string text) => Is(TokenKind.Punctuation, text);

                    public bool Equals(Token other) =>
                        Kind == other.Kind && Span == other.Span && Extent == other.Extent && string.Equals(Text, other.Text);

                    public override bool Equals(object? obj) => obj is Token other && Equals(other);

                    public override int GetHashCode()
                    {
                        unchecked
                        {
                            return (((int)Kind * 31) + Span.GetHashCode()) * 31 + Text.GetHashCode();
                        }
                    }

                    public static bool operator ==(Token left, Token right) => left.Equals(right);

                    public static bool operator !=(Token left, Token right) => !left.Equals(right);

                    public override string ToString() => Extent == Span ? $"{Kind} '{Text}' {Span}" : $"{Kind} '{Text}' {Span} in {Extent}";
                }

                /// <summary>The words the grammar quotes, in ordinal order. A lexer reads these as keywords.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> Keywords { get; } = new string[] { {{string.Join(", ", keywords.Select(Quote))}} };

                /// <summary>The punctuation the grammar quotes, longest first, so that a lexer that tries them in order reads the longest.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> Punctuation { get; } = new string[] { {{string.Join(", ", punctuation.Select(Quote))}} };

                private static readonly global::System.Collections.Generic.HashSet<string> KeywordSet = new global::System.Collections.Generic.HashSet<string>(Keywords, global::System.StringComparer.Ordinal);

                /// <summary>Whether <paramref name="word"/> is one of <see cref="Keywords"/>.</summary>
                public static bool IsKeyword(string word) => KeywordSet.Contains(word);

                """);
        }

        /// <summary>
        /// What a lexer adds to its token types: Matches, which tests a token against a terminal,
        /// and Lex, generated or the hook its class implements.
        /// </summary>
        /// <summary>
        /// StandsFor: the kind a keyword token is read as where the grammar expects a terminal of
        /// KeywordsAllowedAs that it stands for, or null.
        /// </summary>
        private void StandsFor()
        {
            Lines($$"""
                /// <summary>
                /// The kind <paramref name="token"/> is read as where the grammar expects
                /// <paramref name="terminal"/>: a keyword the terminal stands for, by KeywordsAllowedAs,
                /// is read as the terminal. Null for any other token.
                /// </summary>
                private static {{TokenKind}}? StandsFor({{Token}} token, string terminal, bool scoped)
                {
                """);
            _indent++;
            Line($"if (KindOf(token) != {TokenKind}.Keyword)");
            Line("{");
            Line("    return null;");
            Line("}");
            Line();
            Line("return terminal switch");
            Line("{");
            // A terminal allowed everywhere takes its keywords anywhere; one allowed inside
            // productions only, where the parser reads it in one of them.
            var byTerminal = _allowed.GroupBy(p => p.Key.Contains('>') ? p.Key.Substring(p.Key.IndexOf('>') + 1) : p.Key, StringComparer.Ordinal);
            foreach (var group in byTerminal.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var words = string.Join(" or ", group.SelectMany(p => p.Value).Distinct(StringComparer.Ordinal).Select(k => Quote(k.Substring(1, k.Length - 2))));
                var scoped = _allowed.ContainsKey(group.Key) ? "" : "scoped && ";
                Line($"    {Quote(group.Key)} when {scoped}token.Text is {words} => {TokenKind}.{_kinds[group.Key]},");
            }

            Line("    _ => null,");
            Line("};");

            _indent--;
            Line("}");
            Line();
        }

        private void LexerMembers()
        {
            Lines("""
                /// <summary>Whether <paramref name="token"/> is <paramref name="terminal"/>: a quoted literal such as 'x', or a named terminal.</summary>
                public static bool Matches(Token token, string terminal)
                {
                    switch (terminal)
                    {
                """);
            _indent += 2;
            foreach (var pair in _kinds.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                Line($"case {Quote(pair.Key)}: return token.Kind == TokenKind.{pair.Value};");
            }

            Lines("""
                default:
                    if (terminal.Length < 2 || terminal[0] != '\'')
                    {
                        return false;
                    }

                    var text = token.Text;
                    return (token.Kind == TokenKind.Keyword || token.Kind == TokenKind.Punctuation)
                        && terminal.Length == text.Length + 2
                        && string.CompareOrdinal(terminal, 1, text, 0, text.Length) == 0;
                """);
            _indent--;
            Line("}");
            _indent--;
            Line("}");
            Line();
            if (_lex == LexPlan.Failed)
            {
                Lines($$"""
                    /// <summary>The build failed, so this has no way to read <paramref name="text"/>.</summary>
                    {{_target.Accessibility}} static global::System.Collections.Generic.IReadOnlyList<Token> Lex(string text, {{Shared}}.Problems problems) =>
                        throw new global::System.NotSupportedException("The build of the lexer failed.");

                    """);
            }
            else if (_lex.Unwritten == null && !_lex.Written)
            {
                GeneratedLex();
            }
            else
            {
                var unwritten = !_lex.Written && _lex.Unwritten is { } reason
                    ? $"\n/// <remarks>The generator writes Lex when it can read every terminal from the grammar, but {Escape(reason)}.</remarks>"
                    : "";
                Lines($$"""
                    /// <summary>
                    /// The tokens of <paramref name="text"/>, ending with an EndOfFile token. A part it
                    /// can't read is reported in <paramref name="problems"/> and given as an Error token.
                    /// A parser of this lexer's tokens calls it.
                    /// </summary>{{unwritten}}
                    {{_target.Accessibility}} static partial global::System.Collections.Generic.IReadOnlyList<Token> Lex(string text, {{Shared}}.Problems problems);

                    """);
            
                if (_lex.Written && _lex.Unwritten == null)
                {
                    RangeLex();
                }
            }

            Lines($$"""
                /// <summary>
                /// The text of the grammar, {{Escape(_target.Grammar)}}. A parser in another assembly reads it from
                /// here, since that assembly's AdditionalFiles don't have it.
                /// </summary>
                public const string Grammar = {{Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(_grammarText, quote: true)}};

                /// <summary>The MiniDsl that generated the lexer. A parser in another assembly needs the same one.</summary>
                public const string GeneratorVersion = {{Quote(ParserGenerator.Version)}};
                """);
        }

        /// <summary>
        /// Lex, from the terminals' patterns: at each place the longest token, where a keyword or
        /// punctuation wins a tie with a terminal, and a terminal one with a terminal after it.
        /// Spaces, tabs and line breaks between tokens are skipped, unless SkipWhitespace is
        /// false, and NEWLINE comes between two lines that hold tokens. With layout, a line indented deeper than the one before
        /// it gets INDENT in place of NEWLINE, and one less indented a DEDENT for each block it
        /// closes, before its NEWLINE.
        /// </summary>
        private void GeneratedLex()
        {
            const string regex = "global::System.Text.RegularExpressions.Regex";
            var patterns = string.Join(",\n", _lex.Terminals.Select(t =>
                $"    new {regex}({Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(@"\G(?:" + t.Pattern + ")", quote: true)}, global::System.Text.RegularExpressions.RegexOptions.CultureInvariant)"));
            var kinds = string.Join(", ", _lex.Terminals.Select(t => "TokenKind." + t.Kind));
            var brackets = _lex.Brackets.Length > 0;
            var outside = brackets ? " && depth == 0" : "";
            var newline = _lex.Layout
                ? $$"""

                        var lineStart = LineStart(text, at);
                        var column = at - lineStart;
                        if (tokens.Count == 0)
                        {
                            if (column > 0)
                            {
                                problems.Error(new {{Shared}}.Span(at, length), "The first line must not be indented");
                                errorLine = lineStart;
                            }
                        }
                        else if (lineBreak >= 0{{outside}})
                        {
                            // A line gets one layout error: a tab in its indentation, reported over the
                            // indentation, or else its misalignment.
                            var tabbed = text.IndexOf('\t', lineStart, column) >= 0;
                            if (tabbed)
                            {
                                problems.Error(new {{Shared}}.Span(lineStart, column), "Indent with spaces, not tabs");
                                errorLine = lineStart;
                            }

                            var misaligned = false;
                            if (column > indents.Peek())
                            {
                                indents.Push(column);
                                tokens.Add(new Token(TokenKind.Indent, "", new {{Shared}}.Span(at, 0)));
                            }
                            else
                            {
                                while (column < indents.Peek())
                                {
                                    indents.Pop();
                                    tokens.Add(new Token(TokenKind.Dedent, "", new {{Shared}}.Span(lineBreak, 0)));
                                }

                                tokens.Add(new Token(TokenKind.Newline, "\n", new {{Shared}}.Span(lineBreak, 1)));
                                misaligned = column != indents.Peek();
                                if (misaligned && !tabbed)
                                {
                                    problems.Error(new {{Shared}}.Span(at, length), "This line's indentation matches no enclosing line");
                                    errorLine = lineStart;
                                }
                            }

                            // The line is reported: an Error token keeps the parser from reporting it again.
                            if (tabbed || misaligned)
                            {
                                tokens.Add(new Token(TokenKind.Error, "", new {{Shared}}.Span(at, 0)));
                            }
                        }

                """
                : _lex.Newline
                ? $$"""

                        if (lineBreak >= 0 && tokens.Count > 0{{outside}})
                        {
                            tokens.Add(new Token(TokenKind.Newline, "\n", new {{Shared}}.Span(lineBreak, 1)));
                        }

                """
                : "";
            var indents = (_lex.Layout
                ? """


                    // The indentation of each open block, the innermost last. The file's is 0.
                    var indents = new global::System.Collections.Generic.Stack<int>();
                    indents.Push(0);
                """
                : "") + (brackets
                ? """


                    // How many brackets are open: inside them a line break is only space.
                    var depth = 0;
                """
                : "");
            var openers = string.Join(" or ", _lex.Brackets.Select(b => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(b[0], quote: true)));
            var closers = string.Join(" or ", _lex.Brackets.Select(b => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(b[1], quote: true)));
            var bracketCount = brackets
                ? $$"""
                        if (kind == TokenKind.Punctuation && length == 1)
                        {
                            if (text[at] is {{openers}})
                            {
                                depth++;
                            }
                            else if (text[at] is {{closers}} && depth > 0)
                            {
                                depth--;
                            }
                        }


                """
                : "";
            var spanning = !brackets ? "" : _lex.Layout || _lex.Newline
                ? $"\n/// Inside brackets, {string.Join(" ", _lex.Brackets)}, a line break is only space, and makes no {(_lex.Layout ? "NEWLINE, INDENT or DEDENT" : "NEWLINE")}."
                : "";
            var closes = _lex.Layout
                ? $$"""

                    while (indents.Count > 1)
                    {
                        indents.Pop();
                        tokens.Add(new Token(TokenKind.Dedent, "", new {{Shared}}.Span(text.Length, 0)));
                    }

                """
                : "";
            var remarks = _lex.Layout
                ? """

                /// <remarks>
                /// A token starts a line when a line break comes between it and the token before. A
                /// line indented deeper than the open block opens a block, with INDENT. A line less
                /// indented gets a DEDENT for each block it closes, and NEWLINE. Any other line gets
                /// NEWLINE. The file's end closes the blocks still open. An indented first line is an
                /// error, at its first token. So is a tab in the indentation, over the indentation,
                /// and, on a line without one, an indentation that matches no open block, at its
                /// first token; a line with either gets an Error token, so the parser doesn't report
                /// it again.
                /// </remarks>
                """
                : "";
            var skips = _lex.SkipWhitespace;
            var skipped = skips
                ? "Spaces, tabs\n/// and line breaks between tokens are skipped. A run"
                : "No\n/// whitespace is skipped. A run";
            var lineBreak = skips
                ? """


                    // The first line break since the last token, or -1.
                    var lineBreak = -1;
                """
                : "";
            var skip = skips
                ? """
                        while (at < text.Length && IsSpace(text[at]))
                        {
                            if (text[at] == '\n' && lineBreak < 0)
                            {
                                lineBreak = at;
                            }

                            at++;
                        }


                """
                : "";
            var lineRead = skips ? "\n        lineBreak = -1;" : "";
            var unspaced = skips ? "!IsSpace(text[at]) && " : "";
            var isSpace = skips
                ? """
                private static bool IsSpace(char c) => c == ' ' || c == '\t' || c == '\r' || c == '\n';


                """
                : "";
            Lines($$"""
                /// <summary>The pattern of each terminal, from its production in the grammar.</summary>
                private static readonly {{regex}}[] TerminalPatterns =
                {
                {{patterns}}
                };

                /// <summary>The kind of token each of <see cref="TerminalPatterns"/> reads.</summary>
                private static readonly TokenKind[] TerminalKinds = { {{kinds}} };

                /// <summary>
                /// The tokens of <paramref name="text"/>, ending with an EndOfFile token: at each place,
                /// the longest a keyword, punctuation or terminal reads. A keyword or punctuation wins a
                /// tie with a terminal, and a terminal one with a terminal listed after it. {{skipped}} of characters nothing reads is
                /// given as an Error token, and reported in <paramref name="problems"/>, in the words of
                /// <see cref="WordUnreadable"/>. A line gets one lexical error, its first.{{spanning}}
                /// </summary>{{remarks}}
                {{_target.Accessibility}} static global::System.Collections.Generic.IReadOnlyList<Token> Lex(string text, {{Shared}}.Problems problems)
                {
                    var tokens = new global::System.Collections.Generic.List<Token>();
                    var at = 0;{{indents}}

                    // Where the line with the last lexical error starts, or -1: a line gets one.
                    var errorLine = -1;{{lineBreak}}
                    while (true)
                    {
                {{skip}}        if (at >= text.Length)
                        {
                            break;
                        }

                        var length = LongestToken(text, at, out var kind);{{newline}}{{lineRead}}
                        if (length == 0)
                        {
                            var start = at;
                            do
                            {
                                at++;
                            }
                            while (at < text.Length && {{unspaced}}LongestToken(text, at, out _) == 0);

                            var unread = new {{Shared}}.Span(start, at - start);
                            if (LineStart(text, start) != errorLine)
                            {
                                var message = "Can't read '" + text.Substring(start, unread.Length) + "'";
                                var reported = unread;
                                WordUnreadable(text, unread, ref reported, ref message);
                                problems.Error(reported, message);
                                errorLine = LineStart(text, start);
                            }

                            tokens.Add(new Token(TokenKind.Error, text.Substring(start, unread.Length), unread));
                            continue;
                        }

                {{bracketCount}}        tokens.Add(new Token(kind, text.Substring(at, length), new {{Shared}}.Span(at, length)));
                        at += length;
                    }
                {{closes}}
                    tokens.Add(new Token(TokenKind.EndOfFile, "", new {{Shared}}.Span(text.Length, 0)));
                    return tokens;
                }

                {{isSpace}}/// <summary>Where the line that holds <paramref name="at"/> starts.</summary>
                private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

                /// <summary>
                /// Words the error for text Lex can't read, at <paramref name="unread"/> in
                /// <paramref name="text"/>: <paramref name="message"/> starts as "Can't read '…'", and
                /// <paramref name="reported"/>, where the error is reported, as <paramref name="unread"/>.
                /// Write it to word the error for the language, such as for a construct of another
                /// language that the text holds, or to report it over more of the line. The Error
                /// token keeps <paramref name="unread"/>.
                /// </summary>
                static partial void WordUnreadable(string text, {{Shared}}.Span unread, ref {{Shared}}.Span reported, ref string message);

                /// <summary>The length of the longest token at <paramref name="at"/>, and its kind; 0 when nothing reads a token there.</summary>
                private static int LongestToken(string text, int at, out TokenKind kind)
                {
                    var length = 0;
                    kind = TokenKind.Error;
                    foreach (var keyword in Keywords)
                    {
                        if (keyword.Length > length && string.CompareOrdinal(text, at, keyword, 0, keyword.Length) == 0)
                        {
                            length = keyword.Length;
                            kind = TokenKind.Keyword;
                        }
                    }

                    foreach (var punctuation in Punctuation)
                    {
                        if (punctuation.Length > length && string.CompareOrdinal(text, at, punctuation, 0, punctuation.Length) == 0)
                        {
                            length = punctuation.Length;
                            kind = TokenKind.Punctuation;
                        }
                    }

                    for (var i = 0; i < TerminalPatterns.Length; i++)
                    {
                        var match = TerminalPatterns[i].Match(text, at);
                        if (match.Success && match.Length > length)
                        {
                            length = match.Length;
                            kind = TerminalKinds[i];
                        }
                    }

                    return length;
                }

                """);
        }

        /// <summary>
        /// LexRange, for a class that writes Lex: the generated lexer, from the patterns of the
        /// terminals that have a production, over a part of the text, such as an expression that
        /// another format holds.
        /// </summary>
        private void RangeLex()
        {
            const string regex = "global::System.Text.RegularExpressions.Regex";
            var patterns = string.Join(",\n", _lex.Terminals.Select(t =>
                $"    new {regex}({Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(@"\G(?:" + t.Pattern + ")", quote: true)}, global::System.Text.RegularExpressions.RegexOptions.CultureInvariant)"));
            var kinds = string.Join(", ", _lex.Terminals.Select(t => "TokenKind." + t.Kind));
            Lines($$"""
                /// <summary>The pattern of each terminal that has a production in the grammar.</summary>
                private static readonly {{regex}}[] TerminalPatterns =
                {
                {{patterns}}
                };

                /// <summary>The kind of token each of <see cref="TerminalPatterns"/> reads.</summary>
                private static readonly TokenKind[] TerminalKinds = { {{kinds}} };

                /// <summary>
                /// The tokens of the part of <paramref name="text"/> that starts at <paramref name="start"/>
                /// and is <paramref name="length"/> long, read as a generated Lex reads them: at each place
                /// the longest a keyword, punctuation or a terminal with a production reads. Spaces, tabs
                /// and line breaks between tokens are skipped. A run of characters nothing reads is an
                /// Error token, and reported in <paramref name="problems"/>, one error a line. Spans are
                /// in <paramref name="text"/>. No EndOfFile token ends the list, so a Lex can put the
                /// tokens among its own.
                /// </summary>
                {{_target.Accessibility}} static global::System.Collections.Generic.IReadOnlyList<Token> LexRange(string text, int start, int length, {{Shared}}.Problems problems)
                {
                    var part = text.Substring(start, length);
                    var tokens = new global::System.Collections.Generic.List<Token>();
                    var at = 0;

                    // Where the line with the last lexical error starts, or -1: a line gets one.
                    var errorLine = -1;
                    while (true)
                    {
                        while (at < part.Length && IsSpace(part[at]))
                        {
                            at++;
                        }

                        if (at >= part.Length)
                        {
                            break;
                        }

                        var read = LongestToken(part, at, out var kind);
                        if (read == 0)
                        {
                            var from = at;
                            do
                            {
                                at++;
                            }
                            while (at < part.Length && !IsSpace(part[at]) && LongestToken(part, at, out _) == 0);

                            var unread = new {{Shared}}.Span(start + from, at - from);
                            var line = LineStart(text, unread.Start);
                            if (line != errorLine)
                            {
                                var message = "Can't read '" + part.Substring(from, at - from) + "'";
                                var reported = unread;
                                WordUnreadable(text, unread, ref reported, ref message);
                                problems.Error(reported, message);
                                errorLine = line;
                            }

                            tokens.Add(new Token(TokenKind.Error, part.Substring(from, at - from), unread));
                            continue;
                        }

                        tokens.Add(new Token(kind, part.Substring(at, read), new {{Shared}}.Span(start + at, read)));
                        at += read;
                    }

                    return tokens;
                }

                private static bool IsSpace(char c) => c == ' ' || c == '\t' || c == '\r' || c == '\n';

                /// <summary>Where the line that holds <paramref name="at"/> starts.</summary>
                private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

                /// <summary>
                /// Words the error for text LexRange can't read, at <paramref name="unread"/> in
                /// <paramref name="text"/>: <paramref name="message"/> starts as "Can't read '…'", and
                /// <paramref name="reported"/> as <paramref name="unread"/>.
                /// </summary>
                static partial void WordUnreadable(string text, {{Shared}}.Span unread, ref {{Shared}}.Span reported, ref string message);

                /// <summary>The length of the longest token at <paramref name="at"/>, and its kind; 0 when nothing reads a token there.</summary>
                private static int LongestToken(string text, int at, out TokenKind kind)
                {
                    var length = 0;
                    kind = TokenKind.Error;
                    foreach (var keyword in Keywords)
                    {
                        if (keyword.Length > length && string.CompareOrdinal(text, at, keyword, 0, keyword.Length) == 0)
                        {
                            length = keyword.Length;
                            kind = TokenKind.Keyword;
                        }
                    }

                    foreach (var punctuation in Punctuation)
                    {
                        if (punctuation.Length > length && string.CompareOrdinal(text, at, punctuation, 0, punctuation.Length) == 0)
                        {
                            length = punctuation.Length;
                            kind = TokenKind.Punctuation;
                        }
                    }

                    for (var i = 0; i < TerminalPatterns.Length; i++)
                    {
                        var match = TerminalPatterns[i].Match(text, at);
                        if (match.Success && match.Length > length)
                        {
                            length = match.Length;
                            kind = TerminalKinds[i];
                        }
                    }

                    return length;
                }

                """);
        }

        /// <summary>How the parser reads a token: its kind, its text, how a syntax error words it, and whether it is a terminal.</summary>
        private void TokenTests()
        {
            var layout = new[] { ("Newline", "the end of the line"), ("Indent", "an indented line"), ("Dedent", "the end of the line") };
            var named = _kinds.Values.ToImmutableHashSet(StringComparer.Ordinal);

            // The layout kinds' descriptions, each followed by the switch's indentation for the next arm.
            var describeLayout = string.Concat(layout
                .Where(l => named.Contains(l.Item1))
                .Select(l => $"{TokenKind}.{l.Item1} => \"{l.Item2}\",\n" + new string(' ', 4)));

            Lines($$"""
                private static {{TokenKind}} KindOf({{Token}} token) => token.Kind;

                private static string TextOf({{Token}} token) => token.Text;

                /// <summary>
                /// The token as a syntax error names it: "Expected ..., found <i>this</i>".
                /// <see cref="FoundLabel"/> can word it; this is the wording when that gives null.
                /// </summary>
                public static string Describe({{Token}} token) => FoundLabel(token) ?? token.Kind switch
                {
                    {{TokenKind}}.EndOfFile => "the end of the input",
                    {{describeLayout}}{{TokenKind}}.Error or {{TokenKind}}.Keyword or {{TokenKind}}.Punctuation => $"'{token.Text}'",
                    _ => $"{token.Kind} '{token.Text}'",
                };

                private static bool IsEnd({{Token}} token) => KindOf(token) == {{TokenKind}}.EndOfFile;

                private static bool IsError({{Token}} token) => KindOf(token) == {{TokenKind}}.Error;

                /// <summary>Whether <paramref name="token"/> is <paramref name="terminal"/>, as the lexer tests it.</summary>
                private static bool Matches({{Token}} token, string terminal) => {{Lexer}}.Matches(token, terminal);

                """);
            if (_allowed.Count > 0)
            {
                StandsFor();
            }
        }

        // ------------------------------------------------------------ tree

        private void Tree()
        {
            var startArgument = _starts.Length > 1 ? ", start" : "";
            var startParameter = _starts.Length > 1 ? ", Start start" : "";
                        NodeKinds();
            Expectations();

            Lines($$"""
                /// <summary>A node or a token of the tree. The span leaves out layout tokens.</summary>
                public abstract class Element
                {
                    /// <summary>Where the element is in the input.</summary>
                    public abstract {{Shared}}.Span Span { get; }
                }

                /// <summary>A token, and the terminal it was read as; null in an error node.</summary>
                public sealed class Leaf : Element
                {
                    public Leaf({{Token}} token, string? terminal)
                    {
                        Token = token;
                        Terminal = terminal;
                    }

                    public {{Token}} Token { get; }

                    public string? Terminal { get; }

                    public override {{Shared}}.Span Span => Token.Span;

                    public override string ToString() => Describe(Token);
                }

                /// <summary>A production, with the tokens and productions it read, in order.</summary>
                public sealed class Node : Element
                {
                    private readonly {{Shared}}.Span _span;

                    public Node(Kind kind, global::System.Collections.Generic.IReadOnlyList<Element> children, {{Shared}}.Span span)
                    {
                        Kind = kind;
                        Children = children;
                        _span = span;
                    }

                    public Kind Kind { get; }

                    public global::System.Collections.Generic.IReadOnlyList<Element> Children { get; }

                    public override {{Shared}}.Span Span => _span;

                    /// <summary>The first child token read as <paramref name="terminal"/>.</summary>
                    public Leaf? Find(string terminal)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Leaf leaf && leaf.Terminal == terminal)
                            {
                                return leaf;
                            }
                        }

                        return null;
                    }

                    /// <summary>The child tokens read as <paramref name="terminal"/>.</summary>
                    public global::System.Collections.Generic.IEnumerable<Leaf> FindAll(string terminal)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Leaf leaf && leaf.Terminal == terminal)
                            {
                                yield return leaf;
                            }
                        }
                    }

                    /// <summary>The first child node of <paramref name="kind"/>.</summary>
                    public Node? First(Kind kind)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Node node && node.Kind == kind)
                            {
                                return node;
                            }
                        }

                        return null;
                    }

                    /// <summary>Whether child <paramref name="index"/> is a token read as <paramref name="terminal"/>.</summary>
                    public bool HasLeaf(int index, string terminal) =>
                        index < Children.Count && Children[index] is Leaf leaf && leaf.Terminal == terminal;

                    /// <summary>Whether child <paramref name="index"/> is a node of <paramref name="kind"/>.</summary>
                    public bool HasNode(int index, Kind kind) =>
                        index < Children.Count && Children[index] is Node node && node.Kind == kind;

                    /// <summary>Whether the child tokens include tokens read as <paramref name="terminals"/>, one after another.</summary>
                    public bool HasRun(params string[] terminals)
                    {
                        for (var i = 0; i + terminals.Length <= Children.Count; i++)
                        {
                            var j = 0;
                            while (j < terminals.Length && Children[i + j] is Leaf leaf && leaf.Terminal == terminals[j])
                            {
                                j++;
                            }

                            if (j == terminals.Length)
                            {
                                return true;
                            }
                        }

                        return false;
                    }

                    /// <summary>The text of the tokens in the node, at any depth, a space between each two.</summary>
                    public string Words()
                    {
                        var words = new global::System.Collections.Generic.List<string>();
                        AddWords(this, words);
                        return string.Join(" ", words);
                    }

                    private static void AddWords(Element element, global::System.Collections.Generic.List<string> words)
                    {
                        if (element is Leaf leaf)
                        {
                            words.Add(leaf.Token.Text);
                        }
                        else if (element is Node node)
                        {
                            foreach (var child in node.Children)
                            {
                                AddWords(child, words);
                            }
                        }
                    }

                    /// <summary>The child nodes of <paramref name="kind"/>.</summary>
                    public global::System.Collections.Generic.IEnumerable<Node> Nodes(Kind kind)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Node node && node.Kind == kind)
                            {
                                yield return node;
                            }
                        }
                    }

                    /// <summary>
                    /// The Error node where the parser stopped reading the node: its last child, or the
                    /// one the last child ends with. Null when the parser read the node to its end. An
                    /// Error in place of a line inside the node isn't where the node stopped.
                    /// </summary>
                    public Node? ErrorAtEnd() =>
                        Children.Count > 0 && Children[Children.Count - 1] is Node last
                            ? last.Kind == Kind.Error ? last : last.ErrorAtEnd()
                            : null;

                    /// <summary>
                    /// The nodes that stand on lines of their own among the children: each one after
                    /// NEWLINE or INDENT, or right after another such node, and the first child when
                    /// <paramref name="atStart"/>. A line whose node holds nothing but the Error or
                    /// Misplaced node the parser put in its place is that node.
                    /// </summary>
                    public global::System.Collections.Generic.IEnumerable<Node> Lines(bool atStart)
                    {
                        var line = atStart;
                        foreach (var child in Children)
                        {
                            if (child is Leaf leaf)
                            {
                                line = leaf.Terminal is "NEWLINE" or "INDENT";
                            }
                            else if (line && child is Node node)
                            {
                                yield return node.Children.Count == 1 && node.Children[0] is Node { Kind: Kind.Error or Kind.Misplaced } inner ? inner : node;
                            }
                        }
                    }

                    public override string ToString() => $"{Kind} {Span}";
                }

                /// <summary>A syntax error: "Expected ..., found ...", at a span of the text.</summary>
                public sealed class Diagnostic
                {
                    public Diagnostic({{Shared}}.Span span, string message, Node node, int token, Position? at, string expected, string found, Diagnostic? inner = null, bool tooDeep = false)
                    {
                        Span = span;
                        Message = message;
                        Node = node;
                        Token = token;
                        At = at;
                        Expected = expected;
                        Found = found;
                        Inner = inner;
                        TooDeep = tooDeep;
                    }

                    /// <summary>Where the error is in the input.</summary>
                    public {{Shared}}.Span Span { get; }

                    public string Message { get; }

                    /// <summary>The Error or Misplaced node the parser put where the parse failed.</summary>
                    public Node Node { get; }

                    /// <summary>The index of the token where the parse failed.</summary>
                    public int Token { get; }

                    /// <summary>The place in the grammar where the parse failed; null at the end of a line or the input.</summary>
                    public Position? At { get; }

                    /// <summary>What the parser expected at that token, in the words of the error's message.</summary>
                    public string Expected { get; }

                    /// <summary>The token the parser found there, in the words of the error's message.</summary>
                    public string Found { get; }

                    /// <summary>The nodes from the root to the one that holds <see cref="Node"/>, outermost first.</summary>
                    public global::System.Collections.Generic.IReadOnlyList<Node> Path { get; internal set; } = global::System.Array.Empty<Node>();

                    /// <summary>
                    /// For a line that reads as no line of the grammar: what is wrong with it read as the
                    /// line its first tokens start. Null when they start none.
                    /// </summary>
                    public Diagnostic? Inner { get; }

                    /// <summary>
                    /// Whether the text nests deeper than the attribute's MaxDepth here: then nothing
                    /// was expected, and <see cref="Expected"/> is empty.
                    /// </summary>
                    public bool TooDeep { get; }

                    /// <summary>The error with what it expected in other words, and what it found.</summary>
                    public Diagnostic Expecting(string expected) =>
                        new Diagnostic(Span, $"Expected {expected}, found {Found}", Node, Token, At, expected, Found, Inner, TooDeep) { Path = Path };

                    /// <summary>The error with another message, at <paramref name="span"/>.</summary>
                    public Diagnostic With({{Shared}}.Span span, string message) =>
                        new Diagnostic(span, message, Node, Token, At, Expected, Found, Inner, TooDeep) { Path = Path };

                    public override string ToString() => $"{Span}: {Message}";
                }

                /// <summary>The tree, and the syntax errors in the order of their position.</summary>
                public sealed class Result
                {
                    public Result(Node root, global::System.Collections.Generic.IReadOnlyList<Diagnostic> diagnostics)
                    {
                        Root = root;
                        Diagnostics = diagnostics;
                    }

                    public Node Root { get; }

                    public global::System.Collections.Generic.IReadOnlyList<Diagnostic> Diagnostics { get; }
                }

                /// <summary>
                /// Parses a whole input as {{_start}}. A line that fails becomes an Error node, and
                /// parsing goes on after it.
                /// </summary>
                public static Result Parse(global::System.Collections.Generic.IReadOnlyList<{{Token}}> tokens) => new Parser(tokens).Run();

                /// <summary>
                /// Lexes <paramref name="text"/> with {{Lexer.Substring(Lexer.LastIndexOf('.') + 1)}}, which reports what it can't
                /// read in <paramref name="problems"/>, then parses the tokens.
                /// </summary>
                public static Result Parse(string text, {{Shared}}.Problems problems) => Parse({{Lexer}}.Lex(text, problems));{{StartMembers()}}

                /// <summary>
                /// The terminals the grammar lets stand at the first token of <paramref name="text"/>
                /// that starts at <paramref name="offset"/> or after it, layout aside: see
                /// <see cref="ExpectedAt(global::System.Collections.Generic.IReadOnlyList{{{Token}}}, int)"/>.
                /// An editor gives it the text up to the cursor and the word being typed there.
                /// </summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> ExpectedAt(string text, int offset{{startParameter}})
                {
                    var tokens = {{Lexer}}.Lex(text, new {{Shared}}.Problems { Stage = {{Shared}}.Stage.Lexical });
                    var index = 0;
                    while (index < tokens.Count - 1
                        && (tokens[index].Span.Start < offset || Matches(tokens[index], "{{Newline}}") || Matches(tokens[index], "{{Indent}}") || Matches(tokens[index], "{{Dedent}}")))
                    {
                        index++;
                    }

                    return ExpectedAt(tokens, index{{startArgument}});
                }

                /// <summary>
                /// The terminals the grammar lets stand at token <paramref name="index"/>, as the
                /// grammar writes them: <c>'let'</c> for a literal, <c>Name</c> for a named terminal,
                /// <c>{{GrammarAnalysis.EndOfFile}}</c> for the end of the input. They are the ones the parser
                /// tests there, in the order it first tests them, while it parses <paramref name="tokens"/>
                /// with that token read as one the lexer couldn't read, up to the first line that
                /// fails there: they hold for the tokens before it. An editor completes with them.
                /// </summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> ExpectedAt(global::System.Collections.Generic.IReadOnlyList<{{Token}}> tokens, int index{{startParameter}})
                {
                    // The token there reads as one the lexer couldn't read, which matches nothing, so
                    // every choice tests each of its options there.
                    var read = new global::System.Collections.Generic.List<{{Token}}>(tokens);
                    if (index >= 0 && index < read.Count - 1)
                    {
                        read[index] = new {{Token}}({{TokenKind}}.Error, read[index].Text, read[index].Span, read[index].Extent);
                    }

                    var parser = new Parser(read, index{{startArgument}});
                    parser.Run();
                    return parser.Expected;
                }

                /// <summary>
                /// Binds every item, so each reports its own errors, and gives the results in order;
                /// null when any item gives null. A node with parts that can fail binds its list
                /// with this: <c>All(sum.Terms, Bind)</c>.
                /// </summary>
                public static global::System.Collections.Generic.IReadOnlyList<TResult>? All<TItem, TResult>(global::System.Collections.Generic.IEnumerable<TItem> items, global::System.Func<TItem, TResult?> bind)
                    where TResult : class
                {
                    var results = new global::System.Collections.Generic.List<TResult>();
                    var failed = false;
                    foreach (var item in items)
                    {
                        if (bind(item) is { } result)
                        {
                            results.Add(result);
                        }
                        else
                        {
                            failed = true;
                        }
                    }

                    return failed ? null : results;
                }

                /// <inheritdoc cref="All{TItem, TResult}(global::System.Collections.Generic.IEnumerable{TItem}, global::System.Func{TItem, TResult})"/>
                public static global::System.Collections.Generic.IReadOnlyList<TResult>? All<TItem, TResult>(global::System.Collections.Generic.IEnumerable<TItem> items, global::System.Func<TItem, TResult?> bind)
                    where TResult : struct
                {
                    var results = new global::System.Collections.Generic.List<TResult>();
                    var failed = false;
                    foreach (var item in items)
                    {
                        if (bind(item) is { } result)
                        {
                            results.Add(result);
                        }
                        else
                        {
                            failed = true;
                        }
                    }

                    return failed ? null : results;
                }

                /// <summary>
                /// Decides whether the parser reports a misplaced line: one that reads as
                /// <paramref name="line"/> where <paramref name="within"/> doesn't allow it. The parser
                /// reports it unless this sets <paramref name="report"/> to false. The Misplaced node
                /// stays in the tree either way, for a later pass to read and report in its own words.
                /// </summary>
                static partial void ReportMisplaced(Kind within, Kind line, ref bool report);

                /// <summary>
                /// Rewords a syntax error once the tree is built, or drops it: the parser reports
                /// <paramref name="report"/>, which starts as <paramref name="error"/>, unless this
                /// sets it to null. <see cref="Diagnostic.Path"/> holds the nodes around the error.
                /// </summary>
                static partial void Reword(Diagnostic error, ref Diagnostic? report);

                """);
        }

        /// <summary>Kind: what a node of the tree is.</summary>
        private void NodeKinds()
        {
            Line("/// <summary>What a node is: a production of the grammar, or a line that failed to parse.</summary>");
            Line("public enum Kind");
            Open();
            Line("/// <summary>A line that failed to parse; its tokens are its children.</summary>");
            Line("Error,");
            Line("/// <summary>A line that parses as another line of the grammar, which is its child, but doesn't belong where it stands.</summary>");
            Line("Misplaced,");
            // A parser whose build failed has no views, and can have a production with a name above.
            foreach (var production in _productions.Where(p => p is not ("Error" or "Misplaced")))
            {
                if (_views?.LevelOf(production) is { } levels)
                {
                    Line(levels.Aliases.Contains(production)
                        ? "/// <summary>A level that only reads the next, so it makes no node.</summary>"
                        : "/// <summary>A level of precedence. It makes a node only where it reads more than the next level.</summary>");
                }

                Line($"{Id(production)},");
            }

            Close();
            Line();
        }

        /// <summary>
        /// The places a syntax error can be about, the key that names what it expected there, and
        /// the two partial methods that word a syntax error.
        /// </summary>
        private void Expectations()
        {
            // A public parser of an internal lexer is an error, which this keeps from being two.
            var access = _target.Accessibility == "public" && _target.PreviousAccessibility != "public" ? "internal" : "public";
            Line("/// <summary>A place in the grammar where the parser can report what it expected.</summary>");
            Line("public enum Position");
            Open();
            var first = true;
            foreach (var (name, summary) in _positions.Members)
            {
                if (!first)
                {
                    Line();
                }

                first = false;
                Line($"/// <summary>{Escape(summary)}</summary>");
                Line($"{name},");
            }

            Close();
            Line();
            Lines($$"""
                /// <summary>
                /// What a syntax error expected: a place in the grammar, a production, or a kind of
                /// token. <see cref="ExpectedLabel"/> words it.
                /// </summary>
                {{access}} union Expectation(Position, Kind, {{TokenKind}});

                /// <summary>
                /// The words a syntax error uses for what it expected at <paramref name="at"/>, or null
                /// to keep the generator's wording. The parser asks with the most specific key first: the
                /// place, then the production or the kind of token expected there.
                /// </summary>
                private static partial string? ExpectedLabel(Expectation at);

                /// <summary>
                /// The words a syntax error uses for the token it found, or null to keep the generator's
                /// wording.
                /// </summary>
                private static partial string? FoundLabel({{Token}} token);

                """);
        }

        // ------------------------------------------------------------ typed views

        /// <summary>
        /// The class's own name, written in full before the types a view names: a view's members,
        /// such as a Kind property, then can't hide them.
        /// </summary>
        private string Q => "global::" + (_target.Namespace != null ? _target.Namespace + "." : "") + _target.ClassName + ".";

        /// <summary>A typed token per terminal, and a view per production, with the enums and unions its shape gives it.</summary>
        private void Views()
        {
            foreach (var terminal in _views.Tokens)
            {
                TypedToken(terminal);
            }

            foreach (var production in _productions)
            {
                var text = Escape(GrammarAnalysis.Render(_file.Productions[production]));
                switch (_views.Shapes[production])
                {
                    case KeywordShape keywords:
                        KeywordView(production, keywords, text);
                        break;
                    case CaseShape cases:
                        CaseView(production, cases, text);
                        break;
                    case FieldShape fields:
                        FieldView(production, fields, $"A {production} node: <c>{text}</c>", from: true, RemarksOf(production, optionViews: false));
                        break;
                    case TopShape top:
                        OperatorViews(top.Levels, text);
                        break;
                    case LevelShape:
                        // The view of the top's operations is its view.
                        break;
                }
            }

            SyntaxUnion();
        }

        private void TypedToken(string terminal)
        {
            var type = MiniDsl.Views.TokenType(terminal);
            Lines($$"""
                /// <summary>
                /// A token read as {{terminal}}. The class is partial, so that a language can add to it,
                /// such as the value its text stands for.
                /// </summary>
                """);
            Remarks(CommentOf(terminal));
            Lines($$"""
                public sealed partial class {{type}}
                {
                    /// <summary>A view of <paramref name="leaf"/>, a token read as {{terminal}}.</summary>
                    public {{type}}(Leaf leaf) => Leaf = leaf;

                    /// <summary>The leaf in the tree that holds the token.</summary>
                    public Leaf Leaf { get; }

                    /// <summary>The token.</summary>
                    public {{Token}} Token => Leaf.Token;

                    /// <summary>The token's text.</summary>
                    public string Text => Leaf.Token.Text;

                    /// <summary>Where the token is in the input.</summary>
                    public {{Shared}}.Span Span => Leaf.Token.Span;

                    public override string ToString() => Text;
                }

                """);
        }

        /// <summary>The comment after a production in the grammar, or null.</summary>
        private string? CommentOf(string production) =>
            _file.Comments != null && _file.Comments.TryGetValue(production, out var comment) ? comment : null;

        /// <summary>
        /// The production's comment, then the comments of its options that have no view of their
        /// own, each after the option.
        /// </summary>
        private string? RemarksOf(string production, bool optionViews)
        {
            var parts = new List<string>();
            if (CommentOf(production) is { } comment)
            {
                parts.Add(comment);
            }

            if (_file.Productions[production].Value is Alternatives { Comments.IsDefault: false } alternatives)
            {
                for (var i = 0; i < alternatives.Options.Length; i++)
                {
                    var hasView = optionViews && alternatives.Options[i].Value is not Reference;
                    if (alternatives.Comments[i] is { } note && !hasView)
                    {
                        parts.Add(GrammarAnalysis.Render(alternatives.Options[i]) + ": " + note);
                    }
                }
            }

            return parts.Count > 0 ? string.Join("\n\n", parts) : null;
        }

        /// <summary>The comment of the option of <paramref name="production"/> whose text is <paramref name="text"/>, or null.</summary>
        private string? OptionComment(string production, string text) =>
            _file.Productions[production].Value is Alternatives { Comments.IsDefault: false } alternatives
                ? alternatives.Options.Select((o, i) => (o, i)).Where(x => GrammarAnalysis.Render(x.o) == text).Select(x => alternatives.Comments[x.i]).FirstOrDefault()
                : null;

        /// <summary>A comment from the grammar, as the remarks of the member that follows.</summary>
        private void Remarks(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            Line("/// <remarks>");
            foreach (var line in text!.Split('\n'))
            {
                Line(("/// " + Escape(line)).TrimEnd());
            }

            Line("/// </remarks>");
        }

        /// <summary>The start of a view class: its node, and a From for a production's own view.</summary>
        private void ViewHeader(string type, string production, string summary, string? kind, string? remarks)
        {
            Line($"/// <summary>{summary}</summary>");
            Remarks(remarks);
            Line($"public sealed partial class {type}");
            Open();
            Line($"/// <summary>A view of <paramref name=\"node\"/>, a {production} node.</summary>");
            Line($"public {type}({Q}Node node) => Node = node;");
            Line();
            Line("/// <summary>The node the view reads.</summary>");
            Line($"public {Q}Node Node {{ get; }}");
            if (kind != null)
            {
                Line();
                Line($"/// <summary>The view of <paramref name=\"element\"/> when it is a {kind} node; otherwise null.</summary>");
                Line($"public static {type}? From({Q}Element? element) => element is {Q}Node {{ Kind: {Q}Kind.{Id(kind)} }} node ? new {type}(node) : null;");
            }
        }

        /// <summary>What the docs call the literals of a choice: keywords, or literals when one is punctuation.</summary>
        private static string Noun(ImmutableArray<Keyword> choice) =>
            choice.All(keyword => keyword.Words.All(IsKeyword)) ? "keyword" : "literal";

        /// <summary>A choice of literals: the view's Value, and the enum.</summary>
        private void KeywordView(string production, KeywordShape shape, string text)
        {
            var type = Q + shape.Enum;
            var noun = Noun(shape.Keywords);
            ViewHeader(production + "Syntax", production, $"A {production} node: <c>{text}</c>", production, CommentOf(production));
            Line();
            Line($"/// <summary>The {noun} the node holds.</summary>");
            Line($"public {type} Value => Read(Node);");
            Line();
            Line($"/// <summary>The {noun} a {production} node holds.</summary>");
            Line($"public static {type} Read({Q}Node node)");
            Open();
            Line("switch (node.Words())");
            Open();
            foreach (var keyword in shape.Keywords)
            {
                Line($"case {Quote(string.Join(" ", keyword.Words))}: return {type}.{keyword.Name};");
            }

            Line($"default: throw new global::System.InvalidOperationException({Quote($"A {production} node holds no {noun} of {production}: ")} + node.Words());");
            Close();
            Close();
            Close();
            Line();
            Line($"/// <summary>The {noun}s of {production}: <c>{text}</c></summary>");
            Line($"public enum {shape.Enum}");
            Open();
            foreach (var keyword in shape.Keywords)
            {
                Line($"/// <summary><c>{Escape(Words(keyword))}</c></summary>");
                Remarks(OptionComment(production, Words(keyword)));
                Line($"{keyword.Name},");
            }

            Close();
            Line();
        }

        /// <summary>A choice of named options: the view's Choice, the union, and a view per option that has its own.</summary>
        private void CaseView(string production, CaseShape shape, string text)
        {
            ViewHeader(production + "Syntax", production, $"A {production} node: <c>{text}</c>", production, RemarksOf(production, optionViews: true));
            Line();
            Line("/// <summary>The option this node holds. Null when the parser put an Error or Misplaced node in its place.</summary>");
            Line($"public {Q}{shape.Union}? Choice");
            Open();
            Line("get");
            Open();

            // A node of an option starts with the option's tokens and nodes; the longest test goes first.
            foreach (var option in shape.Cases.OrderByDescending(c => c.Test.Length))
            {
                var test = string.Join(" && ", option.Test.Select((t, i) =>
                    t.StartsWith("'", StringComparison.Ordinal) || IsTerminal(t) ? $"Node.HasLeaf({i}, {Quote(t)})"
                    : _views.LevelOf(t) is { } levels ? $"{Q}{levels.Union}.IsOperand(Node, {i})"
                    : $"Node.HasNode({i}, {Q}Kind.{Id(t)})"));
                var value = option.View is { } view ? $"new {Q}{view.Type}(Node)"
                    : IsTerminal(option.Target!) ? $"new {Q}{MiniDsl.Views.TokenType(option.Target!)}(({Q}Leaf)Node.Children[0])"
                    : _views.LevelOf(option.Target!) is { } level ? $"{Q}{level.Union}.From(({Q}Node)Node.Children[0])!.Value"
                    : _views.Shapes[option.Target!] is KeywordShape ? $"{Q}{option.Target}Syntax.Read(({Q}Node)Node.Children[0])"
                    : $"new {Q}{option.Target}Syntax(({Q}Node)Node.Children[0])";
                Line($"if ({(test.Length == 0 ? "true" : test)})");
                Open();
                Line($"return new {Q}{shape.Union}({value});");
                Close();
                Line();
            }

            Line("return null;");
            Close();
            Close();
            Close();
            Line();
            Line($"/// <summary>The option a {production} node holds: <c>{text}</c></summary>");
            Line($"public union {shape.Union}({string.Join(", ", shape.Cases.Select(c => c.View?.Type ?? _views.FieldType(c.Target!)))});");
            Line();
            foreach (var option in shape.Cases.Where(c => c.View != null))
            {
                FieldView(production, option.View!, $"A {production} node of the option <c>{Escape(option.Text)}</c>.", from: false, OptionComment(production, option.Text));
            }
        }

        /// <summary>A view with a property per field, a Kind, and a bool per optional keyword.</summary>
        private void FieldView(string production, FieldShape shape, string summary, bool from, string? remarks)
        {
            ViewHeader(shape.Type, production, summary, from ? production : null, remarks);
            foreach (var field in shape.Fields)
            {
                Line();
                FieldSummary(production, shape, field);
                FieldProperty(field);
            }

            if (shape.Kind is { } kind)
            {
                Line();
                Line($"/// <summary>The {Noun(kind.Keywords)} of the choice in the node.</summary>");
                Line($"public {Q}{kind.Enum}? Kind =>");
                _indent++;

                // The longest first, so that 'site' 'type' isn't read as 'site'.
                foreach (var keyword in kind.Keywords.OrderByDescending(k => k.Words.Length))
                {
                    Line($"Node.HasRun({string.Join(", ", keyword.Words.Select(w => Quote($"'{w}'")))}) ? {Q}{kind.Enum}.{keyword.Name} :");
                }

                Line("null;");
                _indent--;
            }

            foreach (var flag in shape.Flags)
            {
                Line();
                Line($"/// <summary>Whether the node holds {Escape(flag.Terminal)}.</summary>");
                Line($"public bool {Id(flag.Name)} => Node.HasRun({Quote(flag.Terminal)});");
            }

            if (shape.Lines is { } lines)
            {
                Line();
                Line($"/// <summary>The node's lines in order: {LineNames(lines)}, and the Error and Misplaced nodes the parser put in place of a line.</summary>");
                Line($"public global::System.Collections.Generic.IReadOnlyList<{Q}{lines.Union}> {MiniDsl.Views.LinesProperty} => {Q}{lines.Union}.Read(Node);");
            }

            Close();
            Line();
            if (shape.Lines is { } list)
            {
                LineUnion(production, list);
            }

            if (shape.Kind is { } group)
            {
                Line($"/// <summary>The {Noun(group.Keywords)}s of the choice in a {production} node: <c>{Escape(string.Join(" | ", group.Keywords.Select(Words)))}</c></summary>");
                Line($"public enum {group.Enum}");
                Open();
                foreach (var keyword in group.Keywords)
                {
                    Line($"/// <summary><c>{Escape(Words(keyword))}</c></summary>");
                    Line($"{keyword.Name},");
                }

                Close();
                Line();
            }
        }

        private static string LineNames(LineList lines) => string.Join(", ", lines.Targets);

        /// <summary>The union of a line of a production's node, and its Read, which lists a node's lines.</summary>
        private void LineUnion(string production, LineList lines)
        {
            var union = Q + lines.Union;
            var cases = lines.Targets.Select(t => Q + _views.FieldType(t)).Concat(new[] { Q + "ErrorSyntax", Q + "MisplacedSyntax" });
            Line($"/// <summary>A line of a {production} node: {LineNames(lines)}, or the Error or Misplaced node the parser put in its place.</summary>");
            Line($"public union {lines.Union}({string.Join(", ", cases)})");
            Open();
            Line($"/// <summary>The lines of a {production} node, in order.</summary>");
            Line($"public static global::System.Collections.Generic.IReadOnlyList<{union}> Read({Q}Node node)");
            Open();
            Line($"var lines = new global::System.Collections.Generic.List<{union}>();");
            Line($"foreach (var line in node.Lines({(lines.AtStart ? "true" : "false")}))");
            Open();
            Line("switch (line.Kind)");
            Open();
            foreach (var (kind, view) in lines.Targets
                .Select(t => (t, _views.Shapes[t] is KeywordShape ? $"{Q}{t}Syntax.Read(line)" : $"new {Q}{t}Syntax(line)"))
                .Concat(new[] { ("Error", $"new {Q}ErrorSyntax(line)"), ("Misplaced", $"new {Q}MisplacedSyntax(line)") }))
            {
                Line($"case {Q}Kind.{Id(kind)}:");
                _indent++;
                Line($"lines.Add(new {union}({view}));");
                Line("break;");
                _indent--;
            }

            Close();
            Close();
            Line();
            Line("return lines;");
            Close();
            Close();
            Line();
        }

        /// <summary>Where a field's production or terminal stands in the view's expression, each place marked with a <c>^</c>.</summary>
        private void FieldSummary(string production, FieldShape shape, Field field)
        {
            var items = new HashSet<object>(Descendants(shape.Node).Where(n => n.Value is Reference r && r.Name == field.Target).Select(n => n.Value!), GrammarAnalysis.ReferenceComparer.Instance);
            var quote = Escape(Positions.Quote(production, _file.Productions[production], n => n.Value is { } value && items.Contains(value)));
            Line(field.Many
                ? $"/// <summary>Each {field.Target} at a ^ in <c>{quote}</c>, in order.</summary>"
                : $"/// <summary>The {field.Target} at the ^ in <c>{quote}</c>. Null when {(Requires(shape.Node, field.Target) ? "" : "the text leaves it out, or ")}the parser stopped before it.</summary>");
        }

        /// <summary>Whether every text <paramref name="node"/> reads has a <paramref name="target"/> in it.</summary>
        private static bool Requires(GrammarNode node, string target) => node.Value switch
        {
            Reference r => r.Name == target,
            Sequence s => s.Items.Any(i => Requires(i, target)),
            Alternatives a => a.Options.All(o => Requires(o, target)),
            Repeat { AtLeastOnce: true } r => Requires(r.Item, target),
            _ => false,
        };

        private static IEnumerable<GrammarNode> Descendants(GrammarNode node) =>
            new[] { node }.Concat(node.Children.SelectMany(Descendants));

        /// <summary>
        /// The property for a production or terminal the view reads: a token, an enum or a view,
        /// or a list of them. A single one is null when the node lacks it, which the parser
        /// leaves so only in a node it recovered.
        /// </summary>
        private void FieldProperty(Field field)
        {
            var type = Q + _views.FieldType(field.Target);
            if (field.Place is { } place)
            {
                OperandProperty(field, place);
                return;
            }

            if (IsTerminal(field.Target))
            {
                Line(field.Many
                    ? $"public {ReadOnlyList}<{type}> {Id(field.Name)} => {Linq}.ToList({Linq}.Select(Node.FindAll({Quote(field.Target)}), leaf => new {type}(leaf)));"
                    : $"public {type}? {Id(field.Name)} => Node.Find({Quote(field.Target)}) is {{ }} leaf ? new {type}(leaf) : null;");
                return;
            }

            var make = _views.Shapes[field.Target] is KeywordShape ? $"{Q}{field.Target}Syntax.Read(n)" : $"new {type}(n)";
            Line(field.Many
                ? $"public {ReadOnlyList}<{type}> {Id(field.Name)} => {Linq}.ToList({Linq}.Select(Node.Nodes({Q}Kind.{Id(field.Target)}), n => {make}));"
                : $"public {type}? {Id(field.Name)} => Node.First({Q}Kind.{Id(field.Target)}) is {{ }} n ? {make} : null;");
        }

        private static string Words(Keyword keyword) => string.Join(" ", keyword.Words.Select(w => $"'{w}'"));

        /// <summary>The class of the view of a node of <paramref name="kind"/>; null for a kind no node has.</summary>
        private string? ViewOf(string kind) => kind is "Error" or "Misplaced" ? kind + "Syntax" : _views.ViewType(kind);

        /// <summary>
        /// Views of the Error and Misplaced nodes the parser makes, and a union
        /// of every view, so that a switch over any node can cover every kind.
        /// </summary>
        private void SyntaxUnion()
        {
            var views = new[] { "Error", "Misplaced" }.Concat(_productions).Select(p => (Kind: p, View: ViewOf(p))).Where(v => v.View != null).ToList();
            Lines($$"""
                /// <summary>
                /// An Error node: where the parser stopped reading a line, with the tokens it skipped.
                /// It stands in place of the line, or at the end of the nodes the line had read.
                /// </summary>
                public sealed class ErrorSyntax
                {
                    /// <summary>A view of <paramref name="node"/>, an Error node.</summary>
                    public ErrorSyntax(Node node) => Node = node;

                    /// <summary>The node the view reads.</summary>
                    public Node Node { get; }

                    /// <summary>The view of <paramref name="element"/> when it is an Error node; otherwise null.</summary>
                    public static ErrorSyntax? From(Element? element) => element is Node { Kind: Kind.Error } node ? new ErrorSyntax(node) : null;

                    /// <summary>The tokens the parser skipped.</summary>
                    public global::System.Collections.Generic.IEnumerable<Leaf> Tokens => global::System.Linq.Enumerable.OfType<Leaf>(Node.Children);
                }

                /// <summary>A Misplaced node: a line that reads as another line of the grammar, which doesn't belong where it stands.</summary>
                public sealed class MisplacedSyntax
                {
                    /// <summary>A view of <paramref name="node"/>, a Misplaced node.</summary>
                    public MisplacedSyntax(Node node) => Node = node;

                    /// <summary>The node the view reads.</summary>
                    public Node Node { get; }

                    /// <summary>The view of <paramref name="element"/> when it is a Misplaced node; otherwise null.</summary>
                    public static MisplacedSyntax? From(Element? element) => element is Node { Kind: Kind.Misplaced } node ? new MisplacedSyntax(node) : null;

                    /// <summary>The line, read as the line of the grammar it is.</summary>
                    public Syntax Line => Syntax.From(global::System.Linq.Enumerable.First(global::System.Linq.Enumerable.OfType<Node>(Node.Children)));
                }

                /// <summary>The view of any node: one per production, and Error and Misplaced.</summary>
                public union Syntax({{string.Join(", ", views.Select(v => v.View).Distinct())}})
                {
                    /// <summary>The view of <paramref name="node"/>, by its kind.</summary>
                    public static Syntax From(Node node)
                    {
                        switch (node.Kind)
                        {
                """);
            _indent += 3;
            foreach (var (kind, view) in views)
            {
                Line($"case Kind.{Id(kind)}: return new Syntax(new {view}(node));");
            }

            Line("default: throw new global::System.ArgumentOutOfRangeException(nameof(node), node.Kind, null);");
            _indent--;
            Line("}");
            _indent--;
            Line("}");
            _indent--;
            Line("}");
            Line();
        }

        // ------------------------------------------------------------ processing

        /// <summary>
        /// What [GeneratedCompiler] adds with Binds: the Process hook, a switch over the views, the
        /// Prepare hook with Context, the Binding that calls Process once for each node, and
        /// Compile&lt;T&gt;.
        /// </summary>
        private void Processing(string binds)
        {
            var root = RootType;
            var node = Parser + ".Node";
            var kind = Parser + ".Kind";
            var context = _target.Context;
            var input = _target.Input;
            var inputParameter = input == null ? "" : $", {input} input";
            var inputArgument = input == null ? "" : ", input";
            var contextMember = context == null ? "" : $$"""

                    /// <summary>What <see cref="Prepare"/> built from the tree, before anything bound.</summary>
                    internal {{context}} Context { get; }
                """;
            var contextParameter = context == null ? "" : $"{context} context";
            var contextAssign = context == null ? "" : " => Context = context;";
            var constructor = context == null ? "private Binding() { }" : $"private Binding({contextParameter}){contextAssign}";
            var prepare = context == null ? "" : $$"""
                /// <summary>
                /// What every node's processor can read, built once from <paramref name="root"/> before
                /// anything binds, such as the names the text declares; <see cref="Binding.Context"/>
                /// gives it. Build it from the syntax alone: nothing has bound yet.
                /// </summary>
                private static partial {{context}} Prepare({{root}} root{{inputParameter}});


                """;
            var firstArgument = _starts.Length > 1 ? $", {Parser}.Start.{Id(_start)}" : "";
            // With [GeneratedCompilerRoot]s, a root picks the production and the result type, so the
            // overloads where they are apart are private.
            var hasRoots = _target.RootsList.Length > 0;
            var access = hasRoots ? "private" : "public";
            var boundStarts = _starts.Length == 1 ? "" : $$"""


                /// <summary>What <see cref="Compile{T}(string{{(input == null ? "" : ", " + Escape(input).Replace("<", "{").Replace(">", "}"))}}, bool)"/> gives, with the text read as <paramref name="start"/>.</summary>
                {{access}} static Compilation<T> Compile<T>(string text, {{Parser}}.Start start{{inputParameter}}, bool sweep)
                    where T : notnull
                {
                    var references = new global::System.Collections.Generic.List<Reference>();
                    return Compile<T>(text, start, (root, problems) => Binding.Run<T>(root{{inputArgument}}, sweep, problems, references).TryGet(out var value) ? value : default, references);
                }

                /// <summary>
                /// What <see cref="Compile{T}(string, {{Parser}}.Start{{(input == null ? "" : ", " + Escape(input).Replace("<", "{").Replace(">", "}"))}}, bool)"/> gives for the start
                /// whose ending <paramref name="fileName"/> has. A name with none of their endings is
                /// one problem, at the start of the text, and nothing else is read.
                /// </summary>
                {{access}} static Compilation<T> Compile<T>(string text, string fileName{{inputParameter}}, bool sweep)
                    where T : notnull =>
                    {{Parser}}.StartOf(fileName) is { } start ? Compile<T>(text, start{{inputArgument}}, sweep) : Rejected<T>(fileName);
                """;
            var rootMembers = hasRoots ? RootMembers(inputParameter, inputArgument) : "";
            var inputDoc = input == null ? "" : "/// <param name=\"input\">What <see cref=\"Prepare\"/> builds the context with, from outside the text.</param>\n";
            var prepared = context == null ? "" : $"Prepare(root{inputArgument})";
            var unitCases = string.Join("\n", Units.Select(u => $"            case {kind}.{Id(u)}: return new BindingUnit(new {Parser}.{ViewOf(u)}(node));"));
            var isUnit = _sweep == null ? "true" : KindTest(kind, _sweep.Units, misplaced: false);
            var holdsUnits = _sweep == null ? "true" : KindTest(kind, _sweep.Holders, _sweep.MisplacedHolds);
            var nested = _sweep == null
                ? " Without BindingUnits every node is a unit, so a node its parent binds, such as an expression inside a statement, gives Absent, and its parent binds it directly, with its problems."
                : " The nodes inside a unit bind in its Process, directly, with their problems.";
            Lines($$"""
                /// <summary>
                /// The binding of <paramref name="unit"/>, as a switch over its cases, with the
                /// problems it finds. Binding calls it once for each unit it binds: the first time
                /// something reads the unit with <see cref="Binding.Read{T}(BindingUnit)"/>, or in the sweep.{{nested}}
                /// </summary>
                private static partial {{_target.FullName}}.Bound<{{binds}}> Process(BindingUnit unit, Binding binding);

                {{prepare}}/// <summary>
                /// One binding of a tree with <see cref="Process"/>. A node binds the first time
                /// something reads it, starting from the root; reading a node that is binding is a
                /// cycle. Each node's problems are its own: a node that reads another gets its value,
                /// and whether it is wrong, but not its problems, so each problem is reported once.
                /// </summary>
                public sealed class Binding
                {
                    private readonly {{_target.FullName}}.Sections _units = new {{_target.FullName}}.Sections();

                    private readonly global::System.Collections.Generic.Dictionary<{{node}}, {{_target.FullName}}.Section<{{binds}}>> _byNode =
                        new global::System.Collections.Generic.Dictionary<{{node}}, {{_target.FullName}}.Section<{{binds}}>>();

                    /// <summary>The nodes in the order they were first read, which is the order their problems are reported in: a node's before those of the nodes it reads.</summary>
                    private readonly global::System.Collections.Generic.List<{{node}}> _read = new global::System.Collections.Generic.List<{{node}}>();

                    private readonly global::System.Collections.Generic.List<Reference> _references = new global::System.Collections.Generic.List<Reference>();

                    {{constructor}}
                {{contextMember}}
                    /// <summary>The units being bound, outermost first: the path of a cycle.</summary>
                    public global::System.Collections.Generic.IReadOnlyList<BindingUnit> Evaluating => _units.Evaluating;

                    /// <summary>The units bound so far, in the order they finished: each after the units it read, outside a cycle.</summary>
                    public global::System.Collections.Generic.IReadOnlyList<BindingUnit> Evaluated => _units.Evaluated;

                    /// <summary>
                    /// Binds the tree under <paramref name="root"/>: the root, and what it reads; with
                    /// <paramref name="sweep"/>, every other node that binds on its own too, in tree
                    /// order. Gives the root's binding as <typeparamref name="T"/>, and reports the
                    /// problems of every node that bound in <paramref name="problems"/>, and the places
                    /// the text named a node in <paramref name="references"/>.
                    /// </summary>
                    internal static {{_target.FullName}}.Bound<T> Run<T>({{root}} root{{inputParameter}}, bool sweep, {{ProblemSink}} problems, global::System.Collections.Generic.List<Reference> references)
                        where T : notnull
                    {
                        var binding = new Binding({{prepared}});
                        var bound = binding.Read<T>(root);
                        if (sweep)
                        {
                            binding.Sweep(root.Node);
                        }

                        foreach (var node in binding._read)
                        {
                            foreach (var problem in binding._byNode[node].Value.Problems)
                            {
                                problems.{{ReportProblem}}(problem);
                            }
                        }

                        references.AddRange(binding._references);
                        return bound;
                    }

                    /// <summary>
                    /// Reads <paramref name="node"/> if it is a unit, then looks inside it if it can
                    /// hold one, so the units bind in tree order.
                    /// </summary>
                    private void Sweep({{node}} node)
                    {
                        if (IsUnit(node.Kind))
                        {
                            Read<{{binds}}>(Unit(node));
                        }

                        if (HoldsUnits(node.Kind))
                        {
                            for (var i = 0; i < node.Children.Count; i++)
                            {
                                if (node.Children[i] is {{node}} child)
                                {
                                    Sweep(child);
                                }
                            }
                        }
                    }

                    /// <summary>Whether a node of <paramref name="kind"/> is a unit, so the sweep reads it.</summary>
                    private static bool IsUnit({{kind}} kind) => {{isUnit}};

                    /// <summary>Whether a node of <paramref name="kind"/> can hold a unit, so the sweep looks inside it.</summary>
                    private static bool HoldsUnits({{kind}} kind) => {{holdsUnits}};

                    /// <summary>Whether <paramref name="unit"/> is binding, so reading it now would be a cycle; <see cref="Evaluating"/> gives the path.</summary>
                    public bool IsEvaluating(BindingUnit unit) => _byNode.TryGetValue(unit.Node, out var section) && section.IsEvaluating;

                    /// <summary>
                    /// The binding of <paramref name="unit"/>: <see cref="Process"/> binds it now, or it
                    /// gives the result again. It has the unit's value and whether it is wrong, but not
                    /// its problems, which are the unit's to report. <typeparamref name="T"/> is the case
                    /// the unit binds to, or a union that holds it. Reading a unit that is binding
                    /// throws: where the language allows a cycle, check <see cref="IsEvaluating"/> first.
                    /// </summary>
                    public {{_target.FullName}}.Bound<T> Read<T>(BindingUnit unit)
                        where T : notnull
                    {
                        var node = unit.Node;
                        if (!_byNode.TryGetValue(node, out var section))
                        {
                            section = _units.Add(unit, () => Process(unit, this));
                            _byNode.Add(node, section);
                            _read.Add(node);
                        }

                        return section.Value.WithoutProblems().Select(As<T>);
                    }

                    /// <summary>
                    /// Reads <paramref name="unit"/> as <see cref="Read{T}(BindingUnit)"/> does, for a name in the
                    /// text at <paramref name="reference"/> that refers to it, such as a variable's use
                    /// and its declaration. <see cref="Compilation{TResult}.References"/> keeps the pair,
                    /// so an editor can go from the name to the unit, and find the names of a unit.
                    /// </summary>
                    public {{_target.FullName}}.Bound<T> Read<T>(BindingUnit unit, {{Shared}}.Span reference)
                        where T : notnull
                    {
                        _references.Add(new Reference(reference, unit));
                        return Read<T>(unit);
                    }

                    /// <summary>The unit of <paramref name="node"/>, a node of a unit's kind, for the sweep.</summary>
                    private static BindingUnit Unit({{node}} node)
                    {
                        switch (node.Kind)
                        {
                {{unitCases}}
                            default: throw new global::System.ArgumentOutOfRangeException(nameof(node), node.Kind, null);
                        }
                    }

                    /// <summary>The value as <typeparamref name="T"/>, looking inside unions.</summary>
                    private static T As<T>({{binds}} bound)
                    {
                        object? value = bound;
                        while (value is not T)
                        {
                            value = value is global::System.Runtime.CompilerServices.IUnion union
                                ? union.Value
                                : throw new global::System.InvalidOperationException($"The node bound to {bound}, which isn't a {typeof(T).Name}");
                        }

                        return (T)value;
                    }
                }

                /// <summary>
                /// Lexes and parses <paramref name="text"/>, then binds the tree with
                /// <see cref="Process"/>, from the root. The result is what the root binds to, as
                /// <typeparamref name="T"/>.
                /// </summary>
                {{inputDoc}}/// <param name="sweep">
                /// Whether to bind every node that binds on its own, so every node's problems are
                /// reported, as an editor does. Without it, a node binds only when the root reads it,
                /// directly or through others, so a part nothing uses isn't checked.
                /// </param>
                {{access}} static Compilation<T> Compile<T>(string text{{inputParameter}}, bool sweep)
                    where T : notnull
                {
                    var references = new global::System.Collections.Generic.List<Reference>();
                    return Compile<T>(text{{firstArgument}}, (root, problems) => Binding.Run<T>(root{{inputArgument}}, sweep, problems, references).TryGet(out var value) ? value : default, references);
                }{{boundStarts}}{{rootMembers}}

                """);
        }

        /// <summary>
        /// With [GeneratedCompilerRoot]s: Root&lt;T&gt;, a type for each root and Roots, which holds one of
        /// each, and Compile&lt;T&gt; for a root. With more than one start also AnyRoot, the union of the
        /// results, RootFor a file name, and Compile for any root and for a file name.
        /// </summary>
        private string RootMembers(string inputParameter, string inputArgument)
        {
            var roots = _target.RootsList;
            var many = _starts.Length > 1;
            var startMember = many ? $$"""

                        internal {{Parser}}.Start Start { get; }
                """ : "";
            var baseConstructor = many ? $"private protected Root({Parser}.Start start) => Start = start;" : "private protected Root() { }";
            var types = string.Join("\n", roots.Select(r => $$"""

                    /// <summary>The root {{Escape(r.Production)}}, which binds to a <see cref="{{Escape(r.Result).Replace("<", "{").Replace(">", "}")}}"/>. <see cref="Roots.{{Id(r.Production)}}"/> is the one there is.</summary>
                    public sealed class {{Id(r.Production)}}Root : Root<{{r.Result}}>
                    {
                        internal {{Id(r.Production)}}Root()
                            : base({{(many ? $"{Parser}.Start.{Id(r.Production)}" : "")}})
                        {
                        }
                    }
                """));
            var instances = string.Join("\n", roots.Select(r => $"""
                        /// <summary>A whole input that is {Escape(r.Production)}.</summary>
                        public static readonly {Id(r.Production)}Root {Id(r.Production)} = new {Id(r.Production)}Root();
                """));
            var compile = many
                ? $"Compile<T>(text, root.Start{inputArgument}, sweep)"
                : $"Compile<T>(text{inputArgument}, sweep)";
            var text = $$"""


                /// <summary>A production a whole input can be, whose compile gives a <typeparamref name="T"/>. <see cref="Roots"/> holds every one.</summary>
                public abstract class Root<T>
                    where T : notnull
                {
                    {{baseConstructor}}
                {{startMember}}
                }
                {{types}}

                /// <summary>Every root, by its production, as [GeneratedCompilerRoot] names them.</summary>
                public static class Roots
                {
                {{instances}}
                }

                /// <summary>
                /// Lexes and parses <paramref name="text"/> as <paramref name="root"/>, then binds the
                /// tree with <see cref="Process"/>, from the root. The result is what the root binds to.
                /// </summary>
                /// <param name="sweep">Whether to bind every node that binds on its own, so every node's problems are reported, as an editor does.</param>
                public static Compilation<T> Compile<T>(string text, Root<T> root{{inputParameter}}, bool sweep = false)
                    where T : notnull =>
                    {{compile}};
                """;
            if (!many)
            {
                return text;
            }

            var results = roots.Select(r => r.Result).Distinct(StringComparer.Ordinal).ToList();
            var resultName = (_target.ClassName.EndsWith("Compiler", StringComparison.Ordinal) ? _target.ClassName.Substring(0, _target.ClassName.Length - "Compiler".Length) : _target.ClassName) + "Result";
            var resultType = results.Count == 1 ? results[0] : resultName;
            var resultUnion = results.Count == 1 ? "" : $$"""

                /// <summary>What a compile of any root gives: one of the roots' results.</summary>
                public union {{resultName}}({{string.Join(", ", results)}});

                """;
            var rootCases = string.Join("\n", roots.Select((r, i) => $"    {Id(r.Production)}Root root{i} => Widen(Compile<{r.Result}>(text, root{i}{inputArgument}, sweep), value => ({resultType})value),"));
            var fileCases = string.Join("\n", roots.Select(r => $"    {Parser}.Start.{Id(r.Production)} => (AnyRoot)Roots.{Id(r.Production)},"));
            return text + $$"""

                /// <summary>Any root: what a file name picks, by <see cref="RootFor"/>.</summary>
                public union AnyRoot({{string.Join(", ", roots.Select(r => Id(r.Production) + "Root"))}});
                {{resultUnion}}
                /// <summary>The root of a file named <paramref name="fileName"/>: the one whose Extension it ends with. Null when none does.</summary>
                public static AnyRoot? RootFor(string fileName) => {{Parser}}.StartOf(fileName) switch
                {
                {{fileCases}}
                    _ => (AnyRoot?)null,
                };

                /// <summary>What <see cref="Compile{T}(string, Root{T}{{(inputParameter.Length == 0 ? "" : ", " + Escape(_target.Input!).Replace("<", "{").Replace(">", "}"))}}, bool)"/> gives for any root.</summary>
                public static Compilation<{{resultType}}> CompileAny(string text, AnyRoot root{{inputParameter}}, bool sweep) => root switch
                {
                {{rootCases}}
                    _ => throw new global::System.ArgumentException("A default AnyRoot is no root", nameof(root)),
                };

                /// <summary>
                /// What <see cref="CompileAny(string, AnyRoot{{(inputParameter.Length == 0 ? "" : ", " + Escape(_target.Input!).Replace("<", "{").Replace(">", "}"))}}, bool)"/> gives for the root whose
                /// Extension <paramref name="fileName"/> ends with. A name with none of their endings is
                /// one problem, at the start of the text, and nothing else is read.
                /// </summary>
                public static Compilation<{{resultType}}> Compile(string text, string fileName{{inputParameter}}, bool sweep) =>
                    RootFor(fileName) is var found && found.HasValue ? CompileAny(text, found.GetValueOrDefault(){{inputArgument}}, sweep) : Rejected<{{resultType}}>(fileName);

                /// <summary>A compile of one root as a compile of any.</summary>
                private static Compilation<{{resultType}}> Widen<T>(Compilation<T> compilation, global::System.Func<T, {{resultType}}> widen)
                    where T : notnull =>
                    new Compilation<{{resultType}}>(compilation.Syntax, compilation.Value is { } value ? widen(value) : default, compilation.Problems, compilation.References);
                """;
        }

        /// <summary>A test that a kind is one of <paramref name="productions"/>, or Misplaced: false when there are none.</summary>
        private static string KindTest(string kind, ImmutableArray<string> productions, bool misplaced)
        {
            var kinds = productions.Select(Id).Concat(misplaced ? new[] { "Misplaced" } : Array.Empty<string>()).Select(k => kind + "." + k).ToList();
            return kinds.Count == 0 ? "false" : "kind is " + string.Join(" or ", kinds);
        }

        // ------------------------------------------------------------ compiler

        /// <summary>The type of a compile's problems: the lexer's, or with Error the compiler's own.</summary>
        private string CompilerProblem => _target.Error == null ? Shared + ".Problem" : _target.FullName + ".Problem";

        /// <summary>What a compile collects its problems in: the lexer's Problems, or with Error a list of the compiler's own.</summary>
        private string ProblemSink => _target.Error == null ? Shared + ".Problems" : $"global::System.Collections.Generic.List<{CompilerProblem}>";

        /// <summary>The method of <see cref="ProblemSink"/> that adds a problem.</summary>
        private string ReportProblem => _target.Error == null ? "Report" : "Add";

        /// <summary>
        /// What [GeneratedCompiler] adds with Error: a Problem that holds one, and the hooks that give
        /// the one for a problem of the lexer or the parser.
        /// </summary>
        private void TypedProblem(string error)
        {
            Lines($$"""
                /// <summary>An error or warning in the text, from one stage of a compile, with the language's own <see cref="Error"/>.</summary>
                public sealed class Problem
                {
                    public Problem({{Shared}}.Stage stage, {{Shared}}.Span span, string message, {{error}} error, bool isError = true, string? code = null)
                    {
                        Stage = stage;
                        Span = span;
                        Message = message;
                        Error = error;
                        IsError = isError;
                        Code = code;
                    }

                    public {{Shared}}.Stage Stage { get; }

                    /// <summary>Where the problem is in the text.</summary>
                    public {{Shared}}.Span Span { get; }

                    public string Message { get; }

                    /// <summary>What is wrong, as the language's own type.</summary>
                    public {{error}} Error { get; }

                    /// <summary>Whether it is an error; false for a warning.</summary>
                    public bool IsError { get; }

                    /// <summary>The reporter's own code for the problem, for a tool that sorts problems by kind; null for none.</summary>
                    public string? Code { get; }

                    public override string ToString() => $"{Span}: {Message}";
                }

                /// <summary>The <see cref="Problem.Error"/> of <paramref name="problem"/>, which the lexer reported.</summary>
                private static partial {{error}} LexicalError({{Shared}}.Problem problem);

                /// <summary>
                /// The <see cref="Problem.Error"/> of <paramref name="error"/>, which the parser reported:
                /// its At is the place in the grammar where the parse failed.
                /// </summary>
                private static partial {{error}} SyntaxError({{Parser}}.Diagnostic error);

                """);
        }

        /// <summary>The type of a compile's root: the start's view, or with more than one start, BindingUnit, which holds any of them.</summary>
        private string RootType => _starts.Length > 1 ? "BindingUnit" : $"{Parser}.{_start}Syntax";

        /// <summary>
        /// With more than one start: Compile for a start and for a file name, the problem a file name
        /// with no start's ending gives, and RootOf, the root's view. Empty with one start.
        /// </summary>
        private string CompilerStartMembers(string root)
        {
            if (_starts.Length == 1)
            {
                return "";
            }

            var problem = _target.Error == null
                ? "problem"
                : $"new {CompilerProblem}(problem.Stage, problem.Span, problem.Message, LexicalError(problem), problem.IsError, problem.Code)";
            var cases = string.Join("\n", _starts.Select(s => $"        case {Parser}.Kind.{Id(s)}: return new BindingUnit(new {Parser}.{s}Syntax(node));"));
            return $$"""


                /// <summary>Lexes and parses <paramref name="text"/> as <paramref name="start"/>, with the tree as the result.</summary>
                public static Compilation<{{root}}> Compile(string text, {{Parser}}.Start start) => Compile<{{root}}>(text, start, (root, _) => root);

                /// <summary>
                /// Lexes and parses <paramref name="text"/> as the start whose ending
                /// <paramref name="fileName"/> has, with the tree as the result. A name with none of
                /// their endings is one problem, at the start of the text, and nothing else is read.
                /// </summary>
                public static Compilation<{{root}}> Compile(string text, string fileName) =>
                    {{Parser}}.StartOf(fileName) is { } start ? Compile(text, start) : Rejected<{{root}}>(fileName);

                /// <summary>
                /// What <see cref="{{Parser}}.ExpectedAt(string, int, {{Parser}}.Start)"/> gives for the
                /// start whose ending <paramref name="fileName"/> has; nothing for a name with none.
                /// </summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> ExpectedAt(string text, int offset, string fileName) =>
                    {{Parser}}.StartOf(fileName) is { } start ? {{Parser}}.ExpectedAt(text, offset, start) : global::System.Array.Empty<string>();

                /// <summary>A compile of a file whose name has no start's ending: an empty tree, and the problem that says so.</summary>
                private static Compilation<TResult> Rejected<TResult>(string fileName)
                {
                    var endings = {{Parser}}.Extensions;
                    var listed = endings.Count == 1 ? endings[0] : string.Join(", ", global::System.Linq.Enumerable.Take(endings, endings.Count - 1)) + " or " + endings[endings.Count - 1];
                    var problem = new {{Shared}}.Problem({{Shared}}.Stage.Lexical, new {{Shared}}.Span(0, 0), $"{(global::System.IO.Path.GetFileName(fileName))} isn't a file {{Parser.Substring(Parser.LastIndexOf('.') + 1)}} reads: its name must end in {listed}");
                    var empty = {{Parser}}.Parse(string.Empty, new {{Shared}}.Problems());
                    return new Compilation<TResult>(RootOf(empty.Root), default, new[] { {{problem}} });
                }

                /// <summary>The view of <paramref name="node"/>, the root of a whole input, as a BindingUnit.</summary>
                private static BindingUnit RootOf({{Parser}}.Node node)
                {
                    switch (node.Kind)
                    {
                {{cases}}
                        default: throw new global::System.ArgumentOutOfRangeException(nameof(node), node.Kind, null);
                    }
                }
                """;
        }

        /// <summary>
        /// What [GeneratedCompiler] writes: the Compilation it gives, Compile, and ExpectedAt from the
        /// parser, for an editor; with Binds, the binding too.
        /// </summary>
        private void Compiler()
        {
            var root = RootType;
            var startParameter = _starts.Length > 1 ? $", {Parser}.Start start" : "";
            var startArgument = _starts.Length > 1 ? ", start" : "";
            var firstArgument = _starts.Length > 1 ? $", {Parser}.Start.{Id(_start)}" : "";
            var rootOf = _starts.Length > 1 ? "RootOf(parse.Root)" : $"new {root}(parse.Root)";
            if (_target.Error is { } wrong)
            {
                TypedProblem(wrong);
            }

            var parse = _target.Error == null
                ? $$"""
                    var problems = new {{Shared}}.Problems { Stage = {{Shared}}.Stage.Lexical };
                    var parse = {{Parser}}.Parse(text, problems{{startArgument}});
                    foreach (var error in parse.Diagnostics)
                    {
                        problems.Report(new {{Shared}}.Problem({{Shared}}.Stage.Syntax, error.Span, error.Message));
                    }

                    var syntax = {{rootOf}};
                    problems.Stage = {{Shared}}.Stage.Semantic;
                """
                : $$"""
                    var lexical = new {{Shared}}.Problems { Stage = {{Shared}}.Stage.Lexical };
                    var parse = {{Parser}}.Parse(text, lexical{{startArgument}});
                    var problems = new {{ProblemSink}}();
                    foreach (var problem in lexical.Reported)
                    {
                        problems.Add(new {{CompilerProblem}}(problem.Stage, problem.Span, problem.Message, LexicalError(problem), problem.IsError, problem.Code));
                    }

                    foreach (var error in parse.Diagnostics)
                    {
                        problems.Add(new {{CompilerProblem}}({{Shared}}.Stage.Syntax, error.Span, error.Message, SyntaxError(error)));
                    }

                    var syntax = {{rootOf}};
                """;
            var reported = _target.Error == null ? "problems.Reported" : "problems";
            Lines($$"""
                /// <summary>A place in the text that names a unit: a name, and the unit that declares it.</summary>
                public sealed class Reference
                {
                    public Reference({{Shared}}.Span span, BindingUnit target)
                    {
                        Span = span;
                        Target = target;
                    }

                    /// <summary>Where the text names the unit.</summary>
                    public {{Shared}}.Span Span { get; }

                    /// <summary>The unit it names.</summary>
                    public BindingUnit Target { get; }

                    public override string ToString() => $"{Span} -> {Target.Node}";
                }

                /// <summary>What <see cref="Compile(string)"/> gives: the tree, what it bound to, and the problems.</summary>
                public sealed class Compilation<TResult>
                {
                    public Compilation({{root}} syntax, TResult? value, global::System.Collections.Generic.IReadOnlyList<{{CompilerProblem}}> problems, global::System.Collections.Generic.IReadOnlyList<Reference>? references = null)
                    {
                        Syntax = syntax;
                        Value = value;
                        Problems = problems;
                        References = references ?? global::System.Array.Empty<Reference>();
                    }

                    /// <summary>The places the text names a node, in the order binding read them: each read that gave a span.</summary>
                    public global::System.Collections.Generic.IReadOnlyList<Reference> References { get; }

                    /// <summary>The tree, always there, with Error and Misplaced nodes where the text is broken.</summary>
                    public {{root}} Syntax { get; }

                    /// <summary>What the tree bound to; null when there are errors.</summary>
                    public TResult? Value { get; }

                    /// <summary>In the order of their position. A line with an error from one stage has none from the stages after it.</summary>
                    public global::System.Collections.Generic.IReadOnlyList<{{CompilerProblem}}> Problems { get; }

                    public bool HasErrors => global::System.Linq.Enumerable.Any(Problems, p => p.IsError);
                }

                /// <summary>Lexes and parses <paramref name="text"/>, with the tree as the result.</summary>
                public static Compilation<{{root}}> Compile(string text) => Compile<{{root}}>(text{{firstArgument}}, (root, _) => root);{{CompilerStartMembers(root)}}

                /// <summary>
                /// The terminals the grammar lets stand at the first token of <paramref name="text"/>
                /// that starts at <paramref name="offset"/> or after it, layout aside, as the parser
                /// gives them: see <see cref="{{Parser}}.ExpectedAt(string, int)"/>.
                /// </summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> ExpectedAt(string text, int offset) => {{Parser}}.ExpectedAt(text, offset);

                private static Compilation<TResult> Compile<TResult>(string text{{startParameter}}, global::System.Func<{{root}}, {{ProblemSink}}, TResult?> bind, global::System.Collections.Generic.IReadOnlyList<Reference>? references = null)
                {
                {{parse}}
                    var value = bind(syntax, problems);
                    var kept = FirstStageOfEachLine(text, {{reported}});
                    return new Compilation<TResult>(syntax, global::System.Linq.Enumerable.Any(kept, p => p.IsError) ? default : value, kept, references);
                }

                /// <summary>
                /// The problems of the first stage that has an error on each line, and of the stages before it:
                /// a line with an error from one stage gets none from the stages after it. Sorted by position, in the order reported where two start together.
                /// </summary>
                private static global::System.Collections.Generic.IReadOnlyList<{{CompilerProblem}}> FirstStageOfEachLine(string text, global::System.Collections.Generic.IReadOnlyList<{{CompilerProblem}}> problems)
                {
                    var keep = new bool[problems.Count];
                    var broken = new global::System.Collections.Generic.HashSet<int>();
                    foreach (var stage in new[] { {{Shared}}.Stage.Lexical, {{Shared}}.Stage.Syntax, {{Shared}}.Stage.Semantic })
                    {
                        var lines = new global::System.Collections.Generic.List<int>();
                        for (var i = 0; i < problems.Count; i++)
                        {
                            var line = LineStart(text, problems[i].Span.Start);
                            if (problems[i].Stage == stage && !broken.Contains(line))
                            {
                                keep[i] = true;
                                if (problems[i].IsError)
                                {
                                    lines.Add(line);
                                }
                            }
                        }

                        broken.UnionWith(lines);
                    }

                    return global::System.Linq.Enumerable.ToList(global::System.Linq.Enumerable.OrderBy(global::System.Linq.Enumerable.Where(problems, (p, i) => keep[i]), p => p.Span.Start));
                }

                /// <summary>Where the line holding <paramref name="offset"/> starts.</summary>
                private static int LineStart(string text, int offset)
                {
                    var before = global::System.Math.Min(offset, text.Length) - 1;
                    return before < 0 ? 0 : text.LastIndexOf('\n', before) + 1;
                }

                """);
            BindingUnitUnion();
            if (_target.Binds is { } binds)
            {
                Processing(binds);
                Line();
                Lines(SharedTypes.Sections);
            }

            Line();
            Lines(SharedTypes.Bound
                .Replace("SHARED", Shared)
                .Replace("PROBLEM", CompilerProblem)
                .Replace("TYPED_PARAMETER", _target.Error == null ? "" : $", {_target.Error} error")
                .Replace("TYPED_ARGUMENT", _target.Error == null ? "" : ", error"));
        }

        /// <summary>
        /// The productions whose nodes bind on their own, in the order of the Syntax union: those
        /// BindingUnits names, or without it every production, and Error and Misplaced.
        /// </summary>
        private IReadOnlyList<string> Units =>
            _sweep == null
                ? new[] { "Error", "Misplaced" }.Concat(_productions).Where(p => ViewOf(p) != null).ToList()
                : _productions.Where(p => _sweep.Units.Contains(p)).ToList();

        /// <summary>
        /// The BindingUnit union: a case for the view of each unit. A view converts to it, and a
        /// Syntax doesn't, so naming fewer units makes each read of a node that is no longer one
        /// a compile error.
        /// </summary>
        private void BindingUnitUnion()
        {
            var units = Units;
            var which = _sweep == null
                ? "Without BindingUnits on [GeneratedCompiler], every node is one, as in <see cref=\"" + Parser + ".Syntax\"/>."
                : "The productions [GeneratedCompiler]'s BindingUnits names: " + string.Join(", ", units) + ".";
            var uses = _target.Binds == null
                ? "A <see cref=\"Reference\"/> names one."
                : "<see cref=\"Process\"/> binds one, and <see cref=\"Binding.Read{T}(BindingUnit)\"/> reads one.";
            Lines($$"""
                /// <summary>
                /// A node that binds on its own. {{uses}} {{which}}
                /// Its view converts to it.
                /// </summary>
                public union BindingUnit({{string.Join(", ", units.Select(ViewOf).Distinct().Select(v => $"{Parser}.{v}"))}})
                {
                    /// <summary>The unit's node.</summary>
                    public {{Parser}}.Node Node => Value switch
                    {
                """);
            _indent += 2;
            foreach (var view in units.Select(ViewOf).Distinct())
            {
                Line($"{Parser}.{view} unit => unit.Node,");
            }

            Line("_ => throw new global::System.InvalidOperationException(\"A default BindingUnit has no node\"),");
            _indent--;
            Line("};");
            _indent--;
            Line("}");
            Line();
        }

        /// <summary>
        /// With more than one start: the Start enum, the ExtensionOf hook, StartOf, and Parse and
        /// ExpectedAt for a start; the members without a start read the first. Empty with one start.
        /// </summary>
        private string StartMembers()
        {
            if (_starts.Length == 1)
            {
                return "";
            }

            var first = $"Start.{Id(_start)}";
            var members = string.Join("\n", _starts.Select(s => $"    /// <summary>A whole input that is {Escape(s)}.</summary>\n    {Id(s)},"));
            var all = string.Join(", ", _starts.Select(s => $"Start.{Id(s)}"));
            var cases = string.Join("\n", _starts.Select(s => $"    Start.{Id(s)} => Kind.{Id(s)},"));
            // With an ending for every start from the compiler's [GeneratedCompilerRoot]s, the parser writes ExtensionOf.
            var roots = _target.RootsList;
            var written = _starts.All(s => roots.Any(r => r.Production == s && r.Extension != null));
            var extensionOf = written
                ? "private static string ExtensionOf(Start start) => start switch\n{\n"
                    + string.Join("\n", _starts.Select(s => $"    Start.{Id(s)} => {Quote(roots.First(r => r.Production == s).Extension!)},"))
                    + "\n    _ => throw new global::System.ArgumentOutOfRangeException(nameof(start), start, null),\n};"
                : "private static partial string ExtensionOf(Start start);";
            var extensionDoc = written
                ? "/// <c>Extension</c> of its [GeneratedCompilerRoot]."
                : "/// <c>\".query.yaml\"</c>. <see cref=\"StartOf\"/> reads a file name by it. Give each start\n/// its own ending.";
            return $$"""


                /// <summary>The productions a whole input can be, as Starts on [GeneratedParser] names them.</summary>
                public enum Start
                {
                {{members}}
                }

                /// <summary>
                /// The ending of the name of a file that is a whole <paramref name="start"/>: the
                {{extensionDoc}}
                /// </summary>
                {{extensionOf}}

                /// <summary>Every start, in the order of <see cref="Start"/>.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<Start> Starts { get; } = new[] { {{all}} };

                /// <summary>Each start's file-name ending, by <see cref="ExtensionOf"/>, in the order of <see cref="Starts"/>.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> Extensions
                {
                    get
                    {
                        var endings = new string[Starts.Count];
                        for (var i = 0; i < endings.Length; i++)
                        {
                            endings[i] = ExtensionOf(Starts[i]);
                            if (string.IsNullOrEmpty(endings[i]))
                            {
                                throw new global::System.InvalidOperationException($"ExtensionOf gives no ending for {Starts[i]}");
                            }

                            for (var j = 0; j < i; j++)
                            {
                                if (string.Equals(endings[i], endings[j], global::System.StringComparison.OrdinalIgnoreCase))
                                {
                                    throw new global::System.InvalidOperationException($"ExtensionOf gives {Starts[j]} and {Starts[i]} the same ending, {endings[i]}");
                                }
                            }
                        }

                        return endings;
                    }
                }

                /// <summary>
                /// The start of a file named <paramref name="fileName"/>: the one whose ending it has,
                /// case aside, the longest where more than one does. Null when none does.
                /// </summary>
                public static Start? StartOf(string fileName)
                {
                    var endings = Extensions;
                    Start? found = null;
                    var length = 0;
                    for (var i = 0; i < endings.Count; i++)
                    {
                        if (endings[i].Length > length && fileName.EndsWith(endings[i], global::System.StringComparison.OrdinalIgnoreCase))
                        {
                            found = Starts[i];
                            length = endings[i].Length;
                        }
                    }

                    return found;
                }

                /// <summary>Parses a whole input as <paramref name="start"/>. A line that fails becomes an Error node, and parsing goes on after it.</summary>
                public static Result Parse(global::System.Collections.Generic.IReadOnlyList<{{Token}}> tokens, Start start) => new Parser(tokens, start: start).Run();

                /// <summary>Lexes <paramref name="text"/>, which reports what it can't read in <paramref name="problems"/>, then parses the tokens as <paramref name="start"/>.</summary>
                public static Result Parse(string text, {{Shared}}.Problems problems, Start start) => Parse({{Lexer}}.Lex(text, problems), start);

                /// <summary>What <see cref="ExpectedAt(string, int, Start)"/> gives for the first start, {{Escape(_start)}}.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> ExpectedAt(string text, int offset) => ExpectedAt(text, offset, {{first}});

                /// <summary>What <see cref="ExpectedAt(global::System.Collections.Generic.IReadOnlyList{{{Token}}}, int, Start)"/> gives for the first start, {{Escape(_start)}}.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> ExpectedAt(global::System.Collections.Generic.IReadOnlyList<{{Token}}> tokens, int index) => ExpectedAt(tokens, index, {{first}});

                /// <summary>The kind of the root of a whole <paramref name="start"/>.</summary>
                private static Kind KindOf(Start start) => start switch
                {
                {{cases}}
                    _ => throw new global::System.ArgumentOutOfRangeException(nameof(start), start, null),
                };
                """;
        }

        // ------------------------------------------------------------ parser

        private void Runtime()
        {
            // With more than one start, the parser reads the one it was made with, as _root.
            var single = _starts.Length == 1;
            var rootKind = single ? $"Kind.{Id(_start)}" : "_root";
            var isRoot = single ? $"child is Node {{ Kind: Kind.{Id(_start)} }} part" : "child is Node part && part.Kind == _root";
            var startName = single ? _start : "the parser's start";
            var expectedStart = single
                ? $"Join(static labels => Expected_{_start}(labels, null))"
                : "Join(labels => { switch (_root) { " + string.Join(" ", _starts.Select(s => $"case Kind.{Id(s)}: Expected_{s}(labels, null); break;")) + " } })";
            var parseStart = single
                ? $"Parse_{_start}(children, null);"
                : "switch (_root) { " + string.Join(" ", _starts.Select(s => $"case Kind.{Id(s)}: Parse_{s}(children, null); break;")) + " }";
            var startParameter = single ? "" : $", {_target.FullName}.Start start = {_target.FullName}.Start.{Id(_start)}";
            var startAssign = single ? "" : "\n        _root = KindOf(start);";
            var rootField = single ? "" : "\n\n    /// <summary>The kind of the root: the start the parser reads.</summary>\n    private readonly Kind _root;";
            var named = string.Join(" or ", new[] { GrammarAnalysis.EndOfFile }.Concat(_kinds.Keys.OrderBy(k => k, StringComparer.Ordinal)).Select(Quote));
            // A keyword that stands for the terminal, by KeywordsAllowedAs, is read as one.
            var pad = new string(' ', 12);
            var keywordsParameter = _allowed.Count == 0 ? "" : ", bool keywords = false";
            var standsFor = _allowed.Count == 0 ? "" :
                $"if (StandsFor(Peek(0), terminal, keywords) is {{ }} kind)\n" +
                pad + "{\n" +
                pad + "    var keyword = Advance();\n" +
                pad + $"    into.Add(new Leaf(new {Token}(kind, keyword.Text, keyword.Span, keyword.Extent), terminal));\n" +
                pad + "    return;\n" +
                pad + "}\n\n" +
                pad;
            var nests = Recursions.Count > 0;
            var tooDeep = nests
                ? "\n\n    /// <summary>Whether the text nests too deep here, so nothing was expected.</summary>\n    public bool TooDeep { get; set; }"
                : "";
            var levels = _productions.Where(p => _views.LevelOf(p) != null).Select(p => "Kind." + Id(p)).ToList();
            var skipLevel = levels.Count > 0
                ? $"\n\n                if (children.Count == 1 && frame.Kind is {string.Join(" or ", levels)})\n                {{\n                    // A level that read only the next makes no node.\n                    continue;\n                }}"
                : "";
            Lines($$"""
                /// <summary>A syntax error that abandons the line: what was expected at a token.</summary>
                private sealed class Failure : global::System.Exception
                {
                    public Failure(int index, Position? at, string expected)
                    {
                        Index = index;
                        At = at;
                        Expected = expected;
                    }

                    public int Index { get; }

                    /// <summary>The place in the grammar where the parse failed.</summary>
                    public Position? At { get; }

                    /// <summary>What was expected, in the words of the error's message.</summary>
                    public string Expected { get; set; }{{tooDeep}}

                    /// <summary>
                    /// The productions the failure abandons, innermost first, as it passes out of them:
                    /// what each had read, which recovery keeps.
                    /// </summary>
                    public global::System.Collections.Generic.List<Frame> Frames { get; } = new global::System.Collections.Generic.List<Frame>();
                }

                /// <summary>A production a failure abandoned: its kind, what it had read, and where it started.</summary>
                private sealed class Frame
                {
                    public Frame(Kind kind, global::System.Collections.Generic.List<Element> children, int from)
                    {
                        Kind = kind;
                        Children = children;
                        From = from;
                    }

                    public Kind Kind { get; }

                    public global::System.Collections.Generic.List<Element> Children { get; }

                    public int From { get; }
                }

                private sealed class Parser
                {
                    private const string EndOfLine = "{{EndOfLine}}";
                    private readonly global::System.Collections.Generic.IReadOnlyList<{{Token}}> _tokens;
                    private readonly global::System.Collections.Generic.List<Diagnostic> _diagnostics = new global::System.Collections.Generic.List<Diagnostic>();
                    private int _pos;
                    private int _depth;

                    /// <summary>Where the last recovery stopped: a failure there follows from the last one, and isn't reported.</summary>
                    private int _quiet = -1;

                    /// <summary>The token whose tests <see cref="Expected"/> collects; -1 for none.</summary>
                    private readonly int _watch;

                    private readonly global::System.Collections.Generic.List<string> _expected = new global::System.Collections.Generic.List<string>();

                    /// <summary>Whether a line failed at the watched token or after it: what recovery tests there is no prediction.</summary>
                    private bool _stopped;

                    /// <summary>Stops collecting at a failure at the watched token or after it.</summary>
                    private void Stop(int index)
                    {
                        if (_watch >= 0 && index >= _watch)
                        {
                            _stopped = true;
                        }
                    }

                    public Parser(global::System.Collections.Generic.IReadOnlyList<{{Token}}> tokens, int watch = -1{{startParameter}})
                    {
                        _tokens = tokens;
                        _watch = watch;{{startAssign}}
                    }{{rootField}}

                    /// <summary>
                    /// The terminals the parser tested at the watched token, in the order it first
                    /// tested them, outside misplaced-line attempts: what the grammar lets stand there.
                    /// </summary>
                    public global::System.Collections.Generic.IReadOnlyList<string> Expected => _expected;

                    public Result Run()
                    {
                        var children = new global::System.Collections.Generic.List<Element>();
                        Start(children);

                        // A line the input can't go on with is reported and skipped, and the input is
                        // read on after it, from the start: before anything is read, a line that can't
                        // start it; after, a line it can't take.
                        while (!IsEnd(Peek(0)))
                        {
                            var at = _pos;
                            Recover(new Failure(_pos, null, at == 0 ? {{expectedStart}} : TokenLabel("{{GrammarAnalysis.EndOfFile}}")), children, _pos, children.Count, 0, {{rootKind}});
                            if (!At(0, "{{Newline}}"))
                            {
                                if (_pos == at)
                                {
                                    Skip(-1);
                                    children.Add(Make(Kind.Error, Tokens(at), at));
                                }

                                continue;
                            }

                            children.Add(new Leaf(Advance(), "{{Newline}}"));
                            Start(children);
                        }

                        // The input's parts, and the lines between them, are one node.
                        var parts = new global::System.Collections.Generic.List<Element>();
                        foreach (var child in children)
                        {
                            if ({{isRoot}})
                            {
                                parts.AddRange(part.Children);
                            }
                            else
                            {
                                parts.Add(child);
                            }
                        }

                        var root = Make({{rootKind}}, parts, 0);
                        var diagnostics = new global::System.Collections.Generic.List<Diagnostic>();
                        foreach (var error in _diagnostics)
                        {
                            var path = new global::System.Collections.Generic.List<Node>();
                            Find(root, error.Node, path);
                            error.Path = path;
                            var report = (Diagnostic?)error;
                            Reword(error, ref report);
                            if (report != null)
                            {
                                diagnostics.Add(report);
                            }
                        }

                        diagnostics.Sort((a, b) => a.Span.Start.CompareTo(b.Span.Start));
                        return new Result(root, diagnostics);
                    }

                    /// <summary>Parses {{startName}} from the current token; a line that fails is recovered at the top level.</summary>
                    private void Start(global::System.Collections.Generic.List<Element> children)
                    {
                        var from = _pos;
                        var mark = children.Count;
                        try
                        {
                            {{parseStart}}
                        }
                        catch (Failure failure)
                        {
                            Recover(failure, children, from, mark, 0, {{rootKind}});
                        }
                    }

                    /// <summary>Adds the nodes from <paramref name="at"/> to the one that holds <paramref name="node"/> to <paramref name="path"/>.</summary>
                    private static bool Find(Node at, Node node, global::System.Collections.Generic.List<Node> path)
                    {
                        if (at == node)
                        {
                            return true;
                        }

                        path.Add(at);
                        foreach (var child in at.Children)
                        {
                            if (child is Node inner && Find(inner, node, path))
                            {
                                return true;
                            }
                        }

                        path.RemoveAt(path.Count - 1);
                        return false;
                    }

                    private {{Token}} Peek(int k) => _tokens[global::System.Math.Min(_pos + k, _tokens.Count - 1)];

                    private bool At(int k, string terminal)
                    {
                        if (_pos + k == _watch && _trying == 0 && !_stopped && (terminal[0] == '\'' || terminal is {{named}}) && !_expected.Contains(terminal))
                        {
                            _expected.Add(terminal);
                        }

                        return terminal == "{{GrammarAnalysis.EndOfFile}}" ? IsEnd(Peek(k)) : Matches(Peek(k), terminal);
                    }

                    private static bool IsLayout({{Token}} token) =>
                        IsEnd(token) || Matches(token, "{{Newline}}") || Matches(token, "{{Indent}}") || Matches(token, "{{Dedent}}");

                    private {{Token}} Advance()
                    {
                        var token = _tokens[_pos];
                        if (IsEnd(token))
                        {
                            return token;
                        }

                        _pos++;
                        if (Matches(token, "{{Indent}}"))
                        {
                            _depth++;
                        }
                        else if (Matches(token, "{{Dedent}}"))
                        {
                            _depth--;
                        }

                        return token;
                    }

                    /// <param name="at">The place in the grammar the token stands.</param>
                    /// <param name="atEnd">What was expected instead, when a block or the file ends here.</param>
                    private void Expect(global::System.Collections.Generic.List<Element> into, string terminal, Position at, global::System.Action<global::System.Collections.Generic.List<string>>? atEnd = null{{keywordsParameter}})
                    {
                        if (!At(0, terminal))
                        {
                            {{standsFor}}if (atEnd != null && (At(0, "{{Dedent}}") || IsEnd(Peek(0))) && Join(atEnd, after: true) is { } end)
                            {
                                throw new Failure(_pos, at, end);
                            }

                            // An indented line belongs after the end of this one.
                            throw new Failure(_pos, at, terminal == "{{Indent}}" && !IsLayout(Peek(0)) ? EndOfLine : Label(at, terminal));
                        }

                        into.Add(new Leaf(Advance(), terminal));
                    }

                    /// <summary>A line ends here, or the rest of it is a mistake.</summary>
                    private void ExpectEndOfLine()
                    {
                        if (!(At(0, "{{Newline}}") || At(0, "{{Dedent}}") || IsEnd(Peek(0))))
                        {
                            throw new Failure(_pos, null, EndOfLine);
                        }
                    }

                    /// <summary>The end of the last token before <paramref name="index"/>, layout aside: where a missing token is reported.</summary>
                    private int EndOfPrevious(int index)
                    {
                        for (var i = index - 1; i >= 0; i--)
                        {
                            if (!IsLayout(_tokens[i]))
                            {
                                return _tokens[i].Extent.End;
                            }
                        }

                        return 0;
                    }

                    /// <summary>A node of the tokens from <paramref name="from"/> on: from the first token's extent to the last one's, layout aside.</summary>
                    private Node Make(Kind kind, global::System.Collections.Generic.List<Element> children, int from)
                    {
                        var first = from;
                        while (first < _pos && IsLayout(_tokens[first]))
                        {
                            first++;
                        }

                        var last = _pos - 1;
                        while (last > first && IsLayout(_tokens[last]))
                        {
                            last--;
                        }

                        return new Node(kind, children, first < _pos ? {{Shared}}.Span.FromBounds(_tokens[first].Extent.Start, _tokens[last].Extent.End) : new {{Shared}}.Span(EndOfPrevious(from), 0));
                    }

                    /// <summary>
                    /// Skips to the end of the line at <paramref name="depth"/>, past the lines indented
                    /// under it: to a NEWLINE or DEDENT at that depth. A depth of -1 skips to the end of the file.
                    /// </summary>
                    private void Skip(int depth)
                    {
                        while (!IsEnd(Peek(0)) && _depth >= depth)
                        {
                            if (_depth == depth && (At(0, "{{Newline}}") || At(0, "{{Dedent}}")))
                            {
                                return;
                            }

                            Advance();
                        }
                    }

                    /// <summary>Leaves for the tokens from <paramref name="from"/> to the current one.</summary>
                    private global::System.Collections.Generic.List<Element> Tokens(int from)
                    {
                        var tokens = new global::System.Collections.Generic.List<Element>();
                        for (var i = from; i < _pos; i++)
                        {
                            tokens.Add(new Leaf(_tokens[i], null));
                        }

                        return tokens;
                    }

                    private static int CountTokens(Element element)
                    {
                        if (element is Node node)
                        {
                            var count = 0;
                            foreach (var child in node.Children)
                            {
                                count += CountTokens(child);
                            }

                            return count;
                        }

                        return 1;
                    }

                    /// <summary>
                    /// Reports a failed line and puts a node in place of what it had read: a Misplaced
                    /// node when the line reads as another line of the grammar, or else an Error node
                    /// of its tokens, to the end of the line and the lines indented under it.
                    /// </summary>
                    /// <param name="within">The production whose line failed.</param>
                    /// <returns>Whether the line was misplaced.</returns>
                    private bool Recover(Failure failure, global::System.Collections.Generic.List<Element> into, int from, int mark, int depth, Kind within)
                    {
                        if (_trying > 0)
                        {
                            // A line tried in another place reads cleanly or not at all.
                            throw failure;
                        }

                        Stop(failure.Index);

                        var quiet = _quiet;
                        var read = into.GetRange(mark, into.Count - mark);
                        into.RemoveRange(mark, into.Count - mark);

                        // The errors reported while the line was read: everything after its start is in it.
                        var reported = 0;
                        while (reported < _diagnostics.Count && _diagnostics[_diagnostics.Count - 1 - reported].Token >= from)
                        {
                            reported++;
                        }

                        _attempt = null;
                        var node = {{(nests ? "failure.TooDeep ? null : " : "")}}Misplaced(from, depth < 0 ? 0 : depth);
                        var misplaced = node != null;
                        var attempt = _attempt;
                        if (node == null)
                        {
                            // What the line read stays, in the productions it read it as, with an Error
                            // node of the rest of the line where they stopped. One error is enough for it.
                            var start = from + CountTokens(failure);
                            foreach (var element in read)
                            {
                                start += CountTokens(element);
                            }

                            Skip(depth);
                            node = Make(Kind.Error, Tokens(start), start);
                            into.AddRange(read);
                            into.Add(Unwound(failure, node) ?? node);
                            if (reported > 0)
                            {
                                quiet = failure.Index;
                            }
                        }
                        else
                        {
                            // The line reads as another: what reading it as this one reported doesn't hold.
                            _diagnostics.RemoveRange(_diagnostics.Count - reported, reported);
                            into.Add(node);
                        }

                        var report = true;
                        if (misplaced && node.Children.Count > 0 && node.Children[0] is Node line)
                        {
                            ReportMisplaced(within, line.Kind, ref report);
                        }

                        var inner = !misplaced && attempt != null ? Diagnose(attempt, from, node, -1, null) : null;
                        if (report)
                        {
                            Report(failure, from, node, quiet, inner);
                        }

                        _quiet = _pos;
                        return misplaced;
                    }

                    /// <summary>
                    /// Reports a failure in the first part of a line, or in an indented block, and skips
                    /// the rest of it: to the block indented under the line, or to the block's end.
                    /// What the part had read stays, in the productions it read it as; an Error node
                    /// holds the tokens skipped, where they stopped.
                    /// </summary>
                    private void RecoverPart(Failure failure, global::System.Collections.Generic.List<Element> into, int from, int mark, int depth, bool block)
                    {
                        // A line that fails at its first token isn't this line: the line's own recovery reads it.
                        if (_trying > 0 || (!block && failure.Index == from && (from == 0 || IsLayout(_tokens[from - 1]))))
                        {
                            throw failure;
                        }

                        Stop(failure.Index);

                        var quiet = _quiet;
                        while (!IsEnd(Peek(0)) && _depth >= depth)
                        {
                            if (_depth == depth && (block ? At(0, "{{Dedent}}") : At(0, "{{Newline}}") || At(0, "{{Dedent}}") || At(0, "{{Indent}}")))
                            {
                                break;
                            }

                            Advance();
                        }

                        var start = from + CountTokens(failure);
                        for (var i = mark; i < into.Count; i++)
                        {
                            start += CountTokens(into[i]);
                        }

                        var node = Make(Kind.Error, Tokens(start), start);
                        into.Add(Unwound(failure, node) ?? node);
                        Report(failure, from, node, quiet);
                        _quiet = _pos;
                    }

                    /// <summary>
                    /// The productions <paramref name="failure"/> abandoned, rebuilt from what each had read,
                    /// with <paramref name="error"/> at the end of the innermost one that read anything.
                    /// Null when none had. Each one's span runs to where the parser is now.
                    /// </summary>
                    private Node? Unwound(Failure failure, Node error)
                    {
                        Node? node = null;
                        foreach (var frame in failure.Frames)
                        {
                            var children = new global::System.Collections.Generic.List<Element>(frame.Children);
                            if (node != null)
                            {
                                children.Add(node);{{skipLevel}}
                            }
                            else if (children.Count > 0)
                            {
                                children.Add(error);
                            }
                            else
                            {
                                continue;
                            }

                            node = Make(frame.Kind, children, frame.From);
                        }

                        return node;
                    }

                    /// <summary>The tokens the productions <paramref name="failure"/> abandoned had read.</summary>
                    private static int CountTokens(Failure failure)
                    {
                        var count = 0;
                        foreach (var frame in failure.Frames)
                        {
                            foreach (var element in frame.Children)
                            {
                                count += CountTokens(element);
                            }
                        }

                        return count;
                    }

                    /// <summary>
                    /// A NEWLINE followed by a line that neither the list nor what follows it can start:
                    /// reports it and skips it.
                    /// </summary>
                    private void BadLine(global::System.Collections.Generic.List<Element> into, Position at, global::System.Action<global::System.Collections.Generic.List<string>> expected, Kind within)
                    {
                        into.Add(new Leaf(Advance(), "{{Newline}}"));
                        Recover(new Failure(_pos, at, Join(expected)), into, _pos, into.Count, _depth, within);
                    }

                    /// <summary>
                    /// Reports a failure, unless it is where the last recovery stopped, or the lexer has
                    /// already reported a token on its line.
                    /// </summary>
                    private void Report(Failure failure, int from, Node node, int quiet, Diagnostic? inner = null)
                    {
                        if (Diagnose(failure, from, node, quiet, inner) is { } diagnostic)
                        {
                            _diagnostics.Add(diagnostic);
                        }
                    }

                    private Diagnostic? Diagnose(Failure failure, int from, Node node, int quiet, Diagnostic? inner)
                    {
                        if (failure.Index == quiet)
                        {
                            return null;
                        }

                        for (var i = from; i < global::System.Math.Max(_pos, failure.Index + 1) && i < _tokens.Count; i++)
                        {
                            if (IsError(_tokens[i]))
                            {
                                return null;
                            }
                        }

                        var token = _tokens[failure.Index];
                        {{Shared}}.Span span;
                        string found;
                        if (Matches(token, "{{Indent}}") && failure.Expected != EndOfLine)
                        {
                            // The line ended before what was expected; the indented line after it isn't the mistake.
                            (span, found) = (new {{Shared}}.Span(EndOfPrevious(failure.Index), 0), EndOfLine);
                        }
                        else if (Matches(token, "{{Indent}}"))
                        {
                            // An indented line where none belongs is reported at its first token.
                            var first = _tokens[global::System.Math.Min(failure.Index + 1, _tokens.Count - 1)];
                            (span, found) = (first.Span, Describe(token));
                        }
                        else if (IsLayout(token))
                        {
                            (span, found) = (new {{Shared}}.Span(EndOfPrevious(failure.Index), 0), Describe(token));
                        }
                        else
                        {
                            (span, found) = (token.Span, Describe(token));
                        }

                        return new Diagnostic(span, {{(nests ? $"failure.TooDeep ? \"Nested more than {_target.MaxDepth} deep\" : " : "")}}$"Expected {failure.Expected}, found {found}", node, failure.Index, failure.At, failure.Expected, found, inner{{(nests ? ", failure.TooDeep" : "")}});
                    }

                    /// <summary>
                    /// Ends a line that read in full: anything after it is reported and skipped, with
                    /// the lines indented under it, and kept in an Error node at the end of the line's node.
                    /// </summary>
                    private void EndLine(global::System.Collections.Generic.List<Element> into, int from, int mark, int depth)
                    {
                        if (At(0, "{{Newline}}") || At(0, "{{Dedent}}") || IsEnd(Peek(0)))
                        {
                            return;
                        }

                        var failure = new Failure(_pos, null, EndOfLine);
                        if (_trying > 0)
                        {
                            throw failure;
                        }

                        Stop(failure.Index);

                        var quiet = _quiet;
                        var start = _pos;
                        Skip(depth);
                        var node = Make(Kind.Error, Tokens(start), start);
                        if (into.Count == mark + 1 && into[mark] is Node line)
                        {
                            var children = new global::System.Collections.Generic.List<Element>(line.Children) { node };
                            into[mark] = new Node(line.Kind, children, {{Shared}}.Span.FromBounds(line.Span.Start, global::System.Math.Max(line.Span.End, node.Span.End)));
                        }
                        else
                        {
                            into.Add(node);
                        }

                        Report(failure, from, node, quiet);
                        _quiet = _pos;
                    }

                    /// <summary>What a syntax error says was expected: the labels <paramref name="fill"/> adds, each once, as "a, b or c".</summary>
                    private static string Join(global::System.Action<global::System.Collections.Generic.List<string>> fill) => Join(fill, after: false) ?? "";

                    /// <param name="after">
                    /// Whether the labels are what may come after a line: at the end of a block, the end
                    /// of a line or of the input isn't what is missing, and null means nothing else is.
                    /// </param>
                    private static string? Join(global::System.Action<global::System.Collections.Generic.List<string>> fill, bool after)
                    {
                        var labels = new global::System.Collections.Generic.List<string>();
                        fill(labels);
                        var distinct = new global::System.Collections.Generic.List<string>();
                        foreach (var label in labels)
                        {
                            if (!distinct.Contains(label) && !(after && (label == EndOfLine || label == TokenLabel("{{GrammarAnalysis.EndOfFile}}"))))
                            {
                                distinct.Add(label);
                            }
                        }

                        return distinct.Count switch
                        {
                            0 => null,
                            1 => distinct[0],
                            _ => string.Join(", ", distinct.GetRange(0, distinct.Count - 1)) + " or " + distinct[distinct.Count - 1],
                        };
                    }

                    /// <summary>What a syntax error calls <paramref name="terminal"/> at <paramref name="at"/>.</summary>
                    private static string Label(Position at, string terminal) => ExpectedLabel(at) ?? TokenLabel(terminal);

                    /// <summary>
                    /// As a failure passes out of a production: keeps what the production had read, and
                    /// words a failure at its start as the production, then as the place it stands, where
                    /// the grammar has words for them. It never catches the failure.
                    /// </summary>
                    private static bool Unwind(Failure failure, int from, Kind kind, Position? at, global::System.Collections.Generic.List<Element> children)
                    {
                        failure.Frames.Add(new Frame(kind, new global::System.Collections.Generic.List<Element>(children), from));
                        if (failure.Index == from)
                        {
                            if (ExpectedLabel(kind) is { } production)
                            {
                                failure.Expected = production;
                            }

                            if (at is { } place && ExpectedLabel(place) is { } label)
                            {
                                failure.Expected = label;
                            }
                        }

                        return false;
                    }

                """);
            _indent++;
            TokenLabels();
            Nesting();
            foreach (var production in _productions)
            {
                Production(production);
            }

            MisplacedLines();

            // Run words a line that can't start the input as what starts it.
            _expected.UnionWith(_starts);
            ExpectedMethods();
            _indent--;
            Line("}");
        }

        /// <summary>
        /// The references that go back into a production that is being read, from the start
        /// production on: a text nests a level at each. Every cycle of the grammar has one, so a
        /// parse that counts them can't go deeper than MaxDepth allows. Empty with no limit.
        /// </summary>
        private HashSet<(string From, string To)> Recursions => _recursions ??= FindRecursions();

        private HashSet<(string From, string To)> FindRecursions()
        {
            var found = new HashSet<(string, string)>();
            var open = new HashSet<string>(StringComparer.Ordinal);
            var done = new HashSet<string>(StringComparer.Ordinal);
            if (_target.MaxDepth > 0)
            {
                Visit(_start);
            }

            return found;

            void Visit(string production)
            {
                open.Add(production);
                foreach (var reference in Descendants(_file.Productions[production]).Select(n => n.Value).OfType<Reference>().Where(r => !IsTerminal(r.Name)))
                {
                    if (open.Contains(reference.Name))
                    {
                        found.Add((production, reference.Name));
                    }
                    else if (!done.Contains(reference.Name))
                    {
                        Visit(reference.Name);
                    }
                }

                open.Remove(production);
                done.Add(production);
            }
        }

        /// <summary>The count of the levels the parser is in, and what checks it; nothing when the grammar doesn't nest.</summary>
        private void Nesting()
        {
            if (Recursions.Count == 0)
            {
                return;
            }

            Lines($$"""
                /// <summary>How many levels deep the parser is.</summary>
                private int _nesting;

                /// <summary>Goes a level deeper, at <paramref name="at"/>, or fails when the text nests too deep.</summary>
                private void Nest(Position at)
                {
                    if (_nesting >= {{_target.MaxDepth}})
                    {
                        throw new Failure(_pos, at, "") { TooDeep = true };
                    }

                    _nesting++;
                }

                """);
        }

        /// <summary>What a syntax error calls each named terminal, as the grammar words its kind.</summary>
        private void TokenLabels()
        {
            Line("/// <summary>What a syntax error calls a token: a literal as quoted, a named terminal as the grammar words its kind.</summary>");
            Line("private static string TokenLabel(string terminal)");
            Open();
            Line("switch (terminal)");
            Open();
            foreach (var pair in _kinds.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var fallback = pair.Key switch
                {
                    Newline or Dedent => EndOfLine,
                    Indent => "an indented line",
                    _ => pair.Key,
                };
                Line($"case {Quote(pair.Key)}: return ExpectedLabel({TokenKind}.{pair.Value}) ?? {Quote(fallback)};");
            }

            Line($"case {Quote(GrammarAnalysis.EndOfFile)}: return ExpectedLabel({TokenKind}.EndOfFile) ?? \"the end of the file\";");
            Line("default: return terminal;");
            Close();
            Close();
            Line();
        }

        /// <summary>An <c>Expected_</c> method for each production a syntax error names: what it says was expected where the production starts.</summary>
        private void ExpectedMethods()
        {
            var written = new HashSet<string>(StringComparer.Ordinal);
            while (_productions.FirstOrDefault(p => _expected.Contains(p) && !written.Contains(p)) is { } production)
            {
                written.Add(production);
                Line();
                Line($"/// <summary>What a syntax error says was expected where {production} starts, at <paramref name=\"at\"/>.</summary>");
                Line($"private static void Expected_{production}(global::System.Collections.Generic.List<string> labels, Position? at)");
                Open();
                Line("if (at is { } place && ExpectedLabel(place) is { } label)");
                Open();
                Line("labels.Add(label);");
                Close();
                Line($"else if (ExpectedLabel(Kind.{Id(production)}) is {{ }} production)");
                Open();
                Line("labels.Add(production);");
                Close();
                Line("else");
                Open();
                EmitWants(Expected(_file.Productions[production]));
                Close();
                Close();
            }
        }

        /// <summary>What a syntax error says was expected, as the code that adds it to a list of labels.</summary>
        private abstract record Want;

        /// <summary>A token that may come next: <c>TokenLabel</c>.</summary>
        private sealed record TokenWant(string Symbol) : Want;

        /// <summary>A literal or named terminal at a place in the grammar.</summary>
        private sealed record ItemWant(string Position, string Symbol) : Want;

        /// <summary>A production, at a place in the grammar or none.</summary>
        private sealed record ProductionWant(string? Position, string Production) : Want;

        /// <summary>A choice at a place in the grammar: its own words, or its options'.</summary>
        private sealed record GroupWant(string Position, ImmutableArray<Want> Options) : Want;

        /// <summary>Tokens, in the ordinal order of their labels.</summary>
        private sealed record SortedWant(ImmutableArray<string> Symbols) : Want;

        private void EmitWants(IEnumerable<Want> wants)
        {
            foreach (var want in wants)
            {
                switch (want)
                {
                    case TokenWant t:
                        Line($"labels.Add(TokenLabel({Quote(t.Symbol)}));");
                        break;
                    case ItemWant i:
                        Line($"labels.Add(Label(Position.{i.Position}, {Quote(i.Symbol)}));");
                        break;
                    case ProductionWant p:
                        _expected.Add(p.Production);
                        Line($"Expected_{p.Production}(labels, {(p.Position != null ? "Position." + p.Position : "null")});");
                        break;
                    case GroupWant g:
                    {
                        var n = ++_fresh;
                        Line($"if (ExpectedLabel(Position.{g.Position}) is {{ }} label{n})");
                        Open();
                        Line($"labels.Add(label{n});");
                        Close();
                        Line("else");
                        Open();
                        EmitWants(g.Options);
                        Close();
                        break;
                    }

                    case SortedWant s:
                        Open();
                        Line("var sorted = new global::System.Collections.Generic.List<string>();");
                        foreach (var symbol in s.Symbols)
                        {
                            Line($"sorted.Add(TokenLabel({Quote(symbol)}));");
                        }

                        Line("sorted.Sort(string.CompareOrdinal);");
                        Line("labels.AddRange(sorted);");
                        Close();
                        break;
                }
            }
        }

        /// <summary>
        /// Writes <paramref name="prefix"/>, a lambda that adds <paramref name="wants"/> to a list
        /// of labels, and <paramref name="suffix"/>.
        /// </summary>
        private void WantsLambda(string prefix, IEnumerable<Want> wants, string suffix)
        {
            Line(prefix + "static labels =>");
            Open();
            EmitWants(wants);
            _indent--;
            Line("}" + suffix);
        }

        /// <summary>The place <paramref name="node"/> stands in the grammar, as code: <c>Position.X</c>, or null.</summary>
        private string PositionOf(GrammarNode node) => _positions.NameOf(node) is { } name ? "Position." + name : "null";

        private string Place(GrammarNode node) => _positions.NameOf(node) ?? throw new InvalidOperationException($"no position for {GrammarAnalysis.Render(node)}");

        /// <summary>
        /// Tries a failed line as each production that stands on a line of its own somewhere in
        /// the grammar, the ones another starts with first.
        /// </summary>
        private void MisplacedLines()
        {
            var leading = _lineProductions.ToDictionary(p => p, p => Leading(p), StringComparer.Ordinal);
            var order = _lineProductions
                .OrderBy(p => leading[p].Count(q => q != p && _lineProductions.Contains(q)))
                .ThenBy(p => p, StringComparer.Ordinal)
                .ToList();
            Lines("""
                /// <summary>How deep misplaced-line attempts are nested.</summary>
                private int _trying;

                /// <summary>The failure of the misplaced-line attempt that read furthest.</summary>
                private Failure? _attempt;

                /// <summary>
                /// Reads the line at <paramref name="from"/> as another line of the grammar: the node
                /// for it, or null when it reads as none, with the position where it was.
                /// </summary>
                private Node? Misplaced(int from, int depth)
                {
                    if (_trying > 0)
                    {
                        return null;
                    }

                    var pos = _pos;
                    var d = _depth;
                    _trying++;
                    try
                    {
                """);
            _indent += 2;
            foreach (var (production, i) in order.Select((p, i) => (p, i)))
            {
                var first = _analysis.FirstOf(new[] { production }).Select(GrammarAnalysis.Split).Where(x => x.Length > 0).ToList();
                Line("_pos = from;");
                Line("_depth = depth;");
                Line($"if (({Predict(first, new List<ImmutableArray<string>>(), 0)}) && TryLine(from, depth, children => Parse_{production}(children, null)) is {{ }} line{i})");
                Open();
                Line($"return line{i};");
                Close();
            }

            _indent -= 2;
            Lines($$"""
                    }
                    finally
                    {
                        _trying--;
                    }

                    _pos = pos;
                    _depth = d;
                    return null;
                }

                private Node? TryLine(int from, int depth, global::System.Action<global::System.Collections.Generic.List<Element>> parse)
                {
                    var children = new global::System.Collections.Generic.List<Element>();
                    try
                    {
                        parse(children);
                        ExpectEndOfLine();
                        return Make(Kind.Misplaced, children, from);
                    }
                    catch (Failure failure)
                    {
                        // The attempt that read furthest; of two that read as far, the later, which starts with the other.
                        if (_attempt == null || failure.Index >= _attempt.Index)
                        {
                            _attempt = failure;
                        }

                        _pos = from;
                        _depth = depth;
                        return null;
                    }
                }
                """);
        }

        /// <summary>The productions <paramref name="production"/> can start with, itself included.</summary>
        private HashSet<string> Leading(string production)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Stack<string>(new[] { production });
            while (todo.Count > 0)
            {
                var name = todo.Pop();
                if (IsTerminal(name) || !result.Add(name))
                {
                    continue;
                }

                foreach (var next in LeadingNames(_file.Productions[name]))
                {
                    todo.Push(next);
                }
            }

            return result;
        }

        private IEnumerable<string> LeadingNames(GrammarNode node)
        {
            switch (node)
            {
                case Reference r:
                    return new[] { r.Name };
                case Sequence s:
                {
                    var result = new List<string>();
                    foreach (var item in s.Items)
                    {
                        result.AddRange(LeadingNames(item));
                        if (!IsNullable(item))
                        {
                            break;
                        }
                    }

                    return result;
                }

                case Alternatives a:
                    return a.Options.SelectMany(LeadingNames).ToList();
                case Optional o:
                    return LeadingNames(o.Item);
                case Repeat r:
                    return LeadingNames(r.Item);
                default:
                    return Array.Empty<string>();
            }
        }

        /// <summary>What can come right before and right after a part of a production, one token each.</summary>
        /// <param name="After">What a syntax error says is expected after the part.</param>
        /// <param name="Rule">The BNF rule the part is in.</param>
        /// <param name="Tail">The symbols after the part in that rule.</param>
        /// <param name="AtStart">Whether nothing of the production can be read before this.</param>
        private sealed record Context(
            string Production,
            HashSet<string> Precede,
            HashSet<string> Follow,
            IReadOnlyList<Want> After,
            string Rule,
            ImmutableArray<string> Tail,
            bool AtStart);

        private void Production(string production)
        {
            var body = _file.Productions[production];
            Line($"// {production} ::= {GrammarAnalysis.Render(body)}");
            Line($"private void Parse_{production}(global::System.Collections.Generic.List<Element> into, Position? at)");
            Open();
            Line("var from = _pos;");
            Line("var children = new global::System.Collections.Generic.List<Element>();");
            var follow = FirstTokens(_analysis.FollowOf(Array.Empty<string>(), production));
            var context = new Context(
                production,
                new HashSet<string>(_analysis.PrecedeOf(production), StringComparer.Ordinal),
                follow,
                follow.OrderBy(t => t, StringComparer.Ordinal).Select(t => (Want)new TokenWant(t)).ToList(),
                production,
                ImmutableArray<string>.Empty,
                AtStart: true);
            Line("try");
            Open();
            Code(body, context, top: true);
            Close();
            Line($"catch (Failure failure) when (Unwind(failure, from, Kind.{Id(production)}, at, children))");
            Open();
            Line("throw;");
            Close();
            Line();
            // A level that read only the next leaves what that read in its place. The views aren't
            // there yet when Lines reads the productions, and what it looks for doesn't need them.
            Line(_views?.LevelOf(production) != null
                ? $"into.Add(children.Count == 1 ? children[0] : Make(Kind.{Id(production)}, children, from));"
                : $"into.Add(Make(Kind.{Id(production)}, children, from));");
            Close();
            Line();
        }

        /// <summary>The code that reads <paramref name="node"/> into <c>children</c>.</summary>
        private void Code(GrammarNode node, Context context, bool top = false)
        {
            var line = !top
                && (node.Value is Alternatives || (node.Value is Reference r && !IsTerminal(r.Name)))
                && IsLine(context.Precede, LineStarts)
                && IsLine(context.Follow, LineEnds);
            if (!line)
            {
                Read(node, context, top);
                return;
            }

            // A line: recover from a failure in it by skipping to its end. A misplaced line may
            // stand before the line that belongs here: then try that on the next line, unless
            // the next line starts what follows.
            if (node.Value is Reference reference)
            {
                _lineProductions.Add(reference.Name);
                if (!_lineTargets.TryGetValue(context.Production, out var targets))
                {
                    _lineTargets[context.Production] = targets = new List<string>();
                }

                if (!targets.Contains(reference.Name))
                {
                    targets.Add(reference.Name);
                }

                if (context.AtStart)
                {
                    _startsWithLine.Add(context.Production);
                }
            }

            // The next line starts what follows: a newline, and a token that can follow.
            var follows = Matching(_analysis.FollowOf(context.Tail, context.Rule, 2)
                .Select(GrammarAnalysis.Split)
                .Where(x => x.Length > 0 && x[0] == Newline)
                .ToList(), 0);
            var n = ++_fresh;
            Line("{");
            _indent++;
            Line($"var from{n} = _pos;");
            Line($"var mark{n} = children.Count;");
            Line($"var depth{n} = _depth;");
            Line("while (true)");
            Open();
            Line("try");
            Open();
            Read(node, context, top);
            Close();
            Line("catch (Failure failure)");
            Open();
            // The line is still to be read after a misplaced one: the next line at its indentation
            // may be it, unless that line starts what follows. After a line that didn't read, the
            // lines that follow read the next line, if any lines follow.
            Line(follows == "false"
                ? $"Recover(failure, children, from{n}, mark{n}, depth{n}, Kind.{Id(context.Production)});"
                : $"var misplaced{n} = Recover(failure, children, from{n}, mark{n}, depth{n}, Kind.{Id(context.Production)});");
            Line(follows == "false"
                ? $"if (!At(0, {Quote(Newline)}) || _depth != depth{n})"
                : $"if (!misplaced{n} || !At(0, {Quote(Newline)}) || _depth != depth{n} || {follows})");
            Open();
            Line("break;");
            Close();
            Line($"children.Add(new Leaf(Advance(), {Quote(Newline)}));");
            Line($"from{n} = _pos;");
            Line($"mark{n} = children.Count;");
            Line("continue;");
            Close();
            Line($"EndLine(children, from{n}, mark{n}, depth{n});");
            Line("break;");
            Close();
            _indent--;
            Line("}");
        }

        /// <summary>A test that the input starts with one of <paramref name="sequences"/>.</summary>
        private static string Matching(List<ImmutableArray<string>> sequences, int depth)
        {
            var tests = new List<string>();
            foreach (var group in sequences.Where(x => x.Length > depth).GroupBy(x => x[depth], StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var test = $"At({depth}, {Quote(group.Key)})";
                tests.Add(group.Any(x => x.Length == depth + 1) ? test : $"({test} && ({Matching(group.ToList(), depth + 1)}))");
            }

            return tests.Count == 0 ? "false" : string.Join(" || ", tests);
        }

        private void Read(GrammarNode node, Context context, bool top)
        {
            switch (node)
            {
                case Literal l:
                    Line($"Expect(children, {Quote(Symbol(l))}, Position.{Place(node)});");
                    break;

                case Reference { Name: Newline } r:
                {
                    // At the end of a block, what was missing is what comes after the NEWLINE.
                    var after = context.After.Where(w => w is not TokenWant { Symbol: Newline or Dedent or GrammarAnalysis.EndOfFile }).ToList();
                    if (after.Count > 0)
                    {
                        WantsLambda($"Expect(children, {Quote(r.Name)}, Position.{Place(node)}, ", after, ");");
                    }
                    else
                    {
                        Line($"Expect(children, {Quote(r.Name)}, Position.{Place(node)});");
                    }

                    break;
                }

                case Reference r when IsTerminal(r.Name):
                    // Inside a KeywordsAllowedAs production, a keyword can stand for the terminal.
                    var keywords = _allowed.ContainsKey(GrammarAnalysis.ScopedKey(context.Production, r.Name)) ? ", keywords: true" : "";
                    Line($"Expect(children, {Quote(r.Name)}, Position.{Place(node)}{keywords});");
                    break;

                case Reference r when Recursions.Contains((context.Production, r.Name)):
                    Line($"Nest(Position.{Place(node)});");
                    Line("try");
                    Open();
                    Line($"Parse_{r.Name}(children, Position.{Place(node)});");
                    Close();
                    Line("finally");
                    Open();
                    Line("_nesting--;");
                    Close();
                    break;

                case Reference r:
                    Line($"Parse_{r.Name}(children, Position.{Place(node)});");
                    break;

                case Sequence s:
                {
                    var items = s.Items;
                    var contexts = Enumerable.Range(0, items.Length).Select(i => ItemContext(s, i, context)).ToList();
                    var i = 0;
                    var header = HeaderEnd(s);
                    if (header > 0)
                    {
                        Header(s, header, contexts);
                        i = header;
                    }

                    while (i < items.Length)
                    {
                        var dedent = IsToken(items[i], Indent) ? Enumerable.Range(i + 1, items.Length - i - 1).FirstOrDefault(m => IsToken(items[m], Dedent)) : 0;
                        Code(items[i], contexts[i]);
                        if (dedent > i + 1)
                        {
                            Block(s, i + 1, dedent, contexts);
                            i = dedent;
                        }
                        else
                        {
                            i++;
                        }
                    }

                    break;
                }

                case Alternatives a:
                {
                    var rule = _analysis.RuleOf(node);
                    var nullable = a.Options.FirstOrDefault(o => IsNullable(o));
                    var keyword = "if";
                    for (var i = 0; i < a.Options.Length; i++)
                    {
                        if (a.Options[i].Value == nullable.Value && nullable.Value != null)
                        {
                            continue;
                        }

                        Line($"{keyword} ({Predict(rule, i)})");
                        Open();
                        Code(a.Options[i], context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                        Close();
                        keyword = "else if";
                    }

                    Line("else");
                    Open();
                    if (nullable.Value != null)
                    {
                        Code(nullable, context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                    }
                    else
                    {
                        // An option that is one token reads it when the token after it fits no
                        // option: the line goes wrong after that token, and says so there.
                        var single = a.Options
                            .Select((o, i) => (Option: o, Token: SingleToken(o), Index: i))
                            .Where(x => x.Token != null && Predict(rule, x.Index) != $"At(0, {Quote(x.Token)})")
                            .GroupBy(x => x.Token!, StringComparer.Ordinal)
                            .Select(g => (g.First().Option, g.First().Token))
                            .ToList();
                        foreach (var (option, token) in single)
                        {
                            Line($"if (At(0, {Quote(token!)}))");
                            Open();
                            Code(option, context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                            Close();
                            Line("else");
                            Open();
                        }

                        // When options share a first token and it is here, the mistake is the token after it,
                        // before a line no option starts is read as a headed option.
                        foreach (var (token, next) in SecondTokens(a).Where(x => single.All(y => y.Token != x.Token)))
                        {
                            Line($"if (At(0, {Quote(token)}))");
                            Open();
                            WantsLambda($"throw new Failure(_pos + 1, Position.{Place(node)}, Join(", next, "));");
                            Close();
                        }

                        // A token on the line that no option starts with: when one option is a line
                        // and a block under it, its line is wrong and its block is still read.
                        var headed = a.Options.Where(o => o.Value is Sequence s && HeaderEnd(s) > 0 && !IsNullable(o)).ToList();
                        if (headed.Count == 1)
                        {
                            Line($"if (!(At(0, {Quote(Newline)}) || At(0, {Quote(Indent)}) || At(0, {Quote(Dedent)}) || IsEnd(Peek(0))))");
                            Open();
                            Code(headed[0], context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                            Close();
                            Line("else");
                            Open();
                        }

                        WantsLambda(
                            $"throw new Failure(_pos, Position.{Place(node)}, ExpectedLabel(Position.{Place(node)}) ?? Join(",
                            a.Options.SelectMany(o => Expected(o)),
                            "));");
                        if (headed.Count == 1)
                        {
                            Close();
                        }

                        foreach (var _ in single)
                        {
                            Close();
                        }
                    }

                    Close();
                    break;
                }

                case Optional o:
                    Line($"if ({Predict(_analysis.RuleOf(node), 0)})");
                    Open();
                    Code(o.Item, context with { Rule = _analysis.RuleOf(node), Tail = ImmutableArray<string>.Empty });
                    Close();
                    break;

                case Repeat r:
                {
                    var rule = _analysis.RuleOf(node);
                    var (last, _) = _analysis.LastOf(Symbols(r.Item));
                    var follow = FirstTokens(_analysis.FirstOf(Symbols(r.Item)));
                    follow.Remove("");
                    var item = context with
                    {
                        Precede = new HashSet<string>(context.Precede.Concat(last), StringComparer.Ordinal),
                        Follow = new HashSet<string>(context.Follow.Concat(follow), StringComparer.Ordinal),
                        After = Expected(r.Item).Concat(context.After).ToList(),
                        Rule = rule,
                        Tail = ImmutableArray.Create(rule),
                    };
                    if (r.AtLeastOnce)
                    {
                        Code(r.Item, item with { Rule = context.Rule, Tail = context.Tail.Insert(0, rule) });
                    }

                    var n = ++_fresh;
                    Line("while (true)");
                    Open();
                    Line($"var before{n} = _pos;");
                    Line($"if ({Predict(rule, 0)})");
                    Open();
                    Code(r.Item, item);
                    Close();

                    // A list of lines, NEWLINE X: a line that no X starts, and that doesn't start
                    // what follows the list, is a bad line of the list.
                    if (r.Item.Value is Sequence { Items.Length: 2 } lines
                        && lines.Items[0].Value is Reference { Name: Newline })
                    {
                        var next = _analysis.FollowOf(_analysis.RuleNamed(rule).Options[1].Symbols, rule, 2)
                            .Select(GrammarAnalysis.Split)
                            .Where(s => s.Length == 2 && s[0] == Newline)
                            .Select(s => s[1])
                            .Distinct(StringComparer.Ordinal)
                            .OrderBy(s => s, StringComparer.Ordinal)
                            .ToImmutableArray();
                        var expected = Expected(lines.Items[1]).Concat(next.Length > 0 ? new Want[] { new SortedWant(next) } : Array.Empty<Want>());
                        Line($"else if (At(0, {Quote(Newline)}) && !({Predict(rule, 1)}))");
                        Open();
                        WantsLambda($"BadLine(children, Position.{Place(lines.Items[1])}, ", expected, $", Kind.{Id(context.Production)});");
                        Close();
                    }

                    Line("else");
                    Open();
                    Line("break;");
                    Close();
                    Line($"if (_pos == before{n})");
                    Open();
                    Line("break;");
                    Close();
                    Close();
                    break;
                }

                case CharacterClass c:
                    throw new GrammarException($"character class {c.Text} in a syntactic production");

                case Except:
                    throw new GrammarException("'-' in a syntactic production");
            }
        }

        /// <summary>What comes before and after item <paramref name="i"/> of <paramref name="sequence"/>.</summary>
        private Context ItemContext(Sequence sequence, int i, Context context)
        {
            var before = sequence.Items.Take(i).SelectMany(x => Symbols(x)).ToList();
            var after = sequence.Items.Skip(i + 1).SelectMany(x => Symbols(x)).ToImmutableArray();
            var (last, nullableBefore) = _analysis.LastOf(before);
            if (nullableBefore)
            {
                last.UnionWith(context.Precede);
            }

            var follow = FirstTokens(_analysis.FirstOf(after));
            var labels = ExpectedItems(sequence.Items.Skip(i + 1));
            if (follow.Remove(""))
            {
                follow.UnionWith(context.Follow);
                labels.AddRange(context.After);
            }

            return context with { Precede = last, Follow = follow, After = labels, Tail = after.AddRange(context.Tail), AtStart = context.AtStart && nullableBefore };
        }

        private bool IsToken(GrammarNode node, string terminal) => node.Value is Reference r && r.Name == terminal && IsTerminal(terminal);

        /// <summary>
        /// Where the first part of a line ends: at the first item after the first that can start
        /// with INDENT, the block indented under the line. 0 when there is none.
        /// </summary>
        private int HeaderEnd(Sequence sequence)
        {
            for (var j = 1; j < sequence.Items.Length; j++)
            {
                if (FirstTokens(_analysis.FirstOf(Symbols(sequence.Items[j]))).Contains(Indent))
                {
                    return j;
                }
            }

            return 0;
        }

        /// <summary>
        /// The first part of a line, up to the block under it: a failure in it skips to the
        /// block, which is still read.
        /// </summary>
        private void Header(Sequence sequence, int end, List<Context> contexts)
        {
            var n = ++_fresh;
            Line("{");
            _indent++;
            Line($"var from{n} = _pos;");
            Line($"var mark{n} = children.Count;");
            Line($"var depth{n} = _depth;");
            Line("try");
            Open();
            for (var i = 0; i < end; i++)
            {
                Code(sequence.Items[i], contexts[i]);
            }

            // When only the block or the end of the line can come next, anything else ends the part.
            var next = contexts[end - 1].Follow;
            if (next.All(t => t == Indent || LineEnds.Contains(t)))
            {
                var item = sequence.Items[end];
                var expected = item.Value is Reference r && !IsTerminal(r.Name) ? $"ExpectedLabel(Position.{Place(item)}) ?? EndOfLine" : "EndOfLine";
                Line($"if (!(At(0, {Quote(Indent)}) || At(0, {Quote(Newline)}) || At(0, {Quote(Dedent)}) || IsEnd(Peek(0))))");
                Open();
                Line($"throw new Failure(_pos, {PositionOf(item)}, {expected});");
                Close();
            }

            Close();
            Line("catch (Failure failure)");
            Open();
            Line($"RecoverPart(failure, children, from{n}, mark{n}, depth{n}, block: false);");
            Close();
            _indent--;
            Line("}");
        }

        /// <summary>The lines of an indented block: a failure no line recovered from skips to the block's end.</summary>
        private void Block(Sequence sequence, int start, int end, List<Context> contexts)
        {
            var n = ++_fresh;
            Line("{");
            _indent++;
            Line($"var from{n} = _pos;");
            Line($"var mark{n} = children.Count;");
            Line($"var depth{n} = _depth;");
            Line("try");
            Open();
            for (var i = start; i < end; i++)
            {
                Code(sequence.Items[i], contexts[i]);
            }

            Close();
            Line("catch (Failure failure)");
            Open();
            Line($"RecoverPart(failure, children, from{n}, mark{n}, depth{n}, block: true);");
            Close();
            _indent--;
            Line("}");
        }

        // ------------------------------------------------------------ lookahead

        /// <summary>
        /// The test for option <paramref name="option"/> of <paramref name="rule"/>: its first
        /// token, then each next token for as long as another option can start the same way.
        /// </summary>
        private string Predict(string rule, int option) => Predict(_analysis.Predict(rule, option), 0);

        /// <summary>The <paramref name="tests"/> of the token at <paramref name="depth"/>, and of the tokens after it.</summary>
        private static string Predict(ImmutableArray<GrammarAnalysis.Test> tests, int depth) =>
            tests.Length == 0
                ? "false"
                : string.Join(" || ", tests.Select(t => t.Then.IsEmpty
                    ? $"At({depth}, {Quote(t.Token)})"
                    : $"(At({depth}, {Quote(t.Token)}) && ({Predict(t.Then, depth + 1)}))"));

        /// <summary>
        /// Tests token <paramref name="depth"/> of the sequences that <paramref name="mine"/> and
        /// <paramref name="others"/> have read the same up to it.
        /// </summary>
        private static string Predict(List<ImmutableArray<string>> mine, List<ImmutableArray<string>> others, int depth)
        {
            var tests = new List<string>();
            foreach (var group in mine.Where(s => s.Length > depth).GroupBy(s => s[depth], StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var test = $"At({depth}, {Quote(group.Key)})";
                var rivals = others.Where(s => s.Length > depth && s[depth] == group.Key).ToList();
                if (rivals.Count == 0 || group.Any(s => s.Length == depth + 1))
                {
                    // No other option starts this way, or this sequence ends here: the
                    // analysis found no conflict, so no other one does.
                    tests.Add(test);
                }
                else
                {
                    tests.Add($"({test} && ({Predict(group.ToList(), rivals, depth + 1)}))");
                }
            }

            return tests.Count == 0 ? "false" : string.Join(" || ", tests);
        }

        /// <summary>
        /// What a syntax error says was expected where <paramref name="node"/> starts. The grammar's
        /// <c>ExpectedLabel</c> words each place, production and kind of token, so the parser
        /// puts the words together when it reports the error.
        /// </summary>
        private IEnumerable<Want> Expected(GrammarNode node)
        {
            switch (node)
            {
                case Literal l:
                    return new[] { new ItemWant(Place(node), Symbol(l)) };
                case Reference r when IsTerminal(r.Name):
                    return new[] { new ItemWant(Place(node), r.Name) };
                case Reference r:
                    return new[] { new ProductionWant(Place(node), r.Name) };
                case Sequence s:
                    return ExpectedItems(s.Items);
                case Alternatives a:
                    return new[] { new GroupWant(Place(node), a.Options.SelectMany(o => Expected(o)).ToImmutableArray()) };
                case Optional o:
                    return Expected(o.Item);
                case Repeat r:
                    return Expected(r.Item);
                default:
                    return Array.Empty<Want>();
            }
        }

        private List<Want> ExpectedItems(IEnumerable<GrammarNode> items)
        {
            var result = new List<Want>();
            foreach (var item in items)
            {
                result.AddRange(Expected(item));
                if (!IsNullable(item))
                {
                    break;
                }
            }

            return result;
        }

        /// <summary>The token an option is, when it is one token and nothing else.</summary>
        private string? SingleToken(GrammarNode option) => option.Value switch
        {
            Literal l => Symbol(l),
            Reference r when IsTerminal(r.Name) && r.Name != Newline => r.Name,
            Sequence { Items.Length: 1 } s => SingleToken(s.Items[0]),
            _ => null,
        };

        /// <summary>
        /// For each first token that two or more options start with as a token of their own:
        /// what the options expect after it.
        /// </summary>
        private IEnumerable<(string Token, List<Want> Next)> SecondTokens(Alternatives choice)
        {
            var leads = choice.Options
                .Select(o => (Option: o, Items: o.Value is Sequence s ? s.Items : ImmutableArray.Create(o)))
                .Select(x => (x.Items, Token: x.Items[0].Value switch
                {
                    Literal l => Symbol(l),
                    Reference r when IsTerminal(r.Name) => r.Name,
                    _ => null,
                }, First: FirstTokens(_analysis.FirstOf(Symbols(x.Option)))))
                .ToList();
            foreach (var token in leads.Where(x => x.Token != null).Select(x => x.Token!).Distinct(StringComparer.Ordinal))
            {
                // Every option that can start with the token, a production that starts with it included.
                var options = choice.Options.Where((_, i) => leads[i].First.Contains(token)).ToList();
                if (options.Count < 2)
                {
                    continue;
                }

                var next = options.Select(o => AfterToken(o, token, ImmutableHashSet<string>.Empty)).ToList();
                if (next.Any(n => n == null))
                {
                    continue;
                }

                yield return (token, next.SelectMany(n => n!).ToList());
            }
        }

        /// <summary>
        /// What <paramref name="node"/> expects after it reads <paramref name="token"/> first, or null
        /// when that isn't plain: the token can be the last it reads, or it starts some other way.
        /// </summary>
        private List<Want>? AfterToken(GrammarNode node, string token, ImmutableHashSet<string> within)
        {
            switch (node.Value)
            {
                case Sequence s:
                    var first = AfterToken(s.Items[0], token, within);
                    if (first == null)
                    {
                        return null;
                    }

                    if (first.Count > 0)
                    {
                        return first;
                    }

                    var rest = s.Items.Skip(1).ToList();
                    return rest.Count == 0 || rest.All(IsNullable) ? null : ExpectedItems(rest);
                case Literal l when Symbol(l) == token:
                case Reference r when r.Name == token:
                    // Read the token; a sequence it starts says what comes after it.
                    return new List<Want>();
                case Reference r when !IsTerminal(r.Name) && !within.Contains(r.Name) && _file.Productions.ContainsKey(r.Name):
                    var inner = AfterToken(_file.Productions[r.Name], token, within.Add(r.Name));
                    return inner is { Count: 0 } ? null : inner;
                case Alternatives a:
                    var options = a.Options.Where(o => FirstTokens(_analysis.FirstOf(Symbols(o))).Contains(token)).ToList();
                    var wants = new List<Want>();
                    foreach (var option in options)
                    {
                        var after = AfterToken(option, token, within);
                        if (after is null or { Count: 0 })
                        {
                            return null;
                        }

                        wants.AddRange(after);
                    }

                    return options.Count == 0 ? null : wants;
                default:
                    return null;
            }
        }

        private bool IsTerminal(string name) => _terminals.Contains(name);

        private static string Symbol(Literal literal) => $"'{literal.Text}'";

        private ImmutableArray<string> Symbols(GrammarNode node) => _analysis.SymbolsOf(node);

        private bool IsNullable(GrammarNode node) => node.Value != null && _analysis.LastOf(Symbols(node)).Nullable;

        private static bool IsLine(HashSet<string> tokens, HashSet<string> layout) => tokens.Count > 0 && tokens.All(layout.Contains);

        private static HashSet<string> FirstTokens(IEnumerable<string> sequences) =>
            new HashSet<string>(sequences.Select(s => GrammarAnalysis.Split(s).FirstOrDefault() ?? ""), StringComparer.Ordinal);

        // ------------------------------------------------------------ writing

        private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        private void Open()
        {
            Line("{");
            _indent++;
        }

        /// <summary>Ends a block, without the blank lines that end the last part written into it.</summary>
        private void Close()
        {
            while (_out.Length >= 2 && _out[_out.Length - 1] == '\n' && _out[_out.Length - 2] == '\n')
            {
                _out.Length--;
            }

            _indent--;
            Line("}");
        }

        private void Line(string text = "")
        {
            if (text.Length > 0)
            {
                _out.Append(' ', _indent * 4);
            }

            _out.Append(text).Append('\n');
        }

        private void Lines(string text)
        {
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                Line(line);
            }
        }
    }
}
