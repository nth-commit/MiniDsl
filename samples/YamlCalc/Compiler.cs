using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using MiniDsl;
using static YamlCalc.CalcParser;

namespace YamlCalc
{
    /// <summary>
    /// The calculation's compiler. The calculation, each param and each let bind on their own. An
    /// expression reads the params and lets it uses with <c>binding.Read</c>, so each binds once.
    /// A let can use any param, and the lets above it; a print can use any param or let.
    /// </summary>
    [GeneratedCompiler(typeof(CalcParser), Binds = typeof(BoundNode), Context = typeof(Names), BindingUnits = new[] { "Calc", "ParamEntry", "LetEntry" })]
    public static partial class CalcCompiler
    {
        private static partial Names Prepare(CalcSyntax root) => Names.Of(root);

        private static partial Bound<BoundNode> Process(BindingUnit unit, Binding binding) => unit switch
        {
            CalcSyntax calc => Calc(calc, binding).Select(bound => (BoundNode)bound),
            ParamEntrySyntax param => Param(param).Select(bound => (BoundNode)bound),
            LetEntrySyntax let => Let(let, binding).Select(bound => (BoundNode)bound),
        };

        private static Bound<BoundCalc> Calc(CalcSyntax calc, Binding binding)
        {
            var names = binding.Context;
            var parameters = Bound.All(names.Params, param => binding.Read<BoundParam>(param));
            var lets = Bound.All(names.Lets, let => binding.Read<BoundLet>(let));
            var prints = Bound.All(
                calc.Print,
                print => Expression(print.Choice, new Scope(names, int.MaxValue), binding)
                    .Select(value => new BoundPrint(print.Node.Span.Start, print.Node.Span.Length, value)));

            // The parts are independent: Zip keeps the errors of each.
            return parameters
                .Zip(lets, (p, l) => (Params: p, Lets: l))
                .Zip(prints, (parts, p) => new BoundCalc(parts.Params.ToImmutableArray(), parts.Lets.ToImmutableArray(), p.ToImmutableArray()));
        }

        /// <summary>A param: its type, which the schema says it must have, and its default, which must be of that type.</summary>
        private static Bound<BoundParam> Param(ParamEntrySyntax param) =>
            from name in Bound.From(param.Name?.Text)
            from type in Bound.From(param.Value?.Type?.Value)
            from value in param.Value?.Default is { } given ? Default(given, type).Select(v => new Given(v)) : Bound<Given>.Of(new Given(null))
            select new BoundParam(name, type, value.Value);

        /// <summary>
        /// A default of the param's type: a number for a number, a whole number for an integer, and
        /// anything for text. The schema can't check one key's value against another's.
        /// </summary>
        private static Bound<object> Default(ScalarToken value, ParamType type)
        {
            if (type == ParamType.Text)
            {
                return Bound<object>.Of(value.Text);
            }

            return double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                && double.IsFinite(number)
                && (type == ParamType.Number || number == Math.Floor(number))
                ? Bound<object>.Of(number)
                : Bound<object>.Error(value.Span, $"'{value.Text}' isn't {(type == ParamType.Integer ? "an integer" : "a number")}");
        }

        // A let's own name isn't in its scope, so a let can't use itself. `let` is a keyword in a
        // query, so the parameter is `assignment`.
        private static Bound<BoundLet> Let(LetEntrySyntax assignment, Binding binding) =>
            from name in Bound.From(assignment.Name?.Text)
            from value in Expression(assignment.Value?.Choice, new Scope(binding.Context, assignment.Node.Span.Start), binding)
            select new BoundLet(name, value);

        // An expression the parser stopped before is null: it fails, and the parser reported it.
        private static Bound<BoundExpression> Expression(ExpressionChoice? expression, Scope scope, Binding binding) => expression switch
        {
            ExpressionOperationSyntax operation => Operation(operation, scope, binding),
            UnarySyntax negation => Numbers(Expression(negation.Unary, scope, binding), negation.Node.Span, "negate")
                .Select(value => Number(values => -(double)value.Evaluate(values))),
            AtomSyntax atom => Atom(atom, scope, binding),
            null => Bound<BoundExpression>.Failed,
        };

