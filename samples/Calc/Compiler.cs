using System.Collections.Immutable;
using System.Linq;
using MiniDsl;
using static Calc.CalcParser;

namespace Calc
{
    /// <summary>
    /// The calculator's compiler, which binds each node of <see cref="CalcParser"/>'s trees to a
    /// <see cref="BoundNode"/>. <see cref="Process"/> is a switch over the views, which the generated
    /// <see cref="Binding"/> calls once for each node it binds. The program reads each print, and a
    /// print reads the lets it uses, so a let nothing uses doesn't bind unless the compile sweeps.
    /// Sums, products and terms bind inside their statement.
    /// </summary>
    /// <remarks>
    /// The functions are static and keep no state. Errors are values: each comes back in a
    /// <see cref="Bound{T}"/>, and the <see cref="Binding"/> remembers each node's result.
    /// </remarks>
    [GeneratedCompiler(typeof(CalcParser), Binds = typeof(BoundNode), Context = typeof(Scopes), Sections = new[] { "Program", "Statement" })]
    public static partial class CalcCompiler
    {
        private static partial Scopes Prepare(ProgramSyntax root) => Scopes.Of(root);

        private static partial Bound<BoundNode> Process(Syntax node, Binding binding) => node switch
        {
            ProgramSyntax program => Program(program, binding).Select(bound => (BoundNode)bound),
            StatementSyntax statement => Statement(statement, binding.Context[statement], binding).Select(bound => (BoundNode)bound),

            // Sums, products and terms bind in their statement. The parser reported error and misplaced lines.
            _ => Bound<BoundNode>.Absent,
        };

        /// <summary>What each print prints, in order: it reads each print, and nothing else.</summary>
        private static Bound<BoundProgram> Program(ProgramSyntax program, Binding binding) =>
            Bound.All(program.Statements.Where(s => s.Choice is PrintStatementSyntax), print => binding.Read<BoundPrint>(print.Node))
                .Select(prints => new BoundProgram(prints.Select(p => p.Value).ToImmutableArray()));

        private static Bound<BoundStatement> Statement(StatementSyntax statement, Scope scope, Binding binding) => statement.Choice switch
        {
            LetStatementSyntax let => Let(let, scope, binding).Select(bound => (BoundStatement)bound),
            PrintStatementSyntax print => Print(print, scope, binding).Select(bound => (BoundStatement)bound),

            // The parser reported the line.
            null => Bound<BoundStatement>.Failed,
        };

        // A let's own name isn't in its scope, so `let x = x + 1` uses the x above it.
        // `let` is a keyword in a query, so the parameter is `assignment`.
        private static Bound<BoundLet> Let(LetStatementSyntax assignment, Scope scope, Binding binding) =>
            from value in Sum(assignment.Sum, scope, binding)
            from name in Bound.From(assignment.Name?.Text)
            select new BoundLet(name, value);

        private static Bound<BoundPrint> Print(PrintStatementSyntax print, Scope scope, Binding binding) =>
            Sum(print.Sum, scope, binding).Select(value => new BoundPrint(value));

        // A sum or term the parser stopped in is null or has no choice: it fails, and the parser reported it.
        // The grammar puts products inside sums, so * comes before +.
        private static Bound<int> Sum(SumSyntax? sum, Scope scope, Binding binding) =>
            sum == null ? Bound<int>.Failed : Bound.All(sum.Products, product => Product(product, scope, binding)).Select(values => values.Sum());

        private static Bound<int> Product(ProductSyntax product, Scope scope, Binding binding) =>
            Bound.All(product.Terms, term => Term(term, scope, binding)).Select(values => values.Aggregate(1, (total, value) => total * value));

        private static Bound<int> Term(TermSyntax term, Scope scope, Binding binding) => term.Choice switch
        {
            NumberToken number => int.TryParse(number.Text, out var value)
                ? Bound<int>.Of(value)
                : Bound<int>.Error(number.Span, $"'{number.Text}' isn't a number Calc can hold"),
            NameToken name => Variable(name, scope, binding),
            null => Bound<int>.Failed,
        };

        /// <summary>
        /// A name's value: it reads the let it refers to, which binds that let now if nothing has,
        /// and gives the name's span, so the compilation keeps the name as a reference to the let.
        /// A failed let fails the name, with no error of its own: the error is the let's. A let
        /// only sees lets above it, so reading one is never a cycle.
        /// </summary>
        private static Bound<int> Variable(NameToken name, Scope scope, Binding binding) =>
            scope.Let(name.Text) is { } let ? binding.Read<BoundLet>(let, name.Span).Select(bound => bound.Value)
            : scope.IsAssigned(name.Text) ? Bound<int>.Error(name.Span, $"'{name.Text}' is assigned below; assign it before using it")
            : Bound<int>.Error(name.Span, $"No variable is named '{name.Text}'");
    }
}
