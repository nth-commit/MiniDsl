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

    /// <summary>
    /// The same language with [GeneratedCompilerRoot]s and an input: the server needs only the input,
    /// and compiles each document as the root its file name says.
    /// </summary>
    public class RootsLanguageTests
    {
        private static readonly DslLanguage Reports = GeneratedLanguage.Create(typeof(RootedReportsCompiler), "reports", "seen ");

        [Fact]
        public void Compiles_a_document_as_the_root_its_name_ends_with_with_the_input()
        {
            var report = Document.Compile(Reports, "title sales\nquery from orders", "/work/Sales.report.demo");
            Assert.Equal("ReportDoc", report.Analysis.Root.Kind);
            Assert.Empty(report.Analysis.Problems);

            var query = Document.Compile(Reports, "from orders; where open", "/work/Open.query.demo");
            Assert.Equal("QueryDoc", query.Analysis.Root.Kind);
            Assert.Empty(query.Analysis.Problems);
            Assert.Equal("seen query", RootedReportsCompiler.Compile("from orders", RootedReportsCompiler.Roots.QueryDoc, "seen ").Value);
        }

        [Fact]
        public void Shows_a_name_with_no_roots_ending_as_one_problem()
        {
            var document = Document.Compile(Reports, "title sales", "/work/sales.yaml");
            Assert.Equal(
                new[] { new TextProblem("Lexical", new TextSpan(0, 0), "sales.yaml isn't a file RootedReportsParser reads: its name must end in .query.demo or .report.demo", true, null) },
                document.Analysis.Problems);
        }

        [Fact]
        public void Compiles_every_document_as_the_one_root()
        {
            var language = GeneratedLanguage.Create(typeof(QueryOnlyCompiler), "queries");
            var query = Document.Compile(language, "from orders; where", "/work/anything.txt");
            Assert.Equal("QueryDoc", query.Analysis.Root.Kind);
            Assert.Equal("Syntax", Assert.Single(query.Analysis.Problems).Stage);
        }

        [Fact]
        public void Refuses_a_compiler_without_roots()
        {
            var error = Assert.Throws<System.ArgumentException>(() => GeneratedLanguage.Create(typeof(ReportsCompiler), "reports"));
            Assert.StartsWith("MiniDsl.LanguageServer.Tests.ReportsCompiler has no [GeneratedCompilerRoot]", error.Message);
        }
    }

    [GeneratedParser(typeof(ReportsLexer), Starts = new[] { "QueryDoc", "ReportDoc" })]
    public static partial class RootedReportsParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(ReportsLexer.Token token) => null;
    }

    [GeneratedCompiler(typeof(RootedReportsParser), Binds = typeof(string), Context = typeof(string), Input = typeof(string), BindingUnits = new[] { "QueryDoc", "ReportDoc" }, Error = typeof(ReportsError))]
    [GeneratedCompilerRoot("QueryDoc", typeof(string), Extension = ".query.demo")]
    [GeneratedCompilerRoot("ReportDoc", typeof(string), Extension = ".report.demo")]
    public static partial class RootedReportsCompiler
    {
        private static partial string Prepare(BindingUnit root, string input) => input;

        private static partial ReportsError LexicalError(ReportsLexer.Problem problem) => ReportsError.Input;

        private static partial ReportsError SyntaxError(RootedReportsParser.Diagnostic error) => ReportsError.Syntax;

        private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
        {
            RootedReportsParser.QueryDocSyntax => Bound<string>.Of(binding.Context + "query"),
            RootedReportsParser.ReportDocSyntax => Bound<string>.Of(binding.Context + "report"),
        };
    }

    [GeneratedParser(typeof(ReportsLexer), Starts = new[] { "QueryDoc" })]
    public static partial class QueryOnlyParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(ReportsLexer.Token token) => null;
    }

    [GeneratedCompiler(typeof(QueryOnlyParser), Binds = typeof(string), BindingUnits = new[] { "QueryDoc" }, Error = typeof(ReportsError))]
    [GeneratedCompilerRoot("QueryDoc", typeof(string))]
    public static partial class QueryOnlyCompiler
    {
        private static partial ReportsError LexicalError(ReportsLexer.Problem problem) => ReportsError.Input;

        private static partial ReportsError SyntaxError(QueryOnlyParser.Diagnostic error) => ReportsError.Syntax;

        private static partial Bound<string> Process(BindingUnit unit, Binding binding) => Bound<string>.Of("query");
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
