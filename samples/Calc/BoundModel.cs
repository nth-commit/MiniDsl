using System.Collections.Immutable;

namespace Calc
{
    /// <summary>A program, bound: what each print prints, in order.</summary>
    public sealed record BoundProgram(ImmutableArray<int> Printed);

    /// <summary>What a node that binds on its own binds to: the program, or a statement.</summary>
    public union BoundNode(BoundProgram, BoundStatement);

    public union BoundStatement(BoundLet, BoundPrint);

    /// <summary>`let name = expression`: the name, and the expression's value.</summary>
    public sealed record BoundLet(string Name, int Value);

    /// <summary>`print expression`: the expression's value.</summary>
    public sealed record BoundPrint(int Value);
}
