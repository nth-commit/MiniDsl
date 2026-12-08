using System.Collections.Generic;

namespace MiniDsl
{
    /// <summary>
    /// The stage of a compile that reported a problem. A line with an
    /// error from one stage gets no problems from the stages after it, so one mistake
    /// reports one error.
    /// </summary>
    public enum Stage
    {
        /// <summary>Reported by the lexer.</summary>
        Lexical,

        /// <summary>Reported by the parser, or by a binder that checks what the grammar leaves to it.</summary>
        Syntax,

        /// <summary>Reported by the binder.</summary>
        Semantic,
    }

    /// <summary>An error or warning in the text, from one stage of a compile.</summary>
    public sealed class Problem
    {
        public Problem(Stage stage, Span span, string message, bool isError = true, string? code = null)
        {
            Stage = stage;
            Span = span;
            Message = message;
            IsError = isError;
            Code = code;
        }

        public Stage Stage { get; }

        /// <summary>Where the problem is in the text.</summary>
        public Span Span { get; }

        public string Message { get; }

        /// <summary>Whether it is an error; false for a warning.</summary>
        public bool IsError { get; }

        /// <summary>The reporter's own code for the problem, for a tool that sorts problems by kind; null for none.</summary>
        public string? Code { get; }

        public override string ToString() => $"{Span}: {Message}";
    }

    /// <summary>
    /// Where the lexer and a binder report problems, at the stage that is running.
    /// A new one is at the semantic stage, to run a binder on its own.
    /// </summary>
    public sealed class Problems
    {
        private readonly List<Problem> _reported = new List<Problem>();

        /// <summary>The stage that is running. A compile sets it as it moves from one stage to the next.</summary>
        public Stage Stage { get; set; } = Stage.Semantic;

        /// <summary>The problems reported so far, in the order they were reported.</summary>
        public IReadOnlyList<Problem> Reported => _reported;

        public void Error(Span span, string message, string? code = null) => Report(new Problem(Stage, span, message, true, code));

        public void Warning(Span span, string message, string? code = null) => Report(new Problem(Stage, span, message, false, code));

        /// <summary>
        /// An error in the form of the text that the grammar doesn't catch, such as a line out
        /// of order. It is a syntax error, so the line gets no semantic errors.
        /// </summary>
        public void SyntaxError(Span span, string message, string? code = null) => Report(new Problem(Stage.Syntax, span, message, true, code));

        public void Report(Problem problem) => _reported.Add(problem);
    }
}