        /// <summary>Operators of one level, from the left. + joins text when either side is text; the others take numbers.</summary>
        private static Bound<BoundExpression> Operation(ExpressionOperationSyntax operation, Scope scope, Binding binding) =>
            operation.Rest.Aggregate(
                Expression(operation.First, scope, binding),
                (left, part) => part.Operator == ExpressionOperator.Plus
                    ? left.Zip(Expression(part.Operand, scope, binding), Add)
                    : Numbers(left, operation.Node.Span, Verb(part.Operator), skip: true)
                        .Zip(Numbers(Expression(part.Operand, scope, binding), part.Operand?.Node.Span ?? part.OperatorSpan, Verb(part.Operator)), (a, b) => Arithmetic(part.Operator, a, b)));

        private static BoundExpression Add(BoundExpression a, BoundExpression b) =>
            a.Type == ValueType.Text || b.Type == ValueType.Text
                ? new BoundExpression(ValueType.Text, values => BoundCalc.Show(a.Evaluate(values)) + BoundCalc.Show(b.Evaluate(values)))
                : Number(values => (double)a.Evaluate(values) + (double)b.Evaluate(values));

        private static BoundExpression Arithmetic(ExpressionOperator op, BoundExpression a, BoundExpression b) => op switch
        {
            ExpressionOperator.Minus => Number(values => (double)a.Evaluate(values) - (double)b.Evaluate(values)),
            ExpressionOperator.Asterisk => Number(values => (double)a.Evaluate(values) * (double)b.Evaluate(values)),
            ExpressionOperator.Slash => Number(values => (double)a.Evaluate(values) / (double)b.Evaluate(values)),
            _ => throw new InvalidOperationException($"{op} isn't an operator of the grammar"),
        };

        private static string Verb(ExpressionOperator op) => op switch
        {
            ExpressionOperator.Minus => "subtract",
            ExpressionOperator.Asterisk => "multiply",
            _ => "divide",
        };

        /// <summary>
        /// <paramref name="value"/>, which must be a number. With <paramref name="skip"/>, a left
        /// operand that is text isn't reported: an operation reports its right operand, and the
        /// left one when it is the first.
        /// </summary>
        private static Bound<BoundExpression> Numbers(Bound<BoundExpression> value, CalcLexer.Span span, string verb, bool skip = false) =>
            value.SelectMany(
                v => v.Type == ValueType.Number || skip ? Bound<BoundExpression>.Of(v) : Bound<BoundExpression>.Error(span, $"Only numbers {verb}, but this is text"),
                (_, v) => v);

        private static BoundExpression Number(Func<Values, object> evaluate) => new BoundExpression(ValueType.Number, evaluate);

        private static Bound<BoundExpression> Atom(AtomSyntax atom, Scope scope, Binding binding)
        {
            if (atom.Number is { } number)
            {
                var value = double.Parse(number.Text, CultureInfo.InvariantCulture);
                return Bound<BoundExpression>.Of(Number(_ => value));
            }

            if (atom.Text is { } text)
            {
                var value = Unquote(text.Text);
                return Bound<BoundExpression>.Of(new BoundExpression(ValueType.Text, _ => value));
            }

            if (atom.Name is { } name)
            {
                return atom.Call is { } call ? Call(name, call, scope, binding) : Name(name, scope, binding);
            }

            return Expression(atom.Expression?.Choice, scope, binding);
        }

        /// <summary>A name's value: a param, or a let above. It reads the one it names, which binds it now if nothing has.</summary>
        private static Bound<BoundExpression> Name(NameToken name, Scope scope, Binding binding)
        {
            var text = name.Text;
            if (scope.Let(text) is { } let)
            {
                return binding.Read<BoundLet>(let, name.Span).Select(bound => new BoundExpression(bound.Value.Type, values => values[text]));
            }

            if (scope.Param(text) is { } param)
            {
                return binding.Read<BoundParam>(param, name.Span).Select(bound => new BoundExpression(bound.ValueType, values => values[text]));
            }

            return scope.IsDefinedBelow(text)
                ? Bound<BoundExpression>.Error(name.Span, $"'{text}' is defined below; define it before using it")
                : Bound<BoundExpression>.Error(name.Span, $"There is no param or value '{text}'" + Suggest(text, scope.Visible));
        }

