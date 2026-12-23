using System.Collections.Immutable;

namespace YamlQuery
{
    /// <summary>The type of an expression's value.</summary>
    public enum ValueType
    {
        Number,
        Text,
        Bool,
    }

    /// <summary>What a node that binds on its own binds to: the query, or a field.</summary>
    public union BoundNode(BoundQuery, BoundField);

    /// <summary>A query, bound: its source, its fields in order, and whether it filters.</summary>
    public sealed record BoundQuery(string Source, ImmutableArray<BoundField> Fields, bool Filters);

    /// <summary>A field: its name and the type of its expression.</summary>
    public sealed record BoundField(string Name, ValueType Type);

    /// <summary>The sources a query can read, and the type of each column.</summary>
    public static class Schema
    {
        public static readonly ImmutableDictionary<string, ImmutableDictionary<string, ValueType>> Sources =
            ImmutableDictionary<string, ImmutableDictionary<string, ValueType>>.Empty
                .Add("orders", ImmutableDictionary<string, ValueType>.Empty
                    .Add("total", ValueType.Number)
                    .Add("previous_total", ValueType.Number)
                    .Add("status", ValueType.Text));
    }
}
