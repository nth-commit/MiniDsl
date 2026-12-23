using System;
using System.Collections.Immutable;
using System.Linq;
using MiniDsl;
using static Calc.CalcParser;

namespace Calc
{
    /// <summary>
    /// The calculator's compiler, which binds the program and each statement of
    /// <see cref="CalcParser"/>'s trees to a <see cref="BoundNode"/>. <see cref="Process"/> is a
    /// switch over the two kinds of <see cref="BindingUnit"/>, which the generated
    /// <see cref="Binding"/> calls once for each unit it binds. The program reads each print, and a
    /// print reads the lets it uses, so a let nothing uses doesn't bind unless the compile sweeps.
    /// Expressions bind inside their statement.
    /// </summary>
    /// <remarks>
    /// The functions are static and keep no state. Errors are values: each comes back in a
    /// <see cref="Bound{T}"/>, and the <see cref="Binding"/> remembers each node's result.
    /// </remarks>
    [GeneratedCompiler(typeof(CalcParser), Binds = typeof(BoundNode), Context = typeof(Scopes), BindingUnits = new[] { "Program", "Statement" })]
    public static partial class CalcCompiler
    {
        private static partial Scopes Prepare(ProgramSyntax root) => Scopes.Of(root);

        private static partial Bound<BoundNode> Process(BindingUnit unit, Binding binding) => unit switch
        {
            ProgramSyntax program => Program(program, binding).Select(bound => (BoundNode)bound),
            StatementSyntax statement => Statement(statement, binding.Context[statement], binding).Select(bound => (BoundNode)bound),
        };

        /// <summary>What each print prints, in order: it reads each print, and nothing else.</summary>
        private static Bound<BoundProgram> Program(ProgramSyntax program, Binding binding) =>
            Bound.All(program.Statements.Where(s => s.Choice is PrintStatementSyntax), print => binding.Read<BoundPrint>(print))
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
            from value in Expression(assignment.Expression?.Choice, scope, binding)
            from name in Bound.From(assignment.Name?.Text)
            select new BoundLet(name, value);

        private static Bound<BoundPrint> Print(PrintStatementSyntax print, Scope scope, Binding binding) =>
            Expression(print.Expression?.Choice, scope, binding).Select(value => new BoundPrint(value));

        // An expression the parser stopped before is null: it fails, and the parser reported it.
        private static Bound<int> Expression(ExpressionChoice? expression, Scope scope, Binding binding) => expression switch
        {
            ExpressionOperationSyntax operation => Operation(operation, scope, binding),
            UnarySyntax negation => Expression(negation.Unary, scope, binding).SelectMany(value => Held(-(long)value, negation.Node.Span)),
            PrimarySyntax primary => Primary(primary, scope, binding),
            null => Bound<int>.Failed,
        };

        /// <summary>
        /// Operators of one level, from the left: <c>8 - 3 - 2</c> is 3. The grammar puts products
        /// inside sums, so an operand of + or - can be an operation of its own. Zip keeps the errors
        /// of both operands.
        /// </summary>
        private static Bound<int> Operation(ExpressionOperationSyntax operation, Scope scope, Binding binding) =>
            operation.Rest.Aggregate(
                Expression(operation.First, scope, binding),
                (left, part) => left
                    .Zip(Expression(part.Operand, scope, binding), (a, b) => (Left: a, Right: b))
                    .SelectMany(values => Apply(part, values.Left, values.Right)));

        private static Bound<int> Apply(ExpressionOperationPart part, long left, long right) => part.Operator switch
        {
            ExpressionOperator.Plus => Held(left + right, part.OperatorSpan),
            ExpressionOperator.Minus => Held(left - right, part.OperatorSpan),
            ExpressionOperator.Asterisk => Held(left * right, part.OperatorSpan),
            ExpressionOperator.Slash => right == 0
                ? Bound<int>.Error(part.OperatorSpan, "Can't divide by zero")
                : Held(left / right, part.OperatorSpan),
            _ => throw new InvalidOperationException($"{part.Operator} isn't an operator of the grammar"),
        };

        private static Bound<int> Held(long value, CalcLexer.Span span) =>
            value is >= int.MinValue and <= int.MaxValue
                ? Bound<int>.Of((int)value)
                : Bound<int>.Error(span, $"{value} isn't a number Calc can hold");

        private static Bound<int> Primary(PrimarySyntax primary, Scope scope, Binding binding) => primary.Choice switch
        {
            NumberToken number => int.TryParse(number.Text, out var value)
                ? Bound<int>.Of(value)
                : Bound<int>.Error(number.Span, $"'{number.Text}' isn't a number Calc can hold"),
            NameToken name => Variable(name, scope, binding),
            GroupPrimarySyntax group => Expression(group.Expression?.Choice, scope, binding),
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
