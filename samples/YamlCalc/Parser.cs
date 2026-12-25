using MiniDsl;

namespace YamlCalc
{
    /// <summary>A calculation's syntax tree: the structure calc.schema.json gives, with calc.ebnf's expressions in it.</summary>
    [GeneratedParser(typeof(CalcLexer), Operators = new[] { "Expression" })]
    public static partial class CalcParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(CalcLexer.Token token) => null;

        /// <summary>The words for what the schema doesn't allow; null for the default ones.</summary>
        private static partial string? ErrorMessage(SchemaError error) => error switch
        {
            UnknownKey { Mapping: Kind.Calc, Facts: var section } => $"Unknown section '{section.Name}'" + Suggest(section.Closest),
            NotOneOf { Type: "ParamType", Facts: var type } => $"Unknown type '{type.Name}'" + Suggest(type.Closest),
            MissingKey { Mapping: Kind.Param, Owner: var param } => $"'{param}' needs a type: number, integer or text",
            _ => null,
        };

        private static string Suggest(string? closest) => closest is null ? "" : $". Did you mean '{closest}'?";
    }
}