        private static readonly ImmutableDictionary<string, (int Arity, Func<double[], double> Apply)> Functions =
            ImmutableDictionary<string, (int, Func<double[], double>)>.Empty
                .Add("abs", (1, a => Math.Abs(a[0])))
                .Add("max", (2, a => Math.Max(a[0], a[1])))
                .Add("min", (2, a => Math.Min(a[0], a[1])))
                .Add("pow", (2, a => Math.Pow(a[0], a[1])))
                .Add("round", (2, a => Math.Round(a[0], (int)a[1], MidpointRounding.AwayFromZero)));

        /// <summary>A function of numbers, which gives a number.</summary>
        private static Bound<BoundExpression> Call(NameToken name, CallSyntax call, Scope scope, Binding binding)
        {
            if (!Functions.TryGetValue(name.Text, out var function))
            {
                return Bound<BoundExpression>.Error(name.Span, $"There is no function '{name.Text}'" + Suggest(name.Text, Functions.Keys));
            }

            var arguments = Bound.All(call.Expressions, e => Expression(e.Choice, scope, binding).SelectMany(
                v => v.Type == ValueType.Number ? Bound<BoundExpression>.Of(v) : Bound<BoundExpression>.Error(e.Node.Span, $"'{name.Text}' takes numbers, but this is text"),
                (_, v) => v));
            if (call.Expressions.Count != function.Arity)
            {
                return Bound<BoundExpression>.Error(call.Node.Span, $"'{name.Text}' takes {function.Arity} argument{(function.Arity == 1 ? "" : "s")}, but has {call.Expressions.Count}");
            }

            return arguments.Select(args => Number(values => function.Apply(args.Select(a => (double)a.Evaluate(values)).ToArray())));
        }

        /// <summary>". Did you mean 'x'?", for the name <paramref name="text"/> is closest to, if one is a letter or two away; or nothing.</summary>
        private static string Suggest(string text, IEnumerable<string> names)
        {
            var closest = names.Where(n => n != text).OrderBy(n => Distance(text, n)).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault();
            return closest != null && Distance(text, closest) <= 2 ? $". Did you mean '{closest}'?" : "";
        }

        private static int Distance(string a, string b)
        {
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (var i = 1; i <= a.Length; i++)
            {
                var previous = row[0];
                row[0] = i;
                for (var j = 1; j <= b.Length; j++)
                {
                    var current = row[j];
                    row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                    previous = current;
                }
            }

            return row[b.Length];
        }

        /// <summary>A param's default, or null for none.</summary>
        private sealed record Given(object? Value);

        private static string Unquote(string text) => text.Substring(1, text.Length - 2);
    }

    /// <summary>The calculation's params and lets, found before anything binds.</summary>
    public sealed class Names
    {
        private Names(ImmutableArray<ParamEntrySyntax> parameters, ImmutableArray<LetEntrySyntax> lets)
        {
            Params = parameters;
            Lets = lets;
        }

        /// <summary>Every param, in the order of the text.</summary>
        public ImmutableArray<ParamEntrySyntax> Params { get; }

        /// <summary>Every let, in the order of the text.</summary>
        public ImmutableArray<LetEntrySyntax> Lets { get; }

        public static Names Of(CalcSyntax calc) => new Names(calc.Params.ToImmutableArray(), calc.Let.ToImmutableArray());
    }

    /// <summary>What an expression at <see cref="At"/> sees: every param, and the lets above it.</summary>
    public sealed record Scope(Names Names, int At)
    {
        public ParamEntrySyntax? Param(string name) => Names.Params.FirstOrDefault(p => p.Name?.Text == name);

        /// <summary>The last let named <paramref name="name"/> above <see cref="At"/>, if there is one.</summary>
        public LetEntrySyntax? Let(string name) => Names.Lets.LastOrDefault(l => l.Name?.Text == name && l.Node.Span.Start < At);

        public bool IsDefinedBelow(string name) => Names.Lets.Any(l => l.Name?.Text == name && l.Node.Span.Start >= At);

        /// <summary>The names an expression here can use.</summary>
        public IEnumerable<string> Visible =>
            Names.Params.Select(p => p.Name?.Text)
                .Concat(Names.Lets.Where(l => l.Node.Span.Start < At).Select(l => l.Name?.Text))
                .OfType<string>();
    }
}
