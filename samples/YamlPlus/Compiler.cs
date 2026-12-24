using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using MiniDsl;
using static YamlPlus.QueryParser;

namespace YamlPlus
{
    /// <summary>
    /// The query's compiler. The query and each field bind on their own. A field reads the fields
    /// it uses with <c>binding.Read</c>, so each binds once, and a field can only use fields
    /// defined above it. The where section must be a comparison.
    /// </summary>
    [GeneratedCompiler(typeof(QueryParser), Binds = typeof(BoundNode), Context = typeof(Fields), BindingUnits = new[] { "Query", "Field" })]
    public static partial class QueryCompiler
    {
        private static partial Fields Prepare(QuerySyntax root) => Fields.Of(root);

        private static partial Bound<BoundNode> Process(BindingUnit unit, Binding binding) => unit switch
        {
            QuerySyntax query => Query(query, binding).Select(bound => (BoundNode)bound),
            FieldSyntax field => Field(field, binding).Select(bound => (BoundNode)bound),
        };

        private static Bound<BoundQuery> Query(QuerySyntax query, Binding binding)
        {
            var fields = binding.Context;
            var source = fields.Source is { } name
                ? Schema.Sources.ContainsKey(name.Text) ? Bound<string>.Of(name.Text) : Bound<string>.Error(name.Span, $"There is no source '{name.Text}'")
                : Bound<string>.Error(query.Node.Span, "The query has no 'from'");
            var bound = Bound.All(fields.All, field => binding.Read<BoundField>(field));
            var filter = query.Sections.Select(s => s.Choice is WhereSectionSyntax where ? where : null).FirstOrDefault(w => w != null) is { } w
                ? Expr(w.Expr, new Scope(fields, w.Node.Span.Start), binding).SelectMany(
                    type => type == ValueType.Bool ? Bound<bool>.Of(true) : Bound<bool>.Error(w.Expr!.Node.Span, $"'where' must be a comparison, but this is a {type}"),
                    (_, filters) => filters)
                : Bound<bool>.Of(false);
            // A Number token is digits, so it always parses.
            int? limit = query.Sections.Select(s => s.Choice is LimitSectionSyntax l ? l.Number : null).FirstOrDefault(n => n != null) is { } number
                ? int.Parse(number.Text, System.Globalization.CultureInfo.InvariantCulture)
                : null;
            var unknown = Bound.All(
                query.Sections.Select(s => s.Choice is UnknownSyntax u ? u : null).OfType<UnknownSyntax>(),
                key => Bound<bool>.Error(key.Name!.Span, Unknown(key.Name.Text)));
            // The parts are independent: Zip keeps the errors of each.
            return source
                .Zip(bound, (s, f) => (Source: s, Fields: f))
                .Zip(filter, (parts, filters) => new BoundQuery(parts.Source, parts.Fields.ToImmutableArray(), filters, limit))
                .Zip(unknown, (q, _) => q);
        }

        private static readonly string[] SectionKeys = { "from", "fields", "where", "limit" };

        /// <summary>What a key that isn't a section says, with the section it is closest to.</summary>
        private static string Unknown(string key) => $"Unknown section '{key}'" + Suggest(key, SectionKeys);

