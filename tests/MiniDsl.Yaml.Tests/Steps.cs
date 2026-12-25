using MiniDsl;

namespace MiniDsl.Yaml.Tests
{
    [GeneratedYamlLexer("steps.ebnf", ExtraTerminals = new[] { "KEY", "Word" })]
    public static partial class StepsLexer
    {
    }

    // A keyword can be a name of a field or a param, and any key or value Unknown reads.
    [GeneratedParser(typeof(StepsLexer), KeywordsAllowedAs = new[] { "Unknown", "Item", "Value", "Param", "Field", "Group" }, Starts = new[] { "Query", "ReportDoc" })]
    public static partial class StepsParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(StepsLexer.Token token) => null;
    }

    /// <summary>A step has one input; a param has a default or a value, or neither.</summary>
    [GeneratedYamlSchema(typeof(StepsParser))]
    [ExclusiveKeys("StepEntry", "source", "step", "join", Required = true)]
    [ExclusiveKeys("ParamKey", "default", "value")]
    public static partial class StepsSchema
    {
    }

    /// <summary>StepsSchema with a second group on a step: a step sorts or groups, not both.</summary>
    [GeneratedYamlSchema(typeof(StepsParser))]
    [ExclusiveKeys("StepEntry", "source", "step", "join", Required = true)]
    [ExclusiveKeys("StepEntry", "group_by", "sort")]
    public static partial class StepsTwoGroupsSchema
    {
    }
}
