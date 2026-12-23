using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace MiniDsl
{
    /// <summary>
    /// The levels of precedence under a production [GeneratedParser]'s Operators names,
    /// <paramref name="Top"/>: <c>Expression ::= Sum ( '==' Sum )?</c>, <c>Sum ::= Product ( '+' Product )*</c>
    /// and so on, down to <paramref name="Operand"/>, the first production that isn't one. A
    /// level reads the next production alone, or with more around it. Alone, the parser puts
    /// what it read in the level's place, so a node of a level always has more. The top keeps
    /// its node, so what reads it finds it.
    /// </summary>
    /// <param name="Levels">The levels below the top, from the highest down.</param>
    /// <param name="Operations">
    /// The levels, and the top, that read operators between operands and nothing else. They share a view.
    /// </param>
    /// <param name="Aliases">The levels, and the top, that only read the next: <c>Expression ::= Either</c>.</param>
    /// <param name="Operators">The operators of <paramref name="Operations"/>, from the highest level down.</param>
    internal sealed record OperatorLevels(
        string Top,
        ImmutableArray<string> Levels,
        string Operand,
        ImmutableArray<string> Operations,
        ImmutableArray<string> Aliases,
        ImmutableArray<Keyword> Operators)
    {
        /// <summary>The union of what the top can hold: an operation, a view of a level of its own, or the operand.</summary>
        public string Union => Top + "Choice";

        /// <summary>The view the levels in <see cref="Operations"/> share.</summary>
        public string Operation => Top + "OperationSyntax";

        /// <summary>An operator of an operation, with the operand after it.</summary>
        public string Part => Top + "OperationPart";

        /// <summary>The enum of the operators.</summary>
        public string Enum => Top + "Operator";

        /// <summary>The types these levels add to the parser class, besides the views of productions.</summary>
        public ImmutableArray<string> Types => Operations.Length > 0 ? ImmutableArray.Create(Union, Operation, Part, Enum) : ImmutableArray.Create(Union);

        /// <summary>The levels with a view of their own: those that read something other than operators between operands.</summary>
        public ImmutableArray<string> Others => Levels.Where(l => !Operations.Contains(l) && !Aliases.Contains(l)).ToImmutableArray();

        /// <summary>The productions a node can be of where a level is read, other than the top.</summary>
        public ImmutableArray<string> Kinds => Levels.Where(l => !Aliases.Contains(l)).Concat(new[] { Operand }).ToImmutableArray();

        /// <param name="names">The productions Operators names.</param>
        /// <param name="literals">The literals a production is a choice of; null for another production.</param>
        /// <param name="problems">Why a name can't have levels.</param>
        public static ImmutableArray<OperatorLevels> Find(
            IReadOnlyList<string> names,
            GrammarFile file,
            ImmutableArray<string> productions,
            Func<string, ImmutableArray<Keyword>?> literals,
            List<string> problems)
        {
            var result = ImmutableArray.CreateBuilder<OperatorLevels>();
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var top in names)
            {
                if (!productions.Contains(top))
                {
                    problems.Add($"'{top}' isn't a production the grammar parses");
                    continue;
                }

                if (Next(file, productions, top) is not { } next)
                {
                    problems.Add($"{top} isn't a level of operators, which reads one production, alone or with operators and operands around it, as in {top} ::= Y ( '+' Y )*");
                    continue;
                }

                // Another production Operators names keeps its node, so the levels above it end there.
                var levels = new List<string>();
                while (!names.Contains(next) && !levels.Contains(next) && Next(file, productions, next) is { } below)
                {
                    levels.Add(next);
                    next = below;
                }

                // The levels below a shared one are shared too.
                if (levels.FirstOrDefault(owners.ContainsKey) is { } shared)
                {
                    problems.Add($"{shared} is a level under both {owners[shared]} and {top}");
                    continue;
                }

                foreach (var level in levels)
                {
                    owners.Add(level, top);
                }

                var members = new HashSet<string>(levels, StringComparer.Ordinal) { top, next };
                var operations = new List<string>();
                var aliases = new List<string>();
                var operators = new List<Keyword>();
                foreach (var level in new[] { top }.Concat(levels))
                {
                    if (file.Productions[level].Value is Reference)
                    {
                        aliases.Add(level);
                    }
                    else if (OperatorsOf(file.Productions[level], members, literals) is { } found)
                    {
                        operations.Add(level);
                        operators.AddRange(found);
                    }
                }

                if (!operations.Contains(top) && !aliases.Contains(top))
                {
                    problems.Add($"{top} reads more than operators between operands, so it needs a view of its own; add a production above it, as in Any{top} ::= {top}, and name that");
                    continue;
                }

                // An operator two levels read is a conflict between them, which the parser reports first.
                var distinct = operators.GroupBy(o => (o.Name, string.Join(" ", o.Words))).Select(g => g.First()).ToImmutableArray();
                foreach (var clash in distinct.GroupBy(o => o.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
                {
                    problems.Add($"{string.Join(" and ", clash.Select(Quoted))} would both be {top}Operator.{clash.Key}; name one with /*= Name */");
                }

                result.Add(new OperatorLevels(top, levels.ToImmutableArray(), next, operations.ToImmutableArray(), aliases.ToImmutableArray(), distinct));
            }

            return result.ToImmutable();
        }

        private static string Quoted(Keyword keyword) => string.Join(" ", keyword.Words.Select(w => $"'{w}'"));

        /// <summary>
        /// The production a level reads the next level with: the one it can read alone. Null when
        /// <paramref name="production"/> isn't a level. In <c>Unary ::= '-' Unary | Path</c> it is
        /// Path. A choice with an option that reads neither is a choice of operands, as
        /// <c>Primary ::= Call | '(' Expression ')'</c> is.
        /// </summary>
        private static string? Next(GrammarFile file, ImmutableArray<string> productions, string production)
        {
            string? Production(GrammarNode node) => node.Value is Reference r && productions.Contains(r.Name) ? r.Name : null;

            var body = file.Productions[production];
            switch (body.Value)
            {
                case Reference:
                    return Production(body);
                case Sequence sequence:
                    var required = sequence.Items.Where(i => i.Value is not (Optional or Repeat { AtLeastOnce: false })).ToList();
                    return required.Count == 1 ? Production(required[0]) : null;
                case Alternatives alternatives:
                    var alone = alternatives.Options.Where(o => o.Value is Reference).ToList();
                    return alone.Count == 1
                        && Production(alone[0]) is { } next
                        && alternatives.Options.All(o => Items(o).Any(i => i.Value is Reference r && (r.Name == next || r.Name == production)))
                        ? next
                        : null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// The expression a node of <paramref name="level"/> was read with: the production's, without
        /// the option that reads the next level alone, which makes no node.
        /// </summary>
        public static GrammarNode Body(GrammarFile file, string level)
        {
            var body = file.Productions[level];
            if (body.Value is not Alternatives alternatives)
            {
                return body;
            }

            var kept = Enumerable.Range(0, alternatives.Options.Length).Where(i => alternatives.Options[i].Value is not Reference).ToList();
            return kept.Count == 1
                ? alternatives.Options[kept[0]]
                : new Alternatives(
                    kept.Select(i => alternatives.Options[i]).ToImmutableArray(),
                    alternatives.Names.IsDefault ? default : kept.Select(i => alternatives.Names[i]).ToImmutableArray(),
                    alternatives.Comments.IsDefault ? default : kept.Select(i => alternatives.Comments[i]).ToImmutableArray());
        }

        /// <summary>
        /// The operators of a level that reads operators between operands and nothing else:
        /// <c>Y ( Operator Y )*</c>, or with a <c>?</c>, or a choice of operators with an operand
        /// after each. Null for another level.
        /// </summary>
        private static List<Keyword>? OperatorsOf(GrammarNode body, HashSet<string> members, Func<string, ImmutableArray<Keyword>?> literals)
        {
            bool IsOperand(GrammarNode node) => node.Value is Reference r && members.Contains(r.Name);

            if (body.Value is not Sequence { Items.Length: 2 } sequence || !IsOperand(sequence.Items[0]))
            {
                return null;
            }

            GrammarNode more;
            switch (sequence.Items[1].Value)
            {
                case Optional optional:
                    more = optional.Item;
                    break;
                case Repeat repeat:
                    more = repeat.Item;
                    break;
                default:
                    return null;
            }

            var found = new List<Keyword>();
            var choice = more.Value as Alternatives;
            var options = choice?.Options ?? ImmutableArray.Create(more);
            for (var i = 0; i < options.Length; i++)
            {
                var items = Items(options[i]);
                var name = choice is { Names.IsDefault: false } ? choice.Names[i] : null;
                if (items.Length < 2 || !IsOperand(items[items.Length - 1]) || Operator(items.RemoveAt(items.Length - 1), name, literals) is not { } operators)
                {
                    return null;
                }

                found.AddRange(operators);
            }

            return found;
        }

        /// <summary>What stands for an operator: literals one after another, a choice of them, or a production that is one.</summary>
        private static IEnumerable<Keyword>? Operator(ImmutableArray<GrammarNode> items, string? name, Func<string, ImmutableArray<Keyword>?> literals)
        {
            if (Words(items) is { } words)
            {
                return new[] { new Keyword(name ?? Positions.MemberName(words), words) };
            }

            if (items.Length != 1)
            {
                return null;
            }

            switch (items[0].Value)
            {
                case Reference reference:
                    return literals(reference.Name) is { } keywords ? keywords : (IEnumerable<Keyword>?)null;
                case Alternatives choice:
                    var options = choice.Options.Select(o => Words(Items(o))).ToList();
                    return options.Any(o => o == null)
                        ? null
                        : options.Select((o, i) => new Keyword((choice.Names.IsDefault ? null : choice.Names[i]) ?? Positions.MemberName(o!.Value), o!.Value)).ToList();
                default:
                    return null;
            }
        }

        private static ImmutableArray<string>? Words(ImmutableArray<GrammarNode> items) =>
            items.All(i => i.Value is Literal) ? items.Select(i => ((Literal)i.Value!).Text).ToImmutableArray() : null;

        private static ImmutableArray<GrammarNode> Items(GrammarNode node) =>
            node.Value is Sequence sequence ? sequence.Items : ImmutableArray.Create(node);

        /// <summary>
        /// Where the operands of each name stand in a node that <paramref name="node"/> read: the
        /// lowest and highest index among the node's operands, the highest int.MaxValue in a
        /// repeat. Their kinds don't tell them apart, as a level can leave the next one in its place.
        /// </summary>
        public static Dictionary<string, (int Low, int High)> Places(GrammarNode node, Func<string, bool> isOperand)
        {
            var places = new Dictionary<string, (int Low, int High)>(StringComparer.Ordinal);
            Walk(node, 0, 0);
            return places;

            // Takes how many operands can stand before the node, and gives how many can stand before what follows it.
            (int Low, int High) Walk(GrammarNode at, int low, int high)
            {
                switch (at.Value)
                {
                    case Reference r when isOperand(r.Name):
                        places[r.Name] = places.TryGetValue(r.Name, out var known) ? (Math.Min(known.Low, low), Math.Max(known.High, high)) : (low, high);
                        return (low + 1, high == int.MaxValue ? high : high + 1);
                    case Sequence sequence:
                        foreach (var item in sequence.Items)
                        {
                            (low, high) = Walk(item, low, high);
                        }

                        return (low, high);
                    case Alternatives alternatives:
                        var ends = alternatives.Options.Select(o => Walk(o, low, high)).ToList();
                        return (ends.Min(e => e.Low), ends.Max(e => e.High));
                    case Optional optional:
                        return (low, Walk(optional.Item, low, high).High);
                    case Repeat repeat:
                        var once = Walk(repeat.Item, low, high);
                        if (once == (low, high))
                        {
                            return once;
                        }

                        Walk(repeat.Item, low, int.MaxValue);
                        return (repeat.AtLeastOnce ? once.Low : low, int.MaxValue);
                    default:
                        return (low, high);
                }
            }
        }
    }
}
