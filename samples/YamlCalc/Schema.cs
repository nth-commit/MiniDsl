using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using MiniDsl.Yaml;

namespace YamlCalc
{
    /// <summary>
    /// The JSON Schema of a calculation. MiniDsl.Yaml writes Of, Place and Hooks from calc.ebnf:
    /// each section is a property, params and let are mappings of any names, print is a sequence, and
    /// Unknown, the catch-all, allows no other key. <see cref="CalcSchemaHooks"/> adds what the
    /// grammar doesn't hold.
    /// </summary>
    [GeneratedYamlSchema(typeof(CalcParser))]
    public static partial class CalcSchema
    {
        /// <summary>
        /// The schema of a calculation. Given one, such as the file an editor has open, its expressions
        /// suggest its own params and values, which are known only once it is read.
        /// </summary>
        public static JsonObject For(string? calculation = null)
        {
            var names = calculation is null ? new List<string>() : CalcCompiler.Compile<BoundCalc>(calculation, sweep: true).Value is { } calc
                ? calc.Params.Select(p => p.Name).Concat(calc.Lets.Select(l => l.Name)).ToList()
                : new List<string>();
            return Of(new CalcSchemaHooks(names));
        }
    }

    /// <summary>
    /// Descriptions, the types a param can have, which keys a param needs, what each value holds, and
    /// the names a calculation's expressions can use, which are known only when the schema is built.
    /// </summary>
    public sealed class CalcSchemaHooks : CalcSchema.Hooks
    {
        private readonly IReadOnlyList<string> _names;

        public CalcSchemaHooks(IReadOnlyList<string> names) => _names = names;

        public override string? Describe(CalcSchema.Place place) => place switch
        {
            CalcSchema.Place.Calc => "A calculation: params, the values computed from them, and what to print.",
            CalcSchema.Place.ParamsSection => "The calculation's inputs, by name. A run can set each one.",
            CalcSchema.Place.Param => "A param: its type, and its default.",
            CalcSchema.Place.TypeParamKey => "The param's type.",
            CalcSchema.Place.DefaultParamKey => "The param's value when a run doesn't set it. Without one, a run must set it.",
            CalcSchema.Place.LetsSection => "Values computed from the params, by name, in order. Each can use the params and the values above it.",
            CalcSchema.Place.Let => "An expression: numbers, 'text', names, + - * / and brackets, and the functions abs, max, min, pow and round.",
            CalcSchema.Place.PrintsSection => "What a run prints: an expression each, which can use any param or value.",
            CalcSchema.Place.Print => "An expression to print.",
            _ => null,
        };

        public override bool IsRequired(CalcSchema.Place place) => place == CalcSchema.Place.TypeParamKey;

        public override JsonObject Value(CalcSchema.Place place, JsonObject schema) => place switch
        {
            CalcSchema.Place.TypeParamKey => new JsonObject { ["enum"] = new JsonArray("number", "integer", "text") },
            CalcSchema.Place.DefaultParamKey => new JsonObject { ["type"] = new JsonArray("number", "string") },
            CalcSchema.Place.Let or CalcSchema.Place.Print => Expression(),
            _ => schema,
        };

        /// <summary>An expression: a scalar, with the calculation's names as examples when there are any.</summary>
        private JsonObject Expression()
        {
            var schema = new JsonObject { ["type"] = new JsonArray("string", "number") };
            if (_names.Count > 0)
            {
                schema["examples"] = new JsonArray(_names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
            }

            return schema;
        }
    }
}
