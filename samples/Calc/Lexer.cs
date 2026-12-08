using MiniDsl;

namespace Calc
{
    /// <summary>
    /// The calculator's lexer: the token types for calc.ebnf, and Lex, which the generator writes
    /// from the grammar's Name and Number. <see cref="CalcParser"/> parses its tokens.
    /// </summary>
    [GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
    public static partial class CalcLexer
    {
    }
}
