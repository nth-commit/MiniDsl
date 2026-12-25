using System.Linq;
using System.Text.Json.Nodes;

namespace YamlCalc
{
    /// <summary>The JSON Schema of a calculation, for an editor or an agent: calc.schema.json, which the parser reads by.</summary>
    public static class CalcSchema
    {
        /// <summary>
        /// The schema of a calculation. Given one, such as the file an editor has open, its expressions
        /// suggest its own params and values, which are known only once it is read.
        /// </summary>
        public static JsonObject For(string? calculation = null)
        {
            var schema = JsonNode.Parse(CalcLexer.Schema)!.AsObject();
            if (calculation is not null && CalcCompiler.Compile<BoundCalc>(calculation, sweep: true).Value is { } calc)
            {
                var names = calc.Params.Select(p => p.Name).Concat(calc.Lets.Select(l => l.Name));
                schema["$defs"]!["Expression"]!["examples"] = new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
            }

            return schema;
        }
    }
}
