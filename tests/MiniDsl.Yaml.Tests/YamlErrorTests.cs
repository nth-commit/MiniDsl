using System.Collections.Generic;
using System.Linq;
using MiniDsl;

namespace MiniDsl.Yaml.Tests
{
    /// <summary>A plan has a title, and a task or a then, not both.</summary>
    [GeneratedYamlSchema(typeof(TaskParser))]
    [ExclusiveKeys("PlanKey", "title", Required = true)]
    [ExclusiveKeys("PlanKey", "task", "then")]
    public static partial class PlanSchema
    {
    }

    /// <summary>
    /// A compiler of plans whose errors are its own words for each YamlError: Check gives it
    /// MiniDsl.Yaml's key errors, and ErrorOf words each case.
    /// </summary>
    [GeneratedCompiler(typeof(TaskParser), Binds = typeof(string), Context = typeof(YamlKeys), Input = typeof(YamlKeys), Error = typeof(string))]
    public static partial class PlanCompiler
    {
        public static IReadOnlyList<string> Errors(string text) =>
            Compile<string>(text, TaskParser.Start.PlanDoc, PlanSchema.Keys(TaskParser.Start.PlanDoc), sweep: false).Problems.Select(p => $"{p.Stage} {p.Span.Start}: {p.Error}").ToList();

        private static partial YamlKeys Prepare(BindingUnit root, YamlKeys input) => input;

        static partial void Check(string text, BindingUnit syntax, YamlKeys input, TaskLexer.Problems problems) =>
            TaskLexer.CheckKeys(text, input, problems);

        private static partial Bound<string> Process(BindingUnit unit, Binding binding) => Bound<string>.Of("plan");

        private static partial string ErrorOf(TaskLexer.Problem problem) => problem.Detail switch
        {
            YamlError.UnknownKey { Syntax: TaskParser.Diagnostic } unknown => $"No key {unknown.Name} at '{unknown.KeyPath}'; did you mean {unknown.Facts.Closest}?",
            YamlError.TooManyKeys many => $"Pick one of {string.Join(" or ", many.Present)}",
            YamlError.MissingKey missing => $"Add one of {string.Join(", ", missing.Group)}",
            YamlError.DuplicateKey duplicate => $"Say {duplicate.Name} once",
            YamlError.Unreadable unreadable => $"Not YAML: {unreadable.Reason}",
            YamlError other => other.GetType().Name,
            TaskParser.Diagnostic => "Syntax: " + problem.Message,
            _ => "Lexer: " + problem.Message,
        };
    }

    public class YamlErrorTests
    {
        [Fact]
        public void Gives_a_syntax_error_at_an_unknown_key_the_keys_facts()
        {
            Assert.Equal(new[] { "Syntax 9: No key titel at 'titel'; did you mean title?" }, PlanCompiler.Errors("title: a\ntitel: b\n"));
        }

        [Fact]
        public void Leaves_a_syntax_error_at_a_key_the_mapping_allows()
        {
            Assert.Equal("Syntax 5: Syntax: Expected Word, found the end of the line", Assert.Single(PlanCompiler.Errors("title:\n  - a\n")));
        }

        [Fact]
        public void Reports_the_mappings_that_break_an_exclusive_group()
        {
            Assert.Equal(
                new[] { "Semantic 0: Add one of title", "Semantic 16: Pick one of task or then" },
                PlanCompiler.Errors("task:\n  name: a\nthen:\n  name: b\n"));
        }

        [Fact]
        public void Gives_the_lexers_errors_as_yaml_errors()
        {
            Assert.Equal(new[] { "Lexical 9: Say title once" }, PlanCompiler.Errors("title: a\ntitle: b\n"));
            Assert.StartsWith("Lexical 10: Not YAML: ", PlanCompiler.Errors("title: [a\n").First());
            Assert.Equal(new[] { "Lexical 9: ManyDocuments" }, PlanCompiler.Errors("title: a\n---\ntitle: b\n"));
        }
    }
}
