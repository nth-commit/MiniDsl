using System.Collections.Immutable;
using System.Linq;
using static Calc.CalcParser;

namespace Calc
{
    /// <summary>
    /// Each statement's scope, built from the syntax before anything binds: the lets above it. A
    /// let defined below is never in a statement's scope.
    /// </summary>
    public sealed class Scopes
    {
        private readonly ImmutableDictionary<Node, Scope> _byStatement;

        private Scopes(ImmutableDictionary<Node, Scope> byStatement) => _byStatement = byStatement;

        /// <summary>The scope of <paramref name="statement"/>.</summary>
        public Scope this[StatementSyntax statement] => _byStatement[statement.Node];

        public static Scopes Of(ProgramSyntax program)
        {
            var top = new Scope(
                ImmutableDictionary<string, StatementSyntax>.Empty,
                program.Statements
                    .Select(s => s.Choice is LetStatementSyntax { Name: { } name } ? name.Text : null)
                    .OfType<string>()
                    .ToImmutableHashSet());
            return new Scopes(program.Statements.Aggregate(
                (Scope: top, Scopes: ImmutableDictionary<Node, Scope>.Empty),
                (walk, statement) => (
                    statement.Choice is LetStatementSyntax { Name: { } name } ? walk.Scope.With(name.Text, statement) : walk.Scope,
                    walk.Scopes.Add(statement.Node, walk.Scope))).Scopes);
        }
    }

    /// <summary>What a statement can see: the lets above it, by name, the last one of a name winning.</summary>
    public sealed class Scope
    {
        private readonly ImmutableDictionary<string, StatementSyntax> _visible;

        /// <summary>Every name a let assigns in the program, to word the error for a name used above its let.</summary>
        private readonly ImmutableHashSet<string> _assigned;

        internal Scope(ImmutableDictionary<string, StatementSyntax> visible, ImmutableHashSet<string> assigned)
        {
            _visible = visible;
            _assigned = assigned;
        }

        /// <summary>The statement of the let a name refers to here; null when none above assigns it.</summary>
        public StatementSyntax? Let(string name) => _visible.GetValueOrDefault(name);

        /// <summary>Whether a let anywhere in the program assigns the name.</summary>
        public bool IsAssigned(string name) => _assigned.Contains(name);

        internal Scope With(string name, StatementSyntax let) => new Scope(_visible.SetItem(name, let), _assigned);
    }
}
