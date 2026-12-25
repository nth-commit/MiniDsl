using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Tests
{
    /// <summary>
    /// Binding a small calculator with switches over its views: by hand, with the parser's All
    /// helper, and with a [GeneratedCompiler]'s Process.
    /// </summary>
    public class BindingTests
    {
        private const string Grammar = """
            Program   ::= Statement ( NEWLINE Statement )*
            Statement ::= 'let' Name '=' Sum | 'print' Sum
            Sum       ::= Term ( '+' Term )*
            Term      ::= Number | Name
            """;

        private const string Parser = """
            using System.Collections.Generic;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedParser(typeof(CalcLexer))]
                public static partial class Calc
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(CalcLexer.Token token) => null;

                    public static Result Read(string text) => Parse(text, new CalcLexer.Problems());
                }

                [GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
                public static partial class CalcLexer
                {
                    /// <summary>Words split by spaces, a line per statement.</summary>
                    public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
                    {
                        var tokens = new List<Token>();
                        var at = 0;
                        foreach (var line in text.Split('\n'))
                        {
                            if (tokens.Count > 0)
                            {
                                tokens.Add(new Token(TokenKind.Newline, "\n", new Span(at - 1, 1)));
                            }

                            foreach (var word in line.Split(' '))
                            {
                                var kind = word is "let" or "print" ? TokenKind.Keyword
                                    : word is "=" or "+" ? TokenKind.Punctuation
                                    : char.IsDigit(word[0]) ? TokenKind.Number
                                    : TokenKind.Name;
                                tokens.Add(new Token(kind, word, new Span(at, word.Length)));
                                at += word.Length + 1;
                            }
                        }

                        tokens.Add(new Token(TokenKind.EndOfFile, "", new Span(at, 0)));
                        return tokens;
                    }
                }
            }
            """;

        private const string Compiler = """
            using System.Collections.Generic;
            using System.Linq;
            using MiniDsl;

            namespace Demo
            {
                [GeneratedParser(typeof(CalcLexer))]
                public static partial class Calc
                {
                    private static partial string? ExpectedLabel(Expectation at) => null;
                    private static partial string? FoundLabel(CalcLexer.Token token) => null;
                }

                [GeneratedCompiler(typeof(Calc))]
                public static partial class CalcCompiler
                {
                }

                [GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
                public static partial class CalcLexer
                {
                    /// <summary>Words split by spaces, a line per statement. A word of symbols other than = and + can't be read.</summary>
                    public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
                    {
                        var tokens = new List<Token>();
                        var at = 0;
                        foreach (var line in text.Split('\n'))
                        {
                            if (tokens.Count > 0)
                            {
                                tokens.Add(new Token(TokenKind.Newline, "\n", new Span(at - 1, 1)));
                            }

                            foreach (var word in line.Split(' '))
                            {
                                var span = new Span(at, word.Length);
                                var kind = word is "let" or "print" ? TokenKind.Keyword
                                    : word is "=" or "+" ? TokenKind.Punctuation
                                    : char.IsDigit(word[0]) ? TokenKind.Number
                                    : char.IsLetter(word[0]) ? TokenKind.Name
                                    : TokenKind.Error;
                                if (kind == TokenKind.Error)
                                {
                                    problems.Error(span, "Can't read " + word);
                                }

                                tokens.Add(new Token(kind, word, span));
                                at += word.Length + 1;
                            }
                        }

                        tokens.Add(new Token(TokenKind.EndOfFile, "", new Span(at, 0)));
                        return tokens;
                    }
                }
            }
            """;

        /// <summary>
        /// A compiler that binds with Process: a let gives its name and value, a print its value,
        /// and the program each, joined. x is 40, and any other name is an error.
        /// </summary>
        private const string Evaluator = """
            using System.Linq;
            using MiniDsl;
            using static Demo.Calc;

            namespace Demo
            {
                public static partial class CalcCompiler
                {
                    public static string Run(string text) => Compile<string>(text, sweep: false) is var result && result.Value is { } value
                        ? value
                        : string.Join("\n", result.Problems.Select(p => $"{p.Stage} {p.Span.Start}: {p.Message}"));

                    private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
                    {
                        ProgramSyntax program => Bound.All(program.Statements, s => binding.Read<string>(s)).Select(statements => string.Join("; ", statements)),
                        StatementSyntax statement => statement.Choice switch
                        {
                            LetStatementSyntax assignment => from sum in Sum(assignment.Sum) from name in Bound.From(assignment.Name?.Text) select name + " = " + sum,
                            PrintStatementSyntax print => Sum(print.Sum).Select(sum => sum.ToString()),
                            null => Bound<string>.Failed,
                        },
                        _ => Bound<string>.Absent,
                    };

                    private static Bound<int> Sum(SumSyntax? sum) =>
                        sum == null ? Bound<int>.Failed : Bound.All(sum.Terms, Term).Select(terms => terms.Sum());

                    private static Bound<int> Term(TermSyntax term) => term.Choice switch
                    {
                        NumberToken number => Bound<int>.Of(int.Parse(number.Text)),
                        NameToken { Text: "x" } => Bound<int>.Of(40),
                        NameToken name => Bound<int>.Error(name.Span, "No variable named " + name.Text),
                        null => Bound<int>.Failed,
                    };
                }
            }
            """;

        [Fact]
        public void Binds_with_switches_and_All()
        {
            var assembly = Build(Parser, """
                using System.Collections.Generic;
                using System.Linq;

                namespace Demo
                {
                    public static class Evaluator
                    {
                        public static List<string> Errors { get; } = new List<string>();

                        public static string? Run(string text, IReadOnlyDictionary<string, int> variables) =>
                            Calc.All(new Calc.ProgramSyntax(Calc.Read(text).Root).Statements, s => Bind(s, variables)) is { } statements
                                ? string.Join("; ", statements)
                                : null;

                        private static string? Bind(Calc.StatementSyntax statement, IReadOnlyDictionary<string, int> variables) => statement.Choice switch
                        {
                            Calc.LetStatementSyntax let => Bind(let.Sum, variables) is { } sum && let.Name is { } name ? name.Text + " = " + sum : null,
                            Calc.PrintStatementSyntax print => Bind(print.Sum, variables)?.ToString(),
                            null => null,
                        };

                        private static int? Bind(Calc.SumSyntax? sum, IReadOnlyDictionary<string, int> variables) =>
                            sum != null && Calc.All(sum.Terms, t => Bind(t, variables)) is { } terms ? terms.Sum() : null;

                        private static int? Bind(Calc.TermSyntax term, IReadOnlyDictionary<string, int> variables) => term.Choice switch
                        {
                            Calc.NumberToken number => int.Parse(number.Text),
                            Calc.NameToken name when variables.TryGetValue(name.Text, out var value) => value,
                            Calc.NameToken name => Fail(name.Span.Start + ": no variable " + name.Text),
                            null => null,
                        };

                        private static int? Fail(string message)
                        {
                            Errors.Add(message);
                            return null;
                        }
                    }
                }
                """);

            var evaluator = assembly.GetType("Demo.Evaluator")!;
            var run = evaluator.GetMethod("Run")!;
            var variables = new System.Collections.Generic.Dictionary<string, int> { ["x"] = 40 };

            Assert.Equal("y = 42; 43", run.Invoke(null, new object[] { "let y = 2 + x\nprint 1 + 2 + x", variables }));
            Assert.Null(run.Invoke(null, new object[] { "print a + b\nprint 1", variables }));
            Assert.Equal(new[] { "6: no variable a", "10: no variable b" }, (System.Collections.Generic.List<string>)evaluator.GetProperty("Errors")!.GetValue(null)!);
        }

        /// <summary>
        /// Bound answers whether a part has a value and whether something is wrong, and holds the
        /// problems it found. Composing carries problems along, goes on with a recovered value, and
        /// stops without a value. A warning doesn't make a part wrong. Zip keeps both parts'
        /// problems, After puts earlier problems first, and Unless drops the value when a check
        /// fails it.
        /// </summary>
        [Fact]
        public void Bound_composes_values_and_errors()
        {
            var assembly = Build(Compiler, """
                using System.Linq;
                using static Demo.CalcCompiler;
                using static Demo.CalcLexer;

                namespace Demo
                {
                    public static class Bounds
                    {
                        public static string Run()
                        {
                            var at = new Span(4, 1);
                            var ok = Bound<string>.Of("a");
                            var recovered = Bound<string>.Recovered("?");
                            var failed = Bound<string>.Failed;
                            var absent = Bound<string>.Absent;
                            var calls = 0;
                            Bound<string> Next(string s)
                            {
                                calls++;
                                return Bound<string>.Of(s + "!");
                            }

                            return string.Join("\n", new[]
                            {
                                Show(ok),
                                Show(recovered),
                                Show(failed),
                                Show(absent),
                                Show(from a in ok from b in recovered select a + b),
                                Show(from a in ok select a.Length),
                                Show(from a in recovered from b in failed select a + b),
                                Show(failed.SelectMany(Next)),
                                Show(absent.SelectMany(Next)),
                                Show(Bound.Optional<string, string>(null, s => s)),
                                Show(Bound.Optional("x", s => (string?)null)),
                                Show(Bound.From((int?)3)),
                                Show(Bound<string>.Error(at, "bad")),
                                Show(ok.WithError(at, "odd")),
                                Show(ok.WithWarning(at, "hm")),
                                Show(from a in recovered.WithError(at, "first") from b in Bound<string>.Of("b").WithError(at, "second") select a + b),
                                Show(Bound<string>.Error(at, "stops").SelectMany(Next)),
                                Show(Bound.All(new[] { "x", "y" }, s => Bound<string>.Error(at, s))),
                                Show(ok.Zip(recovered, (a, b) => a + b)),
                                Show(Bound<string>.Error(at, "p").Zip(Bound<string>.Error(at, "q"), (a, b) => a + b)),
                                Show(ok.With(Bound<string>.Error(at, "r").WithWarning(at, "s").Problems)),
                                Show(ok.WithWarning(at, "late").After(Bound<string>.Error(at, "early").Problems)),
                                Show(ok.Unless(ok.WithWarning(at, "fine").Problems)),
                                Show(ok.WithWarning(at, "first").Unless(Bound<string>.Error(at, "no").Problems)),
                                "calls " + calls,
                            });
                        }

                        private static string Show<T>(Bound<T> part)
                            where T : notnull =>
                            part + (part.TryGetWithoutErrors(out _) ? " kept" : part.TryGet(out _) ? " recovered" : " none")
                            + (part.Problems.Count > 0 ? " [" + string.Join(", ", part.Problems.Select(p => (p.IsError ? "" : "warning ") + p.Message)) + "]" : "");
                    }
                }
                """);

            var run = assembly.GetType("Demo.Bounds")!.GetMethod("Run")!;
            Assert.Equal(
                new[]
                {
                    "Ok(a) kept",
                    "Recovered(?) recovered",
                    "Failed none",
                    "Absent none",
                    "Recovered(a?) recovered",
                    "Ok(1) kept",
                    "Failed none",
                    "Failed none",
                    "Absent none",
                    "Absent none",
                    "Failed none",
                    "Ok(3) kept",
                    "Failed none [bad]",
                    "Recovered(a) recovered [odd]",
                    "Ok(a) kept [warning hm]",
                    "Recovered(?b) recovered [first, second]",
                    "Failed none [stops]",
                    "Failed none [x, y]",
                    "Recovered(a?) recovered",
                    "Failed none [p, q]",
                    "Recovered(a) recovered [r, warning s]",
                    "Recovered(a) recovered [early, warning late]",
                    "Ok(a) kept [warning fine]",
                    "Failed none [warning first, no]",
                    "calls 0",
                },
                ((string)run.Invoke(null, null)!).Split('\n'));
        }

        /// <summary>
        /// A section binds the first time it is read, and once. While it binds, it is evaluating,
        /// and Evaluating gives the path of a cycle. EvaluateAll binds the sections nothing read,
        /// and Evaluated gives the order they finished in.
        /// </summary>
        [Fact]
        public void Sections_bind_on_demand_once()
        {
            var compiler = Compiler.Replace("[GeneratedCompiler(typeof(Calc))]", "[GeneratedCompiler(typeof(Calc), Binds = typeof(int))]");
            var assembly = Build(compiler, """
                using System.Collections.Generic;
                using System.Linq;
                using static Demo.CalcCompiler;

                namespace Demo
                {
                    public static partial class CalcCompiler
                    {
                        private static partial Bound<int> Process(BindingUnit unit, Binding binding) => Bound<int>.Absent;
                    }

                    public static class Lazy
                    {
                        public static List<string> Run()
                        {
                            var statements = CalcCompiler.Compile("print 1\nprint 2\nprint 3").Syntax.Statements.ToList();
                            var nodes = statements.Select(s => s.Node).ToList();
                            var sections = new Sections();
                            var log = new List<string>();
                            Section<int>? a = null;
                            Section<int>? b = null;
                            a = sections.Add(statements[0], () =>
                            {
                                log.Add("a binds");
                                return b!.Value.Select(x => x + 1);
                            });
                            b = sections.Add(statements[1], () =>
                            {
                                log.Add("b binds");
                                if (a!.IsEvaluating)
                                {
                                    log.Add("cycle " + string.Join(" -> ", sections.Evaluating.Select(u => nodes.IndexOf(u.Node))));
                                    return Bound<int>.Recovered(0);
                                }

                                return a.Value;
                            });
                            var c = sections.Add(statements[2], () =>
                            {
                                log.Add("c binds");
                                return Bound<int>.Of(3);
                            });

                            log.Add("added");
                            log.Add("a is " + a.Value);
                            log.Add("a is " + a.Value);
                            log.Add("c is evaluated: " + c.IsEvaluated);
                            sections.EvaluateAll();
                            log.Add("c is " + c.Value);
                            log.Add("finished " + string.Join(", ", sections.Evaluated.Select(u => nodes.IndexOf(u.Node))));

                            var own = new Sections();
                            Section<int>? self = null;
                            self = own.Add(statements[0], () => self!.Value);
                            try
                            {
                                _ = self.Value;
                            }
                            catch (System.InvalidOperationException)
                            {
                                log.Add("reading itself throws");
                            }

                            return log;
                        }
                    }
                }
                """);

            var log = (System.Collections.Generic.List<string>)assembly.GetType("Demo.Lazy")!.GetMethod("Run")!.Invoke(null, null)!;
            Assert.Equal(
                new[]
                {
                    "added",
                    "a binds",
                    "b binds",
                    "cycle 0 -> 1",
                    "a is Recovered(1)",
                    "a is Recovered(1)",
                    "c is evaluated: False",
                    "c binds",
                    "c is Ok(3)",
                    "finished 1, 0, 2",
                    "reading itself throws",
                },
                log);
        }

        /// <summary>
        /// With Binds and Context, Compile prepares the context once, then calls Process once for
        /// each node it binds: when something first reads it, or, with a sweep, after the root, in
        /// tree order. Read narrows through nested unions, and a node that is binding shows in
        /// IsEvaluating and Evaluating. A node's errors are reported once, though another node read
        /// it, and reading it doesn't hand them over.
        /// </summary>
        [Fact]
        public void Compile_calls_Process_once_for_each_node()
        {
            var compiler = Compiler.Replace(
                "[GeneratedCompiler(typeof(Calc))]",
                "[GeneratedCompiler(typeof(Calc), Binds = typeof(Outer), Context = typeof(Statements))]");
            var assembly = Build(compiler, """
                using System.Collections.Generic;
                using System.Linq;
                using MiniDsl;
                using static Demo.Calc;

                namespace Demo
                {
                    public union Inner(string, int);

                    public union Outer(Inner, bool);

                    public sealed class Statements
                    {
                        public Statements(List<StatementSyntax> views) => Views = views;

                        public List<StatementSyntax> Views { get; }

                        public int IndexOf(Calc.Node node) => Views.FindIndex(v => v.Node == node);

                        public string Describe(Calc.Node node) => node.Kind == Calc.Kind.Statement ? "Statement " + IndexOf(node) : node.Kind.ToString();
                    }

                    public static partial class CalcCompiler
                    {
                        public static List<string> Log { get; } = new List<string>();

                        private static partial Statements Prepare(ProgramSyntax root)
                        {
                            Log.Add("prepare");
                            return new Statements(root.Statements.ToList());
                        }

                        private static partial Bound<Outer> Process(BindingUnit unit, Binding binding)
                        {
                            var statements = binding.Context.Views;
                            switch (unit)
                            {
                                case ProgramSyntax:
                                    Log.Add("process Program");
                                    Log.Add("program read " + binding.Read<int>(statements[0]));
                                    Log.Add("program read " + binding.Read<string>(statements[2]));
                                    try
                                    {
                                        binding.Read<bool>(statements[2]);
                                    }
                                    catch (System.InvalidOperationException)
                                    {
                                        Log.Add("reading another case throws");
                                    }

                                    return Bound<Outer>.Of((Inner)"done");
                                case StatementSyntax statement:
                                    var index = binding.Context.IndexOf(statement.Node);
                                    Log.Add("process Statement " + index);
                                    if (index == 0)
                                    {
                                        return binding.Read<int>(statements[1]).Select(x => (Outer)(Inner)(x + 1));
                                    }

                                    if (index == 1 && binding.IsEvaluating(statements[0]))
                                    {
                                        Log.Add("cycle " + string.Join(", ", binding.Evaluating.Select(u => binding.Context.Describe(u.Node))));
                                        return Bound<Outer>.Recovered((Inner)10).WithError(statement.Node.Span, "cycle");
                                    }

                                    return Bound<Outer>.Of((Inner)"three");
                                case SumSyntax:
                                    Log.Add("process Sum");
                                    return Bound<Outer>.Absent;
                                case TermSyntax:
                                    Log.Add("process Term");
                                    return Bound<Outer>.Absent;
                                default:
                                    return Bound<Outer>.Absent;
                            }
                        }
                    }

                    public static class Driven
                    {
                        public static List<string> Run()
                        {
                            foreach (var sweep in new[] { true, false })
                            {
                                CalcCompiler.Log.Add("sweep " + sweep);
                                var result = CalcCompiler.Compile<string>("print 1\nprint 2\nprint 3", sweep);
                                CalcCompiler.Log.Add("root is " + (result.Value ?? "null") + "; " + string.Join(", ", result.Problems.Select(p => $"{p.Stage} {p.Span.Start}: {p.Message}")));
                            }

                            return CalcCompiler.Log;
                        }
                    }
                }
                """);

            var log = (System.Collections.Generic.List<string>)assembly.GetType("Demo.Driven")!.GetMethod("Run")!.Invoke(null, null)!;
            Assert.Equal(
                new[]
                {
                    "sweep True",
                    "prepare",
                    "process Program",
                    "process Statement 0",
                    "process Statement 1",
                    "cycle Program, Statement 0, Statement 1",
                    "program read Recovered(11)",
                    "process Statement 2",
                    "program read Ok(three)",
                    "reading another case throws",
                    "process Sum",
                    "process Term",
                    "process Sum",
                    "process Term",
                    "process Sum",
                    "process Term",
                    "root is null; Semantic 8: cycle",
                    "sweep False",
                    "prepare",
                    "process Program",
                    "process Statement 0",
                    "process Statement 1",
                    "cycle Program, Statement 0, Statement 1",
                    "program read Recovered(11)",
                    "process Statement 2",
                    "program read Ok(three)",
                    "reading another case throws",
                    "root is null; Semantic 8: cycle",
                },
                log);
        }

        /// <summary>
        /// With BindingUnits, Process gets only the units, and a sweep reads only the nodes of the
        /// productions it names, and doesn't call Process for the nodes inside them.
        /// </summary>
        [Fact]
        public void A_sweep_reads_only_the_binding_units()
        {
            var compiler = Compiler.Replace(
                "[GeneratedCompiler(typeof(Calc))]",
                "[GeneratedCompiler(typeof(Calc), Binds = typeof(string), BindingUnits = new[] { \"Program\", \"Statement\" })]");
            var assembly = Build(compiler, """
                using System.Collections.Generic;
                using System.Linq;
                using MiniDsl;
                using static Demo.Calc;

                namespace Demo
                {
                    public static partial class CalcCompiler
                    {
                        public static List<string> Lines { get; } = new List<string>();

                        private static partial Bound<string> Process(BindingUnit unit, Binding binding) => unit switch
                        {
                            ProgramSyntax program => Log("process Program", () => binding.Read<string>(program.Statements.First())),
                            StatementSyntax statement => Log("process Statement " + statement.Node.Span.Start, () => Bound<string>.Of("statement")),
                        };

                        private static Bound<string> Log(string line, System.Func<Bound<string>> bind)
                        {
                            Lines.Add(line);
                            return bind();
                        }
                    }

                    public static class Driven
                    {
                        public static List<string> Run()
                        {
                            CalcCompiler.Compile<string>("print 1\nprint 2 + 3\nprint 4", sweep: true);
                            return CalcCompiler.Lines;
                        }
                    }
                }
                """);

            var log = (System.Collections.Generic.List<string>)assembly.GetType("Demo.Driven")!.GetMethod("Run")!.Invoke(null, null)!;
            Assert.Equal(new[] { "process Program", "process Statement 0", "process Statement 8", "process Statement 20" }, log);
        }

        /// <summary>
        /// Compile runs Lex, the parser and Process. A line the lexer couldn't read gets no
        /// syntax error, and a line with a syntax error gets no semantic error.
        /// </summary>
        [Fact]
        public void Compiles_with_GeneratedCompiler()
        {
            var compiler = Compiler.Replace("[GeneratedCompiler(typeof(Calc))]", "[GeneratedCompiler(typeof(Calc), Binds = typeof(string))]");
            var run = Build(compiler, Evaluator).GetType("Demo.CalcCompiler")!.GetMethod("Run")!;
            string Run(string text) => (string)run.Invoke(null, new object[] { text })!;

            Assert.Equal("y = 42; 43", Run("let y = 2 + x\nprint 1 + 2 + x"));
            Assert.Equal(
                "Semantic 6: No variable named a\nSyntax 17: Expected Number or Name, found the end of the line\nLexical 24: Can't read ?\nSemantic 36: No variable named c",
                Run("print a\nprint 1 +\nprint ? + b\nprint c"));
        }

        /// <summary>
        /// With Error, each problem holds the language's own error: ErrorOf gives it for a problem
        /// of the lexer or the parser from its Detail, and Bound.Error takes it. A
        /// compile keeps the same problems as without it, with their spans and messages.
        /// </summary>
        [Fact]
        public void Gives_each_problem_the_languages_own_error()
        {
            var run = Build(TypedCompiler, TypedEvaluator).GetType("Demo.CalcCompiler")!.GetMethod("Run")!;
            string Run(string text) => (string)run.Invoke(null, new object[] { text })!;

            Assert.Equal("y = 42; 43", Run("let y = 2 + x\nprint 1 + 2 + x"));
            Assert.Equal(
                new[]
                {
                    "Semantic 6: No variable named a, Undefined { Name = a }",
                    "Semantic 10: No variable named b, Undefined { Name = b }",
                    "Syntax 21: Expected Number or Name, found the end of the line, Incomplete { At = Term_Choice }",
                    "Lexical 28: Can't read ?, Unreadable { Length = 1 }",
                    "Semantic 40: No variable named c, Undefined { Name = c }",
                },
                Run("print a + b\nprint 1 +\nprint ? + b\nprint c").Split('\n'));
        }

        /// <summary>A warning holds an error of the language's own too, and the compile still has a value.</summary>
        [Fact]
        public void Gives_a_warning_the_languages_own_error()
        {
            var warns = TypedEvaluator.Replace("NameToken { Text: \"x\" } => Bound<int>.Of(40)", "NameToken { Text: \"x\" } x => Bound<int>.Of(40).WithWarning(x.Span, \"x is old\", new CalcError.Undefined(\"x\"), \"W1\")")
                .Replace("? value", "? value + string.Concat(result.Problems.Select(p => $\" {p.IsError} {p.Code} {p.Error}\"))");
            var run = Build(TypedCompiler, warns).GetType("Demo.CalcCompiler")!.GetMethod("Run")!;

            Assert.Equal("40 False W1 Undefined { Name = x }", run.Invoke(null, new object[] { "print x" }));
        }

        /// <summary>A class that leaves out a hook, or an error's type, doesn't compile, so no problem goes without one.</summary>
        [Theory]
        [InlineData("private static partial CalcError ErrorOf(CalcLexer.Problem problem) => problem.Detail is Diagnostic error ? new CalcError.Incomplete(error.At) : new CalcError.Unreadable(problem.Span.Length);", "", "CS8795")]
        [InlineData(", new CalcError.Undefined(name.Text))", ")", "CS7036")]
        public void Needs_an_error_for_each_problem(string part, string replacement, string expected)
        {
            Assert.Contains(part, TypedEvaluator);
            var (_, compilation) = Diagnose(TypedCompiler, TypedEvaluator.Replace(part, replacement));
            Assert.Equal(new[] { expected }, compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id));
        }

        /// <summary>Error works without Binds: a compile that only parses maps the lexer's and the parser's problems.</summary>
        [Fact]
        public void Gives_errors_without_binding()
        {
            var run = Build(
                Compiler.Replace("[GeneratedCompiler(typeof(Calc))]", "[GeneratedCompiler(typeof(Calc), Error = typeof(string))]"),
                """
                using System.Linq;

                namespace Demo
                {
                    public static partial class CalcCompiler
                    {
                        public static string Run(string text) => string.Join(", ", Compile(text).Problems.Select(p => p.Error));
                        private static partial string ErrorOf(CalcLexer.Problem problem) => problem.Detail is Calc.Diagnostic ? "syntax" : "lexical";
                    }
                }
                """).GetType("Demo.CalcCompiler")!.GetMethod("Run")!;

            Assert.Equal("syntax, lexical", run.Invoke(null, new object[] { "print\nprint ?" }));
        }

        /// <summary>
        /// Check runs after the parse and before binding. A problem it reports is at the semantic
        /// stage, and it can replace a syntax error, whose Detail is the parser's Diagnostic, with
        /// one that says more.
        /// </summary>
        [Fact]
        public void Checks_the_text_between_parse_and_bind()
        {
            var run = Build(
                Compiler,
                """
                using System.Linq;

                namespace Demo
                {
                    public static partial class CalcCompiler
                    {
                        public static string Run(string text) => string.Join("\n", Compile(text).Problems.Select(p => $"{p.Stage} {p.Span.Start}: {p.Message}, {p.Detail?.GetType().Name}"));

                        static partial void Check(string text, Calc.ProgramSyntax syntax, CalcLexer.Problems problems)
                        {
                            foreach (var problem in problems.Reported.ToList())
                            {
                                if (problem.Detail is Calc.Diagnostic)
                                {
                                    problems.Replace(problem, new CalcLexer.Problem(problem.Stage, problem.Span, "Checked: " + problem.Message, true, null, "more"));
                                }
                            }

                            if (syntax.Statements.Count > 1)
                            {
                                problems.Error(new CalcLexer.Span(0, 0), "One statement is enough");
                            }
                        }
                    }
                }
                """).GetType("Demo.CalcCompiler")!.GetMethod("Run")!;

            Assert.Equal(
                "Semantic 0: One statement is enough, \nSyntax 17: Checked: Expected Number or Name, found the end of the input, String",
                run.Invoke(null, new object[] { "print 1\nprint 1 +" }));
        }

        /// <summary>With Error, ErrorOf gives the error of a problem Check reports, from its Detail.</summary>
        [Fact]
        public void Gives_a_checks_problem_the_languages_own_error()
        {
            var checks = TypedEvaluator.Replace(
                "private static partial CalcError ErrorOf(CalcLexer.Problem problem) => problem.Detail is Diagnostic error",
                """
                static partial void Check(string text, ProgramSyntax syntax, CalcLexer.Problems problems) =>
                        problems.Error(new CalcLexer.Span(0, 5), "Print is old", null, new CalcError.Undefined("print"));

                    private static partial CalcError ErrorOf(CalcLexer.Problem problem) => problem.Detail is CalcError own ? own : problem.Detail is Diagnostic error
                """);
            var run = Build(TypedCompiler, checks).GetType("Demo.CalcCompiler")!.GetMethod("Run")!;

            Assert.Equal("Semantic 0: Print is old, Undefined { Name = print }", run.Invoke(null, new object[] { "print 1" }));
        }

        /// <summary>
        /// The types the attribute gives keep their nullability, so the hooks can be written with
        /// the same types and no warnings.
        /// </summary>
        [Fact]
        public void Keeps_the_nullability_of_the_attributes_types()
        {
            var (diagnostics, compilation) = Diagnose(
                Compiler.Replace(
                    "[GeneratedCompiler(typeof(Calc))]",
                    "[GeneratedCompiler(typeof(Calc), Binds = typeof(List<string?>), Context = typeof(System.Func<string, string?>), Input = typeof(Dictionary<string, string?>), Error = typeof(KeyValuePair<string, string?>))]"),
                """
                using System;
                using System.Collections.Generic;

                namespace Demo
                {
                    public static partial class CalcCompiler
                    {
                        private static partial Func<string, string?> Prepare(Calc.ProgramSyntax root, Dictionary<string, string?> input) => name => input.TryGetValue(name, out var value) ? value : null;
                        private static partial Bound<List<string?>> Process(BindingUnit unit, Binding binding) => Bound<List<string?>>.Of(new List<string?> { binding.Context("x") });
                        private static partial KeyValuePair<string, string?> ErrorOf(CalcLexer.Problem problem) => new KeyValuePair<string, string?>(problem.Stage.ToString(), null);
                    }
                }
                """);

            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.ToString()));
        }

        private static readonly string TypedCompiler = Compiler.Replace("[GeneratedCompiler(typeof(Calc))]", "[GeneratedCompiler(typeof(Calc), Binds = typeof(string), Error = typeof(CalcError))]");

        /// <summary>The evaluator, with an error type of its own.</summary>
        private static readonly string TypedEvaluator = Evaluator
            .Replace("{p.Message}\"", "{p.Message}, {p.Error}\"")
            .Replace("\"No variable named \" + name.Text)", "\"No variable named \" + name.Text, new CalcError.Undefined(name.Text))")
            .Replace("    public static partial class CalcCompiler\n    {\n", """
                public abstract record CalcError
                {
                    public sealed record Unreadable(int Length) : CalcError;
                    public sealed record Incomplete(Position? At) : CalcError;
                    public sealed record Undefined(string Name) : CalcError;
                }

                public static partial class CalcCompiler
                {
                    private static partial CalcError ErrorOf(CalcLexer.Problem problem) => problem.Detail is Diagnostic error ? new CalcError.Incomplete(error.At) : new CalcError.Unreadable(problem.Span.Length);

                """);

        private static Assembly Build(params string[] sources)
        {
            var (diagnostics, compilation) = Diagnose(sources);
            Assert.Empty(diagnostics.Select(d => d.ToString()));
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            return Assembly.Load(stream.ToArray());
        }

        private static (ImmutableArray<Diagnostic> Diagnostics, Compilation Compilation) Diagnose(params string[] sources)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var compilation = CSharpCompilation.Create(
                "Demo" + System.Guid.NewGuid().ToString("N"),
                sources.Select(t => CSharpSyntaxTree.ParseText(t, parse)),
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var driver = CSharpGeneratorDriver.Create(
                new[] { new MiniDsl.ParserGenerator().AsSourceGenerator() },
                ImmutableArray.Create<AdditionalText>(new Text("/repo/calc.ebnf", Grammar)),
                parse);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            return (diagnostics, output);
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
