using System.Collections.Immutable;
using System.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Features
{
    /// <summary>A document's problems as LSP diagnostics.</summary>
    public static class Diagnostics
    {
        public static ImmutableArray<Diagnostic> Of(Document document) =>
            document.Analysis.Problems.Select(p => Of(document, p)).ToImmutableArray();

        public static Diagnostic Of(Document document, TextProblem problem) => new()
        {
            Range = document.Lines.RangeOf(problem.Span),
            Severity = SeverityOf(problem.Stage, problem.IsError),
            Code = problem.Code is { } code ? new DiagnosticCode(code) : (DiagnosticCode?)null,
            Source = $"{document.Language.Id} {problem.Stage.ToLowerInvariant()}",
            Message = problem.Message,
        };

        /// <summary>
        /// An error is an Error and a warning a Warning, at every stage; the stage goes in the
        /// diagnostic's source. Compile keeps the first stage's errors on a line, so a line shows
        /// one error.
        /// </summary>
        public static DiagnosticSeverity SeverityOf(string stage, bool isError) =>
            isError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
    }
}
