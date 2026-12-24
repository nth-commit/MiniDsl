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

#pragma warning disable CS8524
        private static partial string ExtensionOf(Start start) => start switch
        {
            Start.TaskDoc => ".task.yaml",
            Start.PlanDoc => ".plan.yaml",
        };
#pragma warning restore CS8524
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
