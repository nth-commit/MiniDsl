using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>The parser generator on small grammars of its own, over a token type of the test's.</summary>
    public class ParserGeneratorTests
    {
        /// <summary>
        /// A lexer for the grammar; for [GeneratedParser] and [GeneratedCompiler] a parser that takes
        /// it; and for [GeneratedCompiler] a compiler that takes the parser.
        /// </summary>
        private const string Source = """
            using MiniDsl;

            namespace Demo
            {
                [GeneratedLexer("demo.ebnf", Terminals = new[] { TERMINALS })]
                public static partial class DemoLexer
                {
                    LEX
                }

                PARSER
            }
            """;

        private const string Lex = """
            public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) =>
                throw new System.NotImplementedException();
            """;

        private const string Parser = """
            [GeneratedParser(typeof(DemoLexer)LOOKAHEAD)]
                public static partial class DemoGrammar
                {
                    HOOKS
                }
            """;

        private const string Compiler = """

                [GeneratedCompiler(typeof(DemoGrammar)OPTIONS)]
                public static partial class DemoCompiler
                {
                }
            """;

        /// <summary>The partial methods every grammar class with a parser implements: here, keeping the generator's words.</summary>
        private const string Hooks = """
            private static partial string? ExpectedLabel(Expectation at) => null;
            private static partial string? FoundLabel(DemoLexer.Token token) => null;
            """;

        [Fact]
        public void Generates_a_parser_that_compiles()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= 'a' Name | 'b'\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.NotNull(compilation.GetTypeByMetadataName("Demo.DemoGrammar+ItemSyntax"));
        }

        /// <summary>
        /// Generated code names the runtime's types in full, so a language's own types of the same
        /// names, in the namespace of its grammar class, don't take their place.
        /// </summary>
        [Fact]
        public void Names_the_runtime_types_in_full()
        {
            var (compilation, diagnostics) = Run(
                "List ::= Name\n",
                attribute: "GeneratedCompiler",
                options: ", Binds = typeof(string), Context = typeof(string), Input = typeof(int), BindingUnits = new[] { \"List\" }",
                extra: """
                    namespace Demo
                    {
                        public sealed class Span { }
                        public sealed class Stage { }
                        public sealed class Problem { }
                        public sealed class Problems { }
                        public static class Bound { }
                        public sealed class Bound<T> { }
                        public sealed class Sections<TNode> { }
                        public sealed class Section<TNode, TResult> { }

                        public static partial class DemoCompiler
                        {
                            private static partial string Prepare(DemoGrammar.ListSyntax root, int input) => input.ToString();
                            private static partial Bound<string> Process(BindingUnit unit, Binding binding) => Bound<string>.Of("x");
                        }
                    }
                    """);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
        }

        /// <summary>A production named as a C# keyword is a name in the generated code all the same: <c>@class</c>.</summary>
        [Fact]
        public void Escapes_names_that_are_CSharp_keywords()
        {
            var (compilation, diagnostics) = Run("list ::= class ( NEWLINE class )*\nclass ::= 'let' Name event? | 'print' Name\nevent ::= 'on' Name\n");

            Assert.Empty(diagnostics);
            var errors = string.Join("\n", compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.True(errors.Length == 0, errors);
            Assert.NotNull(compilation.GetTypeByMetadataName("Demo.DemoGrammar+classSyntax"));
            Assert.Single(compilation.GetTypeByMetadataName("Demo.DemoGrammar+Kind")!.GetMembers("class"));
            Assert.Contains(compilation.GetSymbolsWithName("event", SymbolFilter.Member), s => s is IPropertySymbol);
        }

        [Fact]
        public void Reports_choices_two_tokens_do_not_decide()
        {
            var (_, diagnostics) = Run("List ::= 'a' 'b' 'c' | 'a' 'b' 'd'\n", lookahead: 2);

            Assert.Equal(
                new[] { "PG003: demo.ebnf, looking 2 tokens ahead: List: 'a' 'b' 'c' | 'a' 'b' 'd': both start 'a' 'b'" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Looks_as_far_ahead_as_it_is_told()
        {
            const string grammar = "List ::= 'a' 'b' 'c' | 'a' 'b' 'd'\n";
            var (compilation, diagnostics) = Run(grammar, lookahead: 3);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("(At(0, \"'a'\") && ((At(1, \"'b'\") && (At(2, \"'c'\")))))", string.Concat(compilation.SyntaxTrees.Select(t => t.ToString())));
        }

        /// <summary>
        /// Without Lookahead, a choice looks up to four tokens ahead, and each option looks only
        /// as far as another starts like it.
        /// </summary>
        [Fact]
        public void Looks_as_far_ahead_as_each_choice_needs()
        {
            var (compilation, diagnostics) = Run("List ::= 'x' 'x' 'x' 'a' | 'x' 'x' 'x' 'b' | 'y'\n");

            Assert.Empty(diagnostics);
            var code = string.Concat(compilation.SyntaxTrees.Select(t => t.ToString()));
            Assert.Contains("(At(0, \"'x'\") && ((At(1, \"'x'\") && ((At(2, \"'x'\") && (At(3, \"'a'\")))))))", code);
            Assert.Contains("if (At(0, \"'y'\"))", code);
        }

        /// <summary>A choice no number of tokens decides is reported, at the most tokens the parser looks ahead.</summary>
        [Fact]
        public void Reports_a_choice_no_lookahead_decides()
        {
            var (_, diagnostics) = Run("List ::= 'a'* 'b' | 'a'* 'c'\n");

            Assert.Equal(
                new[] { "PG003: demo.ebnf, looking 4 tokens ahead: List: 'a'* 'b' | 'a'* 'c': both start 'a' 'a' 'a' 'a'" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_lookahead_below_one()
        {
            var (_, diagnostics) = Run("List ::= 'a'\n", lookahead: 0);

            Assert.Equal(new[] { "PG005: Lookahead is 0; a parser looks at least one token ahead" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_negative_depth()
        {
            var (_, diagnostics) = Run("List ::= 'a'\n", options: ", MaxDepth = -1");

            Assert.Equal(new[] { "PG021: MaxDepth is -1; give the number of levels a text can nest, or 0 for no limit" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>The parser counts levels only where a production is read inside itself, and only with a limit.</summary>
        [Theory]
        [InlineData("List ::= Item ( NEWLINE Item )*\nItem ::= Name\n", "", 0)]
        [InlineData("List ::= Item ( NEWLINE Item )*\nItem ::= Name | '(' Item ')'\n", "", 1)]
        [InlineData("List ::= Item ( NEWLINE Item )*\nItem ::= Name | '(' List ')' | '[' Item ']'\n", "", 2)]
        [InlineData("List ::= Item ( NEWLINE Item )*\nItem ::= Name | '(' Item ')'\n", ", MaxDepth = 0", 0)]
        public void Counts_levels_where_a_production_is_read_inside_itself(string grammar, string options, int places)
        {
            var (compilation, diagnostics) = Run(grammar, options: options);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            var code = ParserCode(compilation);
            Assert.Equal(places, code.Split("Nest(Position.").Length - 1);
            Assert.Equal(places > 0, code.Contains("_nesting"));
        }

        [Fact]
        public void Parses_an_input_as_the_first_production()
        {
            var (compilation, diagnostics) = Run("Item ::= 'a' Name | 'b'\nList ::= Item ( NEWLINE Item )*\n");

            Assert.Empty(diagnostics);
            Assert.Contains("Parses a whole input as Item.", Generated(compilation));
            Assert.DoesNotContain("Parse_List", Generated(compilation));
        }

        [Fact]
        public void Reports_a_grammar_with_no_productions()
        {
            var (_, diagnostics) = Run("/* nothing */\n");

            Assert.Equal(new[] { "PG002: demo.ebnf: grammar: it defines no productions" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>An exception, <c>a - b</c>, is for lexical productions: a parser reads tokens, and can't test what else they match.</summary>
        [Theory]
        [InlineData("List ::= Name - 'x'\n", "PG002: demo.ebnf: grammar: '-' in the syntactic production List, at Name - 'x'; only a lexical production can exclude")]
        [InlineData("List ::= Name - 'x' - 'y'\n", "PG002: demo.ebnf: grammar: two '-' in a row in List; put one side in parentheses")]
        public void Reports_an_exception_a_parser_cannot_read(string grammar, string expected)
        {
            var (_, diagnostics) = Run(grammar);

            Assert.Equal(new[] { expected }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>An exception binds less tightly than a sequence and more tightly than a choice, and renders back as written.</summary>
        [Theory]
        [InlineData("A ::= a b - c d | e", "a b - c d | e")]
        [InlineData("A ::= ( a | b ) - ( c - d )", "( a | b ) - ( c - d )")]
        [InlineData("A ::= a ( b - c )*", "a ( b - c )*")]
        public void Reads_an_exception(string grammar, string rendered)
        {
            Assert.Equal(rendered, GrammarAnalysis.Render(Ebnf.Read(grammar)["A"]));
        }

        [Fact]
        public void Reports_a_grammar_it_cannot_read()
        {
            var (_, diagnostics) = Run("List ::= Missing\n");

            Assert.Equal(new[] { "PG002: demo.ebnf: grammar: undefined productions: Missing" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_missing_grammar_file()
        {
            var (_, diagnostics) = Run(grammar: null);

            Assert.Equal(new[] { "PG001: No AdditionalFiles item is named 'demo.ebnf'" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Gives_a_choice_of_productions_a_union()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= Pair | Single\nPair ::= 'a' Name\nSingle ::= 'b'\n");
            var generated = Generated(compilation);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("public union ItemChoice(PairSyntax, SingleSyntax);", generated);
            Assert.Equal("ItemChoice?", Property(compilation, "ItemSyntax", "Choice"));
            Assert.DoesNotContain("ListChoice", generated);
            Assert.Contains("public union Syntax(ErrorSyntax, MisplacedSyntax, ItemSyntax, ListSyntax, PairSyntax, SingleSyntax)", generated);
            Assert.Contains("case Kind.Misplaced: return new Syntax(new MisplacedSyntax(node));", generated);
            Assert.Contains("internal interface IUnion", generated);
        }

        [Fact]
        public void Lists_a_nodes_lines_with_the_errors_in_their_place()
        {
            var (compilation, diagnostics) = Run(
                "Block ::= 'block' Name INDENT Let ( NEWLINE Let )* ( NEWLINE Print )* DEDENT\nLet ::= 'let' Name\nPrint ::= 'print' Name\n",
                terminals: "\"Name\", \"NEWLINE\", \"INDENT\", \"DEDENT\"");
            var generated = Generated(compilation);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("public union BlockLine(global::Demo.DemoGrammar.LetSyntax, global::Demo.DemoGrammar.PrintSyntax, global::Demo.DemoGrammar.ErrorSyntax, global::Demo.DemoGrammar.MisplacedSyntax)", generated);
            Assert.Equal("IReadOnlyList<BlockLine>", Property(compilation, "BlockSyntax", "Lines"));
            Assert.Equal("IReadOnlyList<LetSyntax>", Property(compilation, "BlockSyntax", "Lets"));
            Assert.Empty(compilation.GetTypeByMetadataName("Demo.DemoGrammar+LetSyntax")!.GetMembers("Lines"));
        }

        [Fact]
        public void Lists_lines_in_place_of_a_field_named_lines()
        {
            var (compilation, diagnostics) = Run(
                "List ::= 'list' INDENT Line ( NEWLINE Line )* DEDENT\nLine ::= 'x' Name\n",
                terminals: "\"Name\", \"NEWLINE\", \"INDENT\", \"DEDENT\"");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal("IReadOnlyList<ListLine>", Property(compilation, "ListSyntax", "Lines"));
        }

        private const string Levels = "Sum ::= Product ( '+' Product )*\nProduct ::= Unary ( '*' Unary )*\nUnary ::= '-' Unary | Primary\nPrimary ::= Name | '(' Expression ')'\n";

        /// <summary>
        /// The levels under a production Operators names share a view, and one that isn't only
        /// operators between operands has its own. A level that only reads the next has none.
        /// </summary>
        [Fact]
        public void Gives_levels_of_operators_one_view()
        {
            var (compilation, diagnostics) = Run("List ::= Expression ( NEWLINE Expression )*\nExpression ::= Sum\n" + Levels, options: ", Operators = new[] { \"Expression\" }");
            string[] Views(string union) => Cases(compilation, "Demo.DemoGrammar+" + union).ToArray();

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(new[] { "ExpressionOperationSyntax", "UnarySyntax", "PrimarySyntax" }, Views("ExpressionChoice"));
            Assert.Equal(new[] { "Plus", "Asterisk" }, Members(compilation, "ExpressionOperator"));
            Assert.Equal("ExpressionChoice?", Property(compilation, "ExpressionSyntax", "Choice"));
            Assert.Equal("ExpressionChoice?", Property(compilation, "UnarySyntax", "Unary"));
            Assert.Null(compilation.GetTypeByMetadataName("Demo.DemoGrammar+SumSyntax"));
            Assert.Equal(
                new[] { "ErrorSyntax", "MisplacedSyntax", "ExpressionSyntax", "ListSyntax", "PrimarySyntax", "ExpressionOperationSyntax", "UnarySyntax" },
                Views("Syntax"));
        }

        [Theory]
        [InlineData("List ::= Expression\nExpression ::= Sum ( SumOperator Sum )*\nSumOperator ::= '%' | '-'\n", "Expression\", \"Sum", "the operators of Sum get a type named SumOperator, and the parser class has another of that name; rename the production SumOperator")]
        [InlineData("List ::= Expression\nExpression ::= Sum\n", "Missing", "'Missing' isn't a production the grammar parses")]
        [InlineData("List ::= Expression\nExpression ::= Sum\n", "Primary", "Primary isn't a level of operators, which reads one production, alone or with operators and operands around it, as in Primary ::= Y ( '+' Y )*")]
        [InlineData("List ::= Expression\nExpression ::= Sum ( '?' Sum ':' Sum )?\n", "Expression", "Expression reads more than operators between operands, so it needs a view of its own; add a production above it, as in AnyExpression ::= Expression, and name that")]
        [InlineData("List ::= Expression ( NEWLINE Sum )*\nExpression ::= Sum\n", "Expression", "List reads Sum on a line of its own, and Sum is a level under Expression; read Expression there")]
        [InlineData("List ::= Expression\nExpression ::= Sum ( '-' Sum /*= Plus */ | '%' Sum )?\n", "Expression", "'-' and '+' would both be ExpressionOperator.Plus; name one with /*= Name */")]
        [InlineData("List ::= Expression Other\nOther ::= ':' Sum\nExpression ::= Sum\n", "Expression\", \"Other", "Other isn't a level of operators, which reads one production, alone or with operators and operands around it, as in Other ::= Y ( '+' Y )*")]
        [InlineData("List ::= Expression Other\nOther ::= Sum ( ';' Sum )*\nExpression ::= Sum\n", "Expression\", \"Other", "Sum is a level under both Expression and Other")]
        [InlineData("List ::= Expression Tail\nTail ::= ':' ( '=' Sum | '<' Product )\nExpression ::= Sum\n", "Expression", "Tail reads Product and Sum where either can stand, and the tree doesn't tell them apart; read Expression for one, or name the options they are in with /*= Name */")]
        public void Reports_operators_it_cannot_give_levels(string grammar, string names, string expected)
        {
            var (_, diagnostics) = Run(grammar + Levels, options: $", Operators = new[] {{ \"{names}\" }}");

            Assert.Equal(new[] { "PG022: demo.ebnf: Operators: " + expected }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>Two options of a choice with one name are reported, wherever the choice is: it would have no enum or union.</summary>
        [Theory]
        [InlineData("Item ::= '+' /*= Op */ | '-' /*= Op */", "'+' and '-' in Item would both be named Op")]
        [InlineData("Item ::= '+' | '-' /*= Plus */", "'+' and '-' in Item would both be named Plus")]
        [InlineData("Item ::= 'a' Name /*= Op */ | 'b' '(' Name ')' /*= Op */", "'a' Name and 'b' '(' Name ')' in Item would both be named Op")]
        [InlineData("Item ::= Name ( 'up' /*= Op */ | 'down' /*= Op */ )", "'up' and 'down' in Item would both be named Op")]
        [InlineData("Item ::= '+' Name /*= Op */ | '-' Name /*= Op */ | '*' Name", "'+' Name and '-' Name in Item would both be named Op")]
        public void Reports_two_options_with_one_name(string item, string expected)
        {
            var (_, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\n" + item + "\n");

            Assert.Equal(new[] { $"PG023: demo.ebnf: {expected}; give each its own name with /*= Name */" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>A name the grammar doesn't write, or one that another choice has too, is no mistake.</summary>
        [Theory]
        [InlineData("Item ::= 'up' | 'Up'")]
        [InlineData("Item ::= A | B\nA ::= 'x' /*= Same */ | 'y'\nB ::= 'z' /*= Same */ | 'w'")]
        [InlineData("Item ::= A | 'z' /*= Same */\nA ::= 'x' /*= Same */ | 'y'")]
        public void Reads_options_whose_names_can_be_alike(string item)
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\n" + item + "\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
        }

        /// <summary>An operator with a shared name is the mistake, and what follows from it for the levels isn't reported.</summary>
        [Fact]
        public void Reports_two_operators_with_one_name_once()
        {
            var (_, diagnostics) = Run(
                "List ::= Expression\nExpression ::= Primary ( Op Primary )*\nOp ::= '+' /*= Add */ | '-' /*= Add */\nPrimary ::= Name\n",
                options: ", Operators = new[] { \"Expression\" }");

            Assert.Equal(new[] { "PG023: demo.ebnf: '+' and '-' in Op would both be named Add; give each its own name with /*= Name */" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>A property says it can be null for a part the text leaves out, only where the grammar lets it.</summary>
        [Fact]
        public void Says_when_a_part_can_be_left_out()
        {
            var (compilation, _) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= Sign? Name\nSign ::= '+' | '-'\n");
            var code = ParserCode(compilation);

            Assert.Contains("The Sign at the ^ in <c>Item ::= Sign? ^ Name</c>. Null when the text leaves it out, or the parser stopped before it.", code);
            Assert.Contains("The Name at the ^ in <c>Item ::= Sign? Name ^</c>. Null when the parser stopped before it.", code);
        }

        /// <summary>A level that reads only the next makes no node, so a node of it has every part its other options need.</summary>
        [Fact]
        public void Says_a_level_that_has_a_node_has_its_operand()
        {
            var (compilation, _) = Run(
                "List ::= Expression\nExpression ::= Unary\nUnary ::= '-' Unary | '!' Unary | Primary\nPrimary ::= Name\n",
                options: ", Operators = new[] { \"Expression\" }");

            var summary = ParserCode(compilation).Split('\n').Single(l => l.Contains("The Unary at the ^"));
            Assert.Contains("Null when the parser stopped before it.", summary);
        }

        /// <summary>A level can't bind on its own, and without BindingUnits a unit has the view the levels share.</summary>
        [Theory]
        [InlineData(", BindingUnits = new[] { \"List\", \"Expression\" }", null)]
        [InlineData("", null)]
        [InlineData(", BindingUnits = new[] { \"List\", \"Sum\" }", "PG012: BindingUnits names 'Sum', a level under Expression, which a text has no node of unless it uses its operators; name Expression")]
        public void Compiles_levels_of_operators(string units, string? expected)
        {
            var (compilation, diagnostics) = Run(
                "List ::= Expression ( NEWLINE Expression )*\nExpression ::= Sum\n" + Levels,
                attribute: "GeneratedCompiler",
                options: ", Binds = typeof(string)" + units,
                parserOptions: ", Operators = new[] { \"Expression\" }",
                extra: """
                    namespace Demo
                    {
                        public static partial class DemoCompiler
                        {
                            private static partial Bound<string> Process(BindingUnit unit, Binding binding) => Bound<string>.Absent;
                        }
                    }
                    """);

            Assert.Equal(expected == null ? new string[0] : new[] { expected }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
            if (expected == null)
            {
                Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            }
        }

        /// <summary>Options that differ only in the punctuation they start with are one view, with a Kind.</summary>
        [Fact]
        public void Gives_options_that_differ_in_leading_punctuation_a_kind()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= '+' Name | '-' Name\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(new[] { "Plus", "Minus" }, Members(compilation, "ItemKind"));
            Assert.Equal("NameToken?", Property(compilation, "ItemSyntax", "Name"));
        }

        [Fact]
        public void Gives_a_choice_of_keywords_an_enum()
        {
            var (compilation, diagnostics) = Run("List ::= Level ( NEWLINE Level )*\nLevel ::= 'low' | 'very' 'high' | Extra\nExtra ::= 'upper_snake' | 'none'\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(new[] { "Low", "VeryHigh", "UpperSnake", "None" }, Members(compilation, "Level"));
            Assert.Equal("Level", Property(compilation, "LevelSyntax", "Value"));
            Assert.Equal("IReadOnlyList<Level>", Property(compilation, "ListSyntax", "Levels"));
        }

        [Fact]
        public void Gives_a_choice_of_punctuation_an_enum()
        {
            var (compilation, diagnostics) = Run(
                "List ::= Name ( Op Name )* Sign?\n"
                + "Op ::= '==' | '!=' | '<=' | '<' | '&&' | '||' | '??' | '*' | '/' | 'and' | '- -' | '\u2192' | '2x' | Sign\n"
                + "Sign ::= '+' | '-' /*= Negate */\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(
                new[] { "EqualsEquals", "ExclamationEquals", "LessThanEquals", "LessThan", "AmpersandAmpersand", "BarBar", "QuestionQuestion", "Asterisk", "Slash", "And", "MinusSpaceMinus", "U2192", "_2x", "Plus", "Negate" },
                Members(compilation, "Op"));
            Assert.Equal("Op", Property(compilation, "OpSyntax", "Value"));
            Assert.Equal("IReadOnlyList<Op>", Property(compilation, "ListSyntax", "Ops"));
            Assert.Equal("Sign?", Property(compilation, "ListSyntax", "Sign"));
        }

        /// <summary>
        /// Punctuation chosen inside a production is the view's Kind, unless it stands elsewhere
        /// in the production too, or keywords are chosen there, whose Kind it is.
        /// </summary>
        [Theory]
        [InlineData("( '+' | '-' )? Name", "Plus Minus")]
        [InlineData("( ',' | ';' )? Name ',' Name", null)]
        [InlineData("( '[' | '(' ) Name ( ']' | ')' )", null)]
        [InlineData("( '+' | '-' ) Name ( 'up' | 'down' )", "Up Down")]
        public void Gives_punctuation_inside_a_production_a_kind(string item, string? members)
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= " + item + "\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(members, compilation.GetTypeByMetadataName("Demo.DemoGrammar+ItemKind") == null ? null : string.Join(" ", Members(compilation, "ItemKind")));
        }

        [Fact]
        public void Names_options_by_their_leading_keywords()
        {
            var (compilation, diagnostics) = Run(
                "List ::= Action ( NEWLINE Action )*\n"
                + "Action ::= 'add' 'attribute' Name | 'add' Mod | 'remove' Mod 'now'? | 'rename' 'to' Name | '(' Name ')' /*= Grouped */ | Name\n"
                + "Mod ::= 'public' | 'private'\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains(
                "public union ActionChoice(AddAttributeActionSyntax, AddModActionSyntax, RemoveActionSyntax, RenameActionSyntax, GroupedActionSyntax, NameToken);",
                Generated(compilation));
            Assert.Equal("NameToken?", Property(compilation, "AddAttributeActionSyntax", "Name"));
            Assert.Equal("Mod?", Property(compilation, "AddModActionSyntax", "Mod"));
            Assert.Equal("bool", Property(compilation, "RemoveActionSyntax", "Now"));
            Assert.Empty(compilation.GetTypeByMetadataName("Demo.DemoGrammar+ActionSyntax")!.GetMembers("Name"));
        }

        [Fact]
        public void Gives_keywords_inside_a_production_a_kind()
        {
            var (compilation, diagnostics) = Run(
                "List ::= Effect ( NEWLINE Locate )*\n"
                + "Effect ::= ( 'forbid' | 'require' | 'require' 'all' ) Name\n"
                + "Locate ::= 'in' Name | 'at' Name\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(new[] { "Forbid", "Require", "RequireAll" }, Members(compilation, "EffectKind"));
            Assert.Equal("EffectKind?", Property(compilation, "EffectSyntax", "Kind"));
            Assert.Contains("Node.HasRun(\"'require'\", \"'all'\") ? global::Demo.DemoGrammar.EffectKind.RequireAll :", Generated(compilation));
            Assert.Equal(new[] { "In", "At" }, Members(compilation, "LocateKind"));
            Assert.Equal("NameToken?", Property(compilation, "LocateSyntax", "Name"));
            Assert.DoesNotContain("LocateChoice", Generated(compilation));
        }

        [Fact]
        public void Reports_generated_types_that_clash()
        {
            var (_, diagnostics) = Run("List ::= Setting ( NEWLINE Setting )*\nSetting ::= 'severity' Name | 'help' SeveritySetting\nSeveritySetting ::= Name\n");

            Assert.Equal(
                new[] { "PG006: demo.ebnf: more than one generated type would be named SeveritySettingSyntax; rename a production, or name an option with /*= Name */" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_an_option_name_outside_a_choice()
        {
            var (_, diagnostics) = Run("List ::= 'a' Name /*= Pair */\n");

            Assert.Equal(new[] { "PG002: demo.ebnf: grammar: the option name Pair in List follows no option of a choice" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Writes_only_the_token_types_for_a_lexer()
        {
            // Two tokens don't decide List's choice, which matters only to a parser.
            var (compilation, diagnostics) = Run("List ::= 'a' 'b' Name | 'a' 'b' '(' Name ')'\n", attribute: "GeneratedLexer");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(
                new[] { "DemoLexer.Tokens.g.cs", "MiniDslAttributes.g.cs" },
                compilation.SyntaxTrees.Select(t => System.IO.Path.GetFileName(t.FilePath)).Where(f => f.EndsWith(".g.cs", System.StringComparison.Ordinal)).OrderBy(f => f, System.StringComparer.Ordinal));
            var grammar = compilation.GetTypeByMetadataName("Demo.DemoLexer")!;
            Assert.Equal(
                new[] { "GeneratorVersion", "Grammar", "IsKeyword", "Keywords", "Lex", "LexRange", "Matches", "Problem", "Problems", "Punctuation", "Span", "Stage", "Token", "TokenKind" },
                grammar.GetMembers().Where(m => m.DeclaredAccessibility == Accessibility.Public && !m.IsImplicitlyDeclared && m is not IMethodSymbol { MethodKind: MethodKind.PropertyGet }).Select(m => m.Name).Distinct().OrderBy(n => n, System.StringComparer.Ordinal));
            Assert.Contains("Keywords { get; } = new string[] { \"a\", \"b\" };", Generated(compilation));
        }

        [Fact]
        public void Reports_a_parser_whose_lexer_isnt_one()
        {
            var (_, diagnostics) = Run("List ::= Name\n", attribute: "GeneratedLexer", extra: """
                namespace Demo
                {
                    [MiniDsl.GeneratedParser(typeof(string))]
                    public static partial class DemoGrammar
                    {
                    }
                }
                """);

            Assert.Equal(
                new[] { "PG013: [GeneratedParser] takes string, which isn't a [GeneratedLexer] class" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_public_parser_over_an_internal_lexer()
        {
            var (compilation, diagnostics) = Run("List ::= Name\n", attribute: "GeneratedLexer", extra: """
                namespace Demo
                {
                    [MiniDsl.GeneratedLexer("demo.ebnf", Terminals = new[] { "Name" })]
                    internal static partial class InnerLexer
                    {
                        internal static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) =>
                            throw new System.NotImplementedException();
                    }

                    [MiniDsl.GeneratedParser(typeof(InnerLexer))]
                    public static partial class DemoGrammar
                    {
                        private static partial string? ExpectedLabel(Expectation at) => at switch { Position.List_Name => "name", _ => null };
                        private static partial string? FoundLabel(InnerLexer.Token token) => null;
                    }
                }
                """);

            Assert.Equal(
                new[] { "PG014: DemoGrammar is public, but its lexer Demo.InnerLexer is internal; make the lexer public too" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
            Assert.Equal(new string[0], compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
        }

        /// <summary>
        /// A parser takes its terminals from its lexer, in another file: a change to the lexer's
        /// attribute regenerates the parser, though the parser's file is the same.
        /// </summary>
        [Fact]
        public void Regenerates_the_parser_when_its_lexer_changes()
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            const string lexer = """
                namespace Demo
                {
                    [MiniDsl.GeneratedLexer("demo.ebnf", Terminals = new[] { TERMINALS })]
                    public static partial class DemoLexer
                    {
                        public static partial System.Collections.Generic.IReadOnlyList<Token> Lex(string text, Problems problems) =>
                            throw new System.NotImplementedException();
                    }
                }
                """;
            var lexerTree = CSharpSyntaxTree.ParseText(lexer.Replace("TERMINALS", "\"Name\""), parse);
            var parserTree = CSharpSyntaxTree.ParseText(
                "namespace Demo { [MiniDsl.GeneratedParser(typeof(DemoLexer))] public static partial class DemoGrammar { " + Hooks + " } }",
                parse);
            var compilation = CSharpCompilation.Create(
                "Demo",
                new[] { lexerTree, parserTree },
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                new[] { new MiniDsl.ParserGenerator().AsSourceGenerator() },
                ImmutableArray.Create<AdditionalText>(new Text("/repo/demo.ebnf", "List ::= Name\n")),
                parse);

            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var before, out _);
            var changed = compilation.ReplaceSyntaxTree(lexerTree, CSharpSyntaxTree.ParseText(lexer.Replace("TERMINALS", "\"Name\", \"Number\""), parse));
            driver.RunGeneratorsAndUpdateCompilation(changed, out var after, out var diagnostics);

            Assert.Empty(diagnostics);
            Assert.DoesNotContain("TokenKind.Number", ParserSource(before));
            Assert.Contains("TokenKind.Number", ParserSource(after));

            static string ParserSource(Compilation compilation) =>
                compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("DemoGrammar.Parser.g.cs", System.StringComparison.Ordinal)).ToString();
        }

        [Fact]
        public void Reports_a_compiler_whose_parser_isnt_one()
        {
            var (_, diagnostics) = Run("List ::= Name\n", attribute: "GeneratedLexer", extra: """
                namespace Demo
                {
                    [MiniDsl.GeneratedCompiler(typeof(DemoLexer))]
                    public static partial class DemoCompiler
                    {
                    }
                }
                """);

            Assert.Equal(
                new[] { "PG013: [GeneratedCompiler] takes Demo.DemoLexer, which isn't a [GeneratedParser] class" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_public_compiler_over_an_internal_parser()
        {
            var (_, diagnostics) = Run("List ::= Name\n", attribute: "GeneratedLexer", extra: """
                namespace Demo
                {
                    [MiniDsl.GeneratedParser(typeof(DemoLexer))]
                    internal static partial class DemoGrammar
                    {
                    }

                    [MiniDsl.GeneratedCompiler(typeof(DemoGrammar))]
                    public static partial class DemoCompiler
                    {
                    }
                }
                """);

            Assert.Equal(
                new[] { "PG014: DemoCompiler is public, but its parser Demo.DemoGrammar is internal; make the parser public too" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>
        /// The parser reports its grammar's conflicts, and the compiler that takes it generates
        /// nothing and says nothing more, so each error shows once.
        /// </summary>
        [Fact]
        public void Reports_a_parsers_errors_once()
        {
            var (compilation, diagnostics) = Run("List ::= 'a' 'b' | 'a' 'c'\n", lookahead: 1, attribute: "GeneratedCompiler");

            Assert.Equal(
                new[] { "PG003: demo.ebnf, looking 1 tokens ahead: List: 'a' 'b' | 'a' 'c': both start 'a'" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
            Assert.DoesNotContain(compilation.SyntaxTrees, t => t.FilePath.EndsWith(".Compiler.g.cs", System.StringComparison.Ordinal));
        }

        [Fact]
        public void Generates_a_compiler_that_compiles()
        {
            var (compilation, diagnostics) = Run("List ::= Name ( NEWLINE Name )*\n", attribute: "GeneratedCompiler");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.NotNull(compilation.GetTypeByMetadataName("Demo.DemoCompiler+Compilation`1"));
            Assert.Null(compilation.GetTypeByMetadataName("Demo.DemoGrammar+Compilation`1"));
        }

        [Fact]
        public void Reports_a_class_with_both_attributes()
        {
            var (_, diagnostics) = Run("List ::= Name\n", extra: """
                namespace Demo
                {
                    [MiniDsl.GeneratedLexer("demo.ebnf")]
                    public static partial class DemoGrammar
                    {
                    }
                }
                """);

            Assert.Equal(
                new[] { "PG008: A class has both [GeneratedLexer] and [GeneratedParser]; each stage is a class of its own, so keep one" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_Context_without_Binds()
        {
            var (_, diagnostics) = Run("List ::= Name\n", attribute: "GeneratedCompiler", options: ", Context = typeof(string)");

            Assert.Equal(
                new[] { "PG009: [GeneratedCompiler] has Context but not Binds; name what a node binds to with Binds" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_Input_without_Context()
        {
            var (_, diagnostics) = Run("List ::= Name\n", attribute: "GeneratedCompiler", options: ", Binds = typeof(string), Input = typeof(string)");

            Assert.Equal(
                new[] { "PG010: [GeneratedCompiler] has Input but not Context; Prepare builds the Context from the Input" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_BindingUnits_without_Binds()
        {
            var (_, diagnostics) = Run("List ::= Name\n", attribute: "GeneratedCompiler", options: ", BindingUnits = new[] { \"List\" }");

            Assert.Equal(
                new[] { "PG011: [GeneratedCompiler] has BindingUnits but not Binds; name what a node binds to with Binds" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_binding_unit_that_is_no_production()
        {
            var (_, diagnostics) = Run("List ::= Item+\nItem ::= Name\nSpare ::= Name\n", attribute: "GeneratedCompiler", options: ", Binds = typeof(string), BindingUnits = new[] { \"List\", \"Item\", \"Missing\", \"Spare\" }");

            Assert.Equal(
                new[]
                {
                    "PG012: BindingUnits names 'Missing', which isn't a production demo.ebnf parses",
                    "PG012: BindingUnits names 'Spare', which isn't a production demo.ebnf parses",
                },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>A compile binds the root first, through Process, so the root's production must be a unit.</summary>
        [Fact]
        public void Reports_BindingUnits_without_the_root()
        {
            var (_, diagnostics) = Run("List ::= Item+\nItem ::= Name\n", attribute: "GeneratedCompiler", options: ", Binds = typeof(string), BindingUnits = new[] { \"Item\" }");

            Assert.Equal(
                new[] { "PG016: BindingUnits leaves out List, the production a compile binds first; name it too" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>
        /// BindingUnit has a case for each production BindingUnits names. Without BindingUnits it
        /// has the cases of Syntax: every production, and Error and Misplaced.
        /// </summary>
        [Theory]
        [InlineData(", BindingUnits = new[] { \"List\", \"Item\" }", "ItemSyntax, ListSyntax")]
        [InlineData("", "ErrorSyntax, ItemSyntax, ListSyntax, MisplacedSyntax, PairSyntax")]
        public void Gives_BindingUnit_a_case_for_each_unit(string units, string cases)
        {
            var (compilation, diagnostics) = Run(
                "List ::= Item+\nItem ::= Name | Pair\nPair ::= '(' Name Name ')'\n",
                attribute: "GeneratedCompiler",
                options: ", Binds = typeof(string)" + units,
                extra: """
                    namespace Demo
                    {
                        public static partial class DemoCompiler
                        {
                            private static partial Bound<string> Process(BindingUnit unit, Binding binding) => Bound<string>.Absent;
                        }
                    }
                    """);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(cases, string.Join(", ", Cases(compilation, "Demo.DemoCompiler+BindingUnit").Order(System.StringComparer.Ordinal)));
        }

        /// <summary>
        /// Process gets a unit, and Read takes one: a view of a production that isn't a unit, or a
        /// Syntax, doesn't convert to BindingUnit, so reading it is a compile error.
        /// </summary>
        [Theory]
        [InlineData("binding.Read<string>(list)", null)]
        [InlineData("binding.Read<string>(new DemoGrammar.ItemSyntax(list.Node))", "CS1503")]
        [InlineData("binding.Read<string>(DemoGrammar.Syntax.From(list.Node))", "CS1503")]
        public void Reads_only_a_binding_unit(string read, string? error)
        {
            var (compilation, diagnostics) = Run(
                "List ::= Item+\nItem ::= Name\n",
                attribute: "GeneratedCompiler",
                options: ", Binds = typeof(string), BindingUnits = new[] { \"List\" }",
                extra: $$"""
                    namespace Demo
                    {
                        public static partial class DemoCompiler
                        {
                            private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
                            {
                                DemoGrammar.ListSyntax list => {{read}},
                            };
                        }
                    }
                    """);

            Assert.Empty(diagnostics);
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id);
            Assert.Equal(error == null ? System.Array.Empty<string>() : new[] { error }, errors);
        }

        /// <summary>The types a union's cases are: those of its one-parameter constructors.</summary>
        private static IEnumerable<string> Cases(Compilation compilation, string union) =>
            compilation.GetTypeByMetadataName(union)!.InstanceConstructors.Where(c => c.Parameters.Length == 1).Select(c => c.Parameters[0].Type.Name);

        /// <summary>The type of a property of a generated type, as C# writes it, without the class's name.</summary>
        private static string Property(Compilation compilation, string type, string property) =>
            compilation.GetTypeByMetadataName("Demo.DemoGrammar+" + type)!.GetMembers(property).OfType<IPropertySymbol>().Single().Type
                .ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        /// <summary>The members of a generated enum.</summary>
        private static string[] Members(Compilation compilation, string type) =>
            compilation.GetTypeByMetadataName("Demo.DemoGrammar+" + type)!.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Select(f => f.Name).ToArray();

        /// <summary>The generated parser and union types, without the attribute's source.</summary>
        private static string Generated(Compilation compilation) => string.Concat(compilation.SyntaxTrees
            .Where(t => t.FilePath.EndsWith(".g.cs", System.StringComparison.Ordinal) && !t.FilePath.EndsWith("GeneratedAttributes.g.cs", System.StringComparison.Ordinal))
            .Select(t => t.ToString()));

        /// <summary>
        /// A grammar's comments land in the parser's doc comments and nowhere else in its code: a
        /// production's after it, an option's after the option. A <c>/*: "label" */</c> comment
        /// is an ordinary comment. (The lexer keeps the grammar's text as it is, comments and all.)
        /// </summary>
        [Fact]
        public void Comments_land_in_the_docs_alone()
        {
            const string Grammar = """
                File ::= Line ( NEWLINE Line )*
                Line ::= /*: "a statement" */ 'let' Name '=' Number   /* binds a name */
                       | 'print' Name                                /* writes the value */
                         /* One statement per line. */

                /* A heading, after a blank line, which is no production's. */
                """;
            const string Plain = """
                File ::= Line ( NEWLINE Line )*
                Line ::= 'let' Name '=' Number
                       | 'print' Name
                """;
            const string Terminals = "\"Name\", \"Number\", \"NEWLINE\"";

            var (commented, diagnostics) = Run(Grammar, terminals: Terminals);
            var code = ParserCode(commented);

            Assert.Empty(diagnostics);
            Assert.Contains("/// <remarks>\n        /// One statement per line.\n        /// </remarks>\n        public sealed partial class LineSyntax", code.Replace("\r", ""));
            Assert.Contains("/// binds a name\n        /// </remarks>\n        public sealed partial class LetLineSyntax", code.Replace("\r", ""));
            Assert.Contains("/// writes the value\n        /// </remarks>\n        public sealed partial class PrintLineSyntax", code.Replace("\r", ""));
            Assert.DoesNotContain("heading", code);
            Assert.DoesNotContain("a statement", code);
            Assert.Equal(new[] { "Line_Choice", "Line_Let", "Line_Let_Name", "Line_Equals", "Line_Number", "Line_Print", "Line_Print_Name" }, Members(commented, "Position").Where(m => m.StartsWith("Line_", System.StringComparison.Ordinal)));

            // Without the comments, only the doc comments differ.
            var (plain, _) = Run(Plain, terminals: Terminals);
            Assert.Equal(WithoutDocs(ParserCode(plain)), WithoutDocs(code));
        }

        /// <summary>
        /// What a build error stops the generator from writing would give C# errors of its own in the
        /// class's methods, which hide it. So the types those methods name are written all the same.
        /// </summary>
        [Theory]
        [InlineData("PG001", null, "", "")]
        [InlineData("PG002", "Item ::= ( 'a'\n", "", "")]
        [InlineData("PG002", "List ::= Item\nItem ::= Missing\n", "", "")]
        [InlineData("PG002", "List ::= Item\nItem ::= 'a' [a-z]\n", "", "")]
        [InlineData("PG003", "List ::= Item\nItem ::= Item 'a' | 'b'\n", "", "")]
        [InlineData("PG005", "List ::= Item\nItem ::= 'a'\n", ", Lookahead = 0", "")]
        [InlineData("PG006", "List ::= Item\nItem ::= 'a' Error\nError ::= 'b' Name\n", "", "")]
        [InlineData("PG007", "List ::= Item\nItem ::= 'a'\n", "", "\"Name\", \"Name\"")]
        [InlineData("PG007", "List ::= Item\nItem ::= 'a' Error\n", "", "\"Name\", \"Error\"")]
        [InlineData("PG007", "List ::= Item\nItem ::= 'a' Error\nError ::= [a-z]\n", "", "\"Name\", \"Error\"")]
        [InlineData("PG017", "List ::= Item\nItem ::= 'a'\n", "", "\"Name\" }, Brackets = new[] { \"()\"")]
        [InlineData("PG021", "List ::= Item\nItem ::= 'a'\n", ", MaxDepth = -1", "")]
        [InlineData("PG022", "List ::= Item\nItem ::= 'a'\n", ", Operators = new[] { \"Missing\" }", "")]
        [InlineData("PG023", "List ::= Item\nItem ::= '+' /*= Op */ | '-' /*= Op */\n", "", "")]
        public void Gives_a_build_error_alone(string id, string? grammar, string options, string terminals)
        {
            // The class's methods name places and productions of a grammar the generator can read.
            var reads = id != "PG001" && id != "PG002" || grammar?.Contains("[a-z]") == true;
            // Error can't be a terminal, and the grammar that uses it as one can't be read.
            reads &= grammar?.Contains("'a' Error\n") != true || grammar.Contains("Error ::=");
            var labels = "at switch { " + (reads ? "Kind.List => \"list\", Position.List_Item => \"item\", " : "") + "DemoLexer.TokenKind.Name => \"name\", _ => null }";
            foreach (var writesLex in new[] { true, false })
            {
                var (compilation, diagnostics) = Run(
                    grammar == null ? null : grammar + "Name ::= [a-z]+\n",
                    terminals: terminals.Length > 0 ? terminals : "\"Name\"",
                    options: options,
                    hooks: false,
                    writesLex: writesLex,
                    extra: $$"""
                        namespace Demo
                        {
                            public static partial class DemoGrammar
                            {
                                private static partial string? ExpectedLabel(Expectation at) => {{labels}};

                                private static partial string? FoundLabel(DemoLexer.Token token) => token.Kind == DemoLexer.TokenKind.Name ? token.Text : null;
                            }
                        }
                        """);

                Assert.Equal(new[] { id }, diagnostics.Select(d => d.Id));
                Assert.Equal(new string[0], compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            }
        }

        /// <summary>A compiler whose BindingUnits are wrong still has what its class's methods name.</summary>
        [Theory]
        [InlineData("PG012", "\"List\", \"Missing\"")]
        [InlineData("PG012", "\"List\", \"Sum\"")]
        [InlineData("PG016", "\"Expression\"")]
        public void Gives_an_error_in_the_binding_units_alone(string id, string units)
        {
            var (compilation, diagnostics) = Run(
                "List ::= Expression ( NEWLINE Expression )*\nExpression ::= Sum\n" + Levels,
                attribute: "GeneratedCompiler",
                options: ", Binds = typeof(string), BindingUnits = new[] { " + units + " }",
                parserOptions: ", Operators = new[] { \"Expression\" }",
                extra: """
                    namespace Demo
                    {
                        public static partial class DemoCompiler
                        {
                            private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
                            {
                                DemoGrammar.ListSyntax list => Bound<string>.Absent,
                                DemoGrammar.ExpressionSyntax expression => Bound<string>.Absent,
                                _ => Bound<string>.Absent,
                            };
                        }
                    }
                    """);

            Assert.Equal(new[] { id }, diagnostics.Select(d => d.Id));
            Assert.Equal(new string[0], compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
        }

        private static string ParserCode(Compilation compilation) =>
            compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("DemoGrammar.Parser.g.cs", System.StringComparison.Ordinal)).ToString();

        private static string WithoutDocs(string code) =>
            string.Join("\n", code.Replace("\r", "").Split('\n').Where(l => !l.TrimStart().StartsWith("///", System.StringComparison.Ordinal)));

        [Fact]
        public void Writes_the_token_kinds_keywords_and_punctuation()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= 'let' Name '=' Name | 'print' '(' Name ')' | '**'\n");
            var generated = Generated(compilation);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            var kinds = compilation.GetTypeByMetadataName("Demo.DemoLexer+TokenKind")!.GetMembers().OfType<IFieldSymbol>().Select(f => f.Name);
            Assert.Equal(new[] { "EndOfFile", "Error", "Keyword", "Punctuation", "Name", "Newline" }, kinds);
            Assert.Contains("Keywords { get; } = new string[] { \"let\", \"print\" };", generated);
            Assert.Contains("Punctuation { get; } = new string[] { \"**\", \"(\", \")\", \"=\" };", generated);
            Assert.Contains("case \"Name\": return token.Kind == TokenKind.Name;", generated);
        }

        [Theory]
        [InlineData("\"Name\", \"Name\"", "PG007: Terminal 'Name': it is listed twice")]
        [InlineData("\"Name\", \"Error\"", "PG007: Terminal 'Error': TokenKind.Error is always there; name the terminal something else")]
        public void Reports_a_bad_terminal(string terminals, string expected)
        {
            var (_, diagnostics) = Run("List ::= Name\n", terminals: terminals);

            Assert.Equal(new[] { expected }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Writes_a_token_the_grammar_can_word()
        {
            var (compilation, diagnostics) = Run("List ::= Name\n", hooks: false, extra: """
                namespace Demo
                {
                    public static partial class DemoGrammar
                    {
                        private static partial string? ExpectedLabel(Expectation at) => at switch
                        {
                            DemoLexer.TokenKind.Name => "a name",
                            Position.List_Name => "the list's name",
                            Kind.List => "a list",
                            _ => null,
                        };

                        private static partial string? FoundLabel(DemoLexer.Token token) => token.Kind == DemoLexer.TokenKind.Name ? "name " + token.Text : null;
                    }
                }
                """);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("public static string Describe(global::Demo.DemoLexer.Token token) => FoundLabel(token) ?? token.Kind switch", Generated(compilation));
            var token = compilation.GetTypeByMetadataName("Demo.DemoLexer+Token")!;
            Assert.True(token.IsReadOnly && token.IsValueType);
            Assert.Equal(
                new[] { "Kind", "Text", "Span", "Extent" },
                token.GetMembers().OfType<IPropertySymbol>().Select(p => p.Name));
        }

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(
            string? grammar, int? lookahead = null, string terminals = "\"Name\", \"NEWLINE\"", string? extra = null, string attribute = "GeneratedParser", bool hooks = true, string options = "", string parserOptions = "", bool writesLex = true)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            // The options are the parser's, or with [GeneratedCompiler], the compiler's.
            var compiles = attribute == "GeneratedCompiler";
            var source = Source
                .Replace("LEX", writesLex ? Lex : "")
                .Replace("PARSER", attribute == "GeneratedLexer" ? "" : Parser + (compiles ? Compiler : ""))
                .Replace("HOOKS", hooks ? Hooks : "")
                .Replace("LOOKAHEAD", (lookahead is { } k ? $", Lookahead = {k}" : "") + (compiles ? parserOptions : options))
                .Replace("TERMINALS", terminals)
                .Replace("OPTIONS", options);
            var compilation = CSharpCompilation.Create(
                "Demo",
                new[] { source, extra }.Where(t => t != null).Select(t => CSharpSyntaxTree.ParseText(t!, parse)),
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var texts = grammar == null ? ImmutableArray<AdditionalText>.Empty : ImmutableArray.Create<AdditionalText>(new Text("/repo/demo.ebnf", grammar));
            var driver = CSharpGeneratorDriver.Create(
                new[] { new MiniDsl.ParserGenerator().AsSourceGenerator() },
                texts,
                parse);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            return (output, diagnostics);
        }

        private sealed class Text : AdditionalText
        {
            private readonly string _text;

            public Text(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }
    }
}
