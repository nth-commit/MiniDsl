using System.Linq;
using System.Text.Json.Nodes;
using MiniDsl.Yaml;

namespace YamlPlus
{
    /// <summary>
    /// The JSON Schema of a query. MiniDsl.Yaml writes Of, Place and Hooks from query.ebnf: each
    /// section is a property, fields is a mapping of any names, and Unknown, the catch-all, allows no
    /// other key. <see cref="QuerySchemaHooks"/> adds what the grammar doesn't hold.
    /// </summary>
    [GeneratedYamlSchema(typeof(QueryParser))]
    public static partial class QuerySchema
    {
        /// <summary>The schema of a query; given the source a query reads, its fields suggest that source's columns.</summary>
        public static JsonObject For(string? source = null) => Of(new QuerySchemaHooks(source));
    }

    /// <summary>
    /// Descriptions, required sections and value types, which the grammar doesn't hold, and the
    /// sources and columns of <see cref="Schema"/>, which are known only when the schema is built.
    /// </summary>
    public sealed class QuerySchemaHooks : QuerySchema.Hooks
    {
        private readonly string? _source;

        public QuerySchemaHooks(string? source) => _source = source;

        public override string? Describe(QuerySchema.Place place) => place switch
        {
            QuerySchema.Place.Query => "A query: the rows of a source, as fields.",
            QuerySchema.Place.FromSection => "The source the query reads.",
            QuerySchema.Place.FieldsSection => "The query's fields, in order: each a name and an expression. An expression can use the fields above it.",
            QuerySchema.Place.Field => "An expression: a column such as orders.total, a field above, a number, or a call such as percent_change(a, b).",
            QuerySchema.Place.WhereSection => "A condition each row must meet, such as change > 10.",
            QuerySchema.Place.LimitSection => "The most rows the query gives.",
            _ => null,
        };

        public override bool IsRequired(QuerySchema.Place place) =>
            place is QuerySchema.Place.FromSection or QuerySchema.Place.FieldsSection;

        public override JsonObject Value(QuerySchema.Place place, JsonObject schema) => place switch
        {
            QuerySchema.Place.FromSection => new JsonObject { ["enum"] = Strings(Schema.Sources.Keys.OrderBy(s => s)) },
            QuerySchema.Place.LimitSection => new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
            QuerySchema.Place.WhereSection => new JsonObject { ["type"] = "string" },
            QuerySchema.Place.Field when _source != null && Schema.Sources.TryGetValue(_source, out var columns) => new JsonObject
            {
                ["type"] = new JsonArray("string", "number"),
                ["examples"] = Strings(columns.Keys.OrderBy(c => c).Select(c => $"{_source}.{c}")),
            },
            QuerySchema.Place.Field => new JsonObject { ["type"] = new JsonArray("string", "number") },
            _ => schema,
        };

        private static JsonArray Strings(System.Collections.Generic.IEnumerable<string> values) =>
            new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
    }
}
