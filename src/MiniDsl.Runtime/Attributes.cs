using System;

namespace MiniDsl
{
    /// <summary>
    /// Generates a lexer's token types into this partial class for the grammar in the
    /// AdditionalFiles item named <see cref="Grammar"/>: TokenKind and Token, the keywords
    /// and punctuation the grammar quotes, and Matches, which tests a token against a
    /// terminal. The class implements <c>Lex</c>, which turns a text into tokens. A
    /// [GeneratedParser] class takes the lexer, and the grammar with it.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GeneratedLexerAttribute : Attribute
    {
        public GeneratedLexerAttribute(string grammar)
        {
            Grammar = grammar;
        }

        /// <summary>The AdditionalFiles item's file name. Only the lexer names the grammar.</summary>
        public string Grammar { get; }

        /// <summary>
        /// The productions the tokens implement. Each gets a TokenKind member, and the
        /// parser reads a token of that kind for it. NEWLINE, INDENT and
        /// DEDENT are layout tokens (TokenKind Newline, Indent and Dedent): the parser
        /// recovers from a syntax error by skipping to the end of the line.
        /// </summary>
        public string[] Terminals { get; set; } = new string[0];

        /// <summary>
        /// Pairs of brackets, each an opening and a closing character, such as <c>"()"</c>,
        /// inside which a line break is only space: the Lex the generator writes makes no
        /// NEWLINE, INDENT or DEDENT there, so a bracketed expression can span lines. The
        /// grammar quotes each bracket as punctuation.
        /// </summary>
        public string[] Brackets { get; set; } = new string[0];
    }

    /// <summary>
    /// Generates a parser with a typed syntax tree for the grammar of <see cref="Lexer"/>,
    /// which reads the tokens that lexer makes.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GeneratedParserAttribute : Attribute
    {
        public GeneratedParserAttribute(Type lexer)
        {
            Lexer = lexer;
        }

        /// <summary>A [GeneratedLexer] class: the grammar is its, and the parser reads its tokens.</summary>
        public Type Lexer { get; }

        /// <summary>
        /// The most tokens the parser looks ahead to choose between options. Each choice
        /// looks only as far as its options start alike, so most look at one token. A
        /// choice that this many tokens don't decide fails the build (PG003).
        /// </summary>
        public int Lookahead { get; set; } = 4;
    }

    /// <summary>
    /// Generates <c>Compile</c> for the grammar of <see cref="Parser"/>, which runs the whole
    /// process on a text: the lexer's <c>Lex</c>, the parser, then binding with your
    /// <c>Process</c>. It keeps one error per line: a line the lexer couldn't read gets no
    /// syntax errors, and a line with a syntax error gets no semantic errors.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GeneratedCompilerAttribute : Attribute
    {
        public GeneratedCompilerAttribute(Type parser)
        {
            Parser = parser;
        }

        /// <summary>A [GeneratedParser] class: the compiler binds the trees it parses.</summary>
        public Type Parser { get; }

        /// <summary>
        /// What a node binds to, usually a union with a case for each kind of node that
        /// binds on its own. With it, the class implements <c>Process</c>, a switch over
        /// the views that binding calls once for each node, and <c>Compile&lt;T&gt;</c>
        /// binds with it.
        /// </summary>
        public Type? Binds { get; set; }

        /// <summary>
        /// What every node's processor can read, built once from the tree before anything
        /// binds, such as the names the text declares. With it, the class implements
        /// <c>Prepare</c>, and <c>Binding.Context</c> gives what it built. It needs
        /// <see cref="Binds"/>.
        /// </summary>
        public Type? Context { get; set; }

        /// <summary>
        /// What the caller gives <c>Compile&lt;T&gt;</c> from outside the text, such as
        /// options, for <c>Prepare</c> to build <see cref="Context"/> with. It needs
        /// <see cref="Context"/>.
        /// </summary>
        public Type? Input { get; set; }

        /// <summary>
        /// The productions whose nodes bind on their own: the cases of the generated
        /// <c>BindingUnit</c> union, which <c>Process</c> takes and <c>Binding.Read</c>
        /// reads. A sweep reads only these, and looks only inside the nodes that can hold
        /// one. It names the grammar's first production, which a compile binds first.
        /// Without it, every node is a unit, and a sweep reads every node. It needs
        /// <see cref="Binds"/>.
        /// </summary>
        public string[]? BindingUnits { get; set; }
    }
}