        /// <summary>". Did you mean 'x'?", for the name <paramref name="text"/> is closest to, if one is a letter or two away; or nothing.</summary>
        private static string Suggest(string text, IEnumerable<string> names)
        {
            var closest = names.Where(n => n != text).OrderBy(n => Distance(text, n)).FirstOrDefault();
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
                    row[j] = System.Math.Min(System.Math.Min(row[j] + 1, row[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                    previous = current;
                }
            }

            return row[b.Length];
        }

        private static Bound<BoundField> Field(FieldSyntax field, Binding binding) =>
            from name in Bound.From(field.Name?.Text)
            from type in Expr(field.Expr, new Scope(binding.Context, field.Node.Span.Start), binding)
            select new BoundField(name, type);

        // A comparison of two numbers is a Bool.
        private static Bound<ValueType> Expr(ExprSyntax? expr, Scope scope, Binding binding)
        {
            if (expr == null)
            {
                return Bound<ValueType>.Failed;
            }

            var sums = expr.Sums;
            if (sums.Count == 1)
            {
                return Sum(sums[0], scope, binding);
            }

            return Numeric(sums[0], scope, binding).Zip(Numeric(sums[1], scope, binding), (_, _) => ValueType.Bool);
        }

        private static Bound<ValueType> Numeric(SumSyntax sum, Scope scope, Binding binding) =>
            Sum(sum, scope, binding).SelectMany(
                type => type == ValueType.Number ? Bound<ValueType>.Of(type) : Bound<ValueType>.Error(sum.Node.Span, $"Expected a Number, but this is a {type}"),
                (_, type) => type);

        // A sum of more than one atom adds numbers.
        private static Bound<ValueType> Sum(SumSyntax sum, Scope scope, Binding binding)
        {
            var atoms = sum.Atoms;
            if (atoms.Count == 1)
            {
                return Atom(atoms[0], scope, binding);
            }

            return Bound.All(atoms, atom => Atom(atom, scope, binding).SelectMany(
                    type => type == ValueType.Number ? Bound<ValueType>.Of(type) : Bound<ValueType>.Error(atom.Node.Span, $"Only numbers add, but this is a {type}"),
                    (_, type) => type))
                .Select(_ => ValueType.Number);
        }

        private static Bound<ValueType> Atom(AtomSyntax atom, Scope scope, Binding binding) =>
            atom.Number != null ? Bound<ValueType>.Of(ValueType.Number)
            : atom.Path is { } path ? atom.Call is { } call ? Call(path, call, scope, binding) : Path(path, scope, binding)
            : Bound<ValueType>.Failed;

        /// <summary>
        /// A name alone is a field above this one, which it reads. A source and a column, such as
        /// <c>orders.total</c>, is a column of the query's source.
        /// </summary>
        private static Bound<ValueType> Path(PathSyntax path, Scope scope, Binding binding)
        {
            var names = path.Names;
            if (names.Count == 1)
            {
                var name = names[0];
                return scope.Field(name.Text) is { } field ? binding.Read<BoundField>(field, name.Span).Select(bound => bound.Type)
                    : scope.IsDefinedBelow(name.Text) ? Bound<ValueType>.Error(name.Span, $"'{name.Text}' is defined below; define it before using it")
                    : Bound<ValueType>.Error(name.Span, $"There is no field '{name.Text}'" + Suggest(name.Text, scope.Above));
            }

            if (names.Count == 2 && scope.Fields.Source?.Text == names[0].Text && Schema.Sources.TryGetValue(names[0].Text, out var columns))
            {
                return columns.TryGetValue(names[1].Text, out var type)
                    ? Bound<ValueType>.Of(type)
                    : Bound<ValueType>.Error(names[1].Span, $"'{names[0].Text}' has no column '{names[1].Text}'" + Suggest(names[1].Text, columns.Keys));
            }

            return Bound<ValueType>.Error(path.Node.Span, $"'{string.Join(".", names.Select(n => n.Text))}' isn't a field or a column of the source");
        }

        private static readonly ImmutableDictionary<string, int> Functions = ImmutableDictionary<string, int>.Empty
            .Add("percent_change", 2)
            .Add("abs", 1);

        /// <summary>A function of numbers, which gives a number.</summary>
        private static Bound<ValueType> Call(PathSyntax path, CallSyntax call, Scope scope, Binding binding)
        {
            var name = string.Join(".", path.Names.Select(n => n.Text));
            if (!Functions.TryGetValue(name, out var arity))
            {
                return Bound<ValueType>.Error(path.Node.Span, $"There is no function '{name}'" + Suggest(name, Functions.Keys));
            }

            var arguments = Bound.All(call.Exprs, expr => Expr(expr, scope, binding).SelectMany(
                type => type == ValueType.Number ? Bound<ValueType>.Of(type) : Bound<ValueType>.Error(expr.Node.Span, $"'{name}' takes numbers, but this is a {type}"),
                (_, type) => type));
            return call.Exprs.Count == arity
                ? arguments.Select(_ => ValueType.Number)
                : Bound<ValueType>.Error(call.Node.Span, $"'{name}' takes {arity} argument{(arity == 1 ? "" : "s")}, but has {call.Exprs.Count}");
        }
    }

    /// <summary>The query's source and its fields, found before anything binds.</summary>
    public sealed class Fields
    {
        private Fields(NameToken? source, ImmutableArray<FieldSyntax> all)
        {
            Source = source;
            All = all;
        }

        /// <summary>The name in the query's 'from' section, if it has one.</summary>
        public NameToken? Source { get; }

        /// <summary>Every field, in the order of the text.</summary>
        public ImmutableArray<FieldSyntax> All { get; }

        public static Fields Of(QuerySyntax query)
        {
            var from = query.Sections.Select(s => s.Choice is FromSectionSyntax f ? f.Name : null).FirstOrDefault(n => n != null);
            var fields = query.Sections.SelectMany(s => s.Choice is FieldsSectionSyntax f ? f.Fields : Enumerable.Empty<FieldSyntax>());
            return new Fields(from, fields.ToImmutableArray());
        }
    }

    /// <summary>What an expression at <see cref="At"/> sees: the fields defined above it.</summary>
    public sealed record Scope(Fields Fields, int At)
    {
        /// <summary>The last field named <paramref name="name"/> above <see cref="At"/>, if there is one.</summary>
        public FieldSyntax? Field(string name) =>
            Fields.All.LastOrDefault(f => f.Name?.Text == name && f.Node.Span.Start < At);

        /// <summary>The names of the fields above <see cref="At"/>.</summary>
        public IEnumerable<string> Above =>
            Fields.All.Where(f => f.Node.Span.Start < At && f.Name != null).Select(f => f.Name!.Text);

        public bool IsDefinedBelow(string name) =>
            Fields.All.Any(f => f.Name?.Text == name && f.Node.Span.Start >= At);
    }
}
