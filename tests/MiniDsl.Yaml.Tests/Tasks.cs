using MiniDsl;

namespace MiniDsl.Yaml.Tests
{
    [GeneratedYamlLexer("tasks.ebnf", ExtraTerminals = new[] { "KEY", "Word" })]
    public static partial class TaskLexer
    {
    }

    [GeneratedParser(typeof(TaskLexer), KeywordsAllowedAs = new[] { "Label", "Step", "Owner", "Misshapen", "Note", "NoteItem" }, Starts = new[] { "TaskDoc", "PlanDoc" })]
    public static partial class TaskParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(TaskLexer.Token token) => null;
    }

    [GeneratedYamlSchema(typeof(TaskParser))]
    public static partial class TaskSchema
    {
    }

    /// <summary>TaskSchema with its definitions named as the grammar's productions.</summary>
    [GeneratedYamlSchema(typeof(TaskParser), DefinitionNames = YamlSchemaNaming.Production)]
    public static partial class TaskProductionSchema
    {
    }
}
