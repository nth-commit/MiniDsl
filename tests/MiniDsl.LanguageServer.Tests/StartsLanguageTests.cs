using System.Linq;
using MiniDsl.LanguageServer.Features;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>
    /// A language with more than one [GeneratedCompilerRoot]: the host gives each AnyRoot's file-name
    /// ending, and the server compiles and completes each document as the root its name ends with,
    /// with the compiler's input. A name with no root's ending is one problem.
    /// </summary>
    public class RootsLanguageTests
    {
        private static readonly DslLanguage Reports = GeneratedLanguage.Create(
            typeof(RootedReportsCompiler),
            "reports",
            (RootedReportsCompiler.AnyRoot root) => root switch
            {
                RootedReportsCompiler.QueryDocRoot => ".query.demo",
                RootedReportsCompiler.ReportDocRoot => ".report.demo",
                _ => "",
            },
            "seen ");

        [Fact]
        public void Compiles_a_document_as_the_root_its_name_ends_with()
        {
            var report = Document.Compile(Reports, "title sales\nquery from orders", "/work/Sales.REPORT.demo");
            Assert.Equal("ReportDoc", report.Analysis.Root.Kind);
            Assert.Empty(report.Analysis.Problems);

            var query = Document.Compile(Reports, "from orders; where open", "/work/Open.query.demo");
            Assert.Equal("QueryDoc", query.Analysis.Root.Kind);
            Assert.Empty(query.Analysis.Problems);
        }

        [Fact]
        public void Passes_the_input_to_the_compile()
        {
            Assert.Equal("seen query", RootedReportsCompiler.Compile("from orders", RootedReportsCompiler.Roots.QueryDoc, "seen ").Value);
        }

        [Fact]
        public void Shows_a_name_with_no_roots_ending_as_one_problem()
        {
            var document = Document.Compile(Reports, "title sales", "/work/sales.yaml");
            Assert.Equal(
                new[] { new TextProblem("Lexical", new TextSpan(0, 0), "sales.yaml isn't a file this server reads: its name must end in .query.demo or .report.demo", true, null) },
                document.Analysis.Problems);
        }

        [Fact]
        public void Completes_as_the_root_its_name_ends_with()
        {
            Assert.Equal(new[] { "title", "query" }, Completions.At(Document.Compile(Reports, "", "/work/a.report.demo"), 0).Select(c => c.Label));
            Assert.Equal(new[] { "from", "where" }, Completions.At(Document.Compile(Reports, "", "/work/a.query.demo"), 0).Select(c => c.Label));
        }

        [Fact]
        public void Refuses_two_roots_with_one_ending()
        {
            var error = Assert.Throws<System.ArgumentException>(() =>
                GeneratedLanguage.Create(typeof(RootedReportsCompiler), "reports", (RootedReportsCompiler.AnyRoot _) => ".demo", "seen "));
            Assert.StartsWith("Two roots have the ending .demo", error.Message);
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
    [GeneratedCompilerRoot("QueryDoc", typeof(string))]
    [GeneratedCompilerRoot("ReportDoc", typeof(string))]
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
