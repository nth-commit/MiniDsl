using System.Linq;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>
    /// The server reads the problems of a compiler with [GeneratedCompiler]'s Error, whose Problem
    /// is its own, as it reads those of one without.
    /// </summary>
    public class TypedErrorTests
    {
        [Fact]
        public void Reads_the_problems_of_a_compiler_with_its_own_errors()
        {
            var language = GeneratedLanguage.Create(typeof(NamesCompiler), "names", text => NamesCompiler.Compile<string>(text, sweep: true));

            Assert.Equal(
                new[]
                {
                    new TextProblem("Semantic", new TextSpan(0, 3), "bad is a bad name", true, "N1"),
                    new TextProblem("Lexical", new TextSpan(4, 1), "Can't read '?'", true, null),
                    new TextProblem("Syntax", new TextSpan(8, 1), "Expected the end of the file, found Name 'b'", true, null),
                },
                language.Analyze("bad\n?\na b").Problems);
        }
    }

    public enum NamesError
    {
        Unreadable,
        Malformed,
        Bad,
    }

    [GeneratedLexer("names.ebnf", Terminals = new[] { "Name", "NEWLINE" })]
    public static partial class NamesLexer
    {
    }

    [GeneratedParser(typeof(NamesLexer))]
    public static partial class NamesParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(NamesLexer.Token token) => null;
    }

    [GeneratedCompiler(typeof(NamesParser), Binds = typeof(string), BindingUnits = new[] { "Names" }, Error = typeof(NamesError))]
    public static partial class NamesCompiler
    {
        private static partial NamesError LexicalError(NamesLexer.Problem problem) => NamesError.Unreadable;

        private static partial NamesError SyntaxError(NamesParser.Diagnostic error) => NamesError.Malformed;

        private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
        {
            NamesParser.NamesSyntax names => Bound.All(names.Names, name => name.Text == "bad"
                    ? Bound<string>.Error(name.Span, "bad is a bad name", NamesError.Bad, "N1")
                    : Bound<string>.Of(name.Text))
                .Select(all => string.Join(" ", all)),
        };
    }
}
