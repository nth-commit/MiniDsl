using System.Linq;
using MiniDsl.LanguageServer.Features;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>
    /// A language whose parser has more than one start: the server compiles and completes each
    /// document as the start its file name says, and shows a name with no start's ending as one
    /// problem.
    /// </summary>
    public class StartsLanguageTests
    {
        private static readonly DslLanguage Reports =
            GeneratedLanguage.Create(typeof(ReportsCompiler), "reports", (text, fileName) => ReportsCompiler.Compile<string>(text, fileName, sweep: true));

        [Fact]
        public void Compiles_a_document_as_the_start_its_name_ends_with()
        {
            var report = Document.Compile(Reports, "title sales\nquery from orders", "/work/Sales.report.demo");
            Assert.Equal("ReportDoc", report.Analysis.Root.Kind);
            Assert.Empty(report.Analysis.Problems);

            var query = Document.Compile(Reports, "from orders; where open", "/work/Open.query.demo");
            Assert.Equal("QueryDoc", query.Analysis.Root.Kind);
            Assert.Empty(query.Analysis.Problems);
        }

        [Fact]
        public void Shows_a_name_with_no_starts_ending_as_one_problem()
        {
            var document = Document.Compile(Reports, "title sales", "/work/sales.yaml");
            Assert.Equal(
                new[] { new TextProblem("Lexical", new TextSpan(0, 0), "sales.yaml isn't a file ReportsParser reads: its name must end in .query.demo or .report.demo", true, null) },
                document.Analysis.Problems);
        }

        [Fact]
        public void Completes_as_the_start_its_name_ends_with()
        {
            Assert.Equal(new[] { "title", "query" }, Completions.At(Document.Compile(Reports, "", "/work/a.report.demo"), 0).Select(c => c.Label));
            Assert.Equal(new[] { "from", "where" }, Completions.At(Document.Compile(Reports, "", "/work/a.query.demo"), 0).Select(c => c.Label));
        }
    }

    public enum ReportsError
    {
        Input,
        Syntax,
    }

    [GeneratedLexer("reports.ebnf", Terminals = new[] { "Name", "NEWLINE" })]
    public static partial class ReportsLexer
    {
    }

    [GeneratedParser(typeof(ReportsLexer), Starts = new[] { "QueryDoc", "ReportDoc" })]
    public static partial class ReportsParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(ReportsLexer.Token token) => null;

        // CS8524 is about values outside the enum's names; CS8509 still reports a start left out.
#pragma warning disable CS8524
        private static partial string ExtensionOf(Start start) => start switch
        {
            Start.QueryDoc => ".query.demo",
            Start.ReportDoc => ".report.demo",
        };
#pragma warning restore CS8524
    }

    [GeneratedCompiler(typeof(ReportsParser), Binds = typeof(string), BindingUnits = new[] { "QueryDoc", "ReportDoc" }, Error = typeof(ReportsError))]
    public static partial class ReportsCompiler
    {
        private static partial ReportsError LexicalError(ReportsLexer.Problem problem) => ReportsError.Input;

        private static partial ReportsError SyntaxError(ReportsParser.Diagnostic error) => ReportsError.Syntax;

        private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
        {
            ReportsParser.QueryDocSyntax => Bound<string>.Of("query"),
            ReportsParser.ReportDocSyntax => Bound<string>.Of("report"),
        };
    }
}
