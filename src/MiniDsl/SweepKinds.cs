using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace MiniDsl
{
    /// <summary>
    /// Where a sweep goes, from [GeneratedCompiler]'s BindingUnits: <paramref name="Units"/>, the
    /// productions whose nodes bind on their own, which it reads, and <paramref name="Holders"/>,
    /// the productions whose nodes can hold one, which it looks inside. A Misplaced node holds
    /// any production that stands on a line, so it can hold a unit when one of those is a
    /// unit or a holder: <paramref name="MisplacedHolds"/>.
    /// </summary>
    internal sealed record SweepKinds(ImmutableArray<string> Units, ImmutableArray<string> Holders, bool MisplacedHolds)
    {
        public static SweepKinds Of(
            ImmutableHashSet<string> units,
            GrammarFile file,
            ImmutableArray<string> productions,
            IReadOnlyDictionary<string, LineTargets> lines,
            ImmutableDictionary<string, ImmutableHashSet<string>>? schema)
        {
            var references = productions.ToImmutableDictionary(
                p => p,
                p => Ebnf.References(file.Productions[p]).Intersect(productions),
                StringComparer.Ordinal);
            if (schema != null)
            {
                // The schema's nodes hold each other, and the productions of their scalars.
                references = references.AddRange(schema);
                productions = productions.AddRange(schema.Keys);
            }

            var onLines = lines.Values.SelectMany(l => l.Targets).ToImmutableHashSet(StringComparer.Ordinal);
            var withLines = lines.Where(l => l.Value.Targets.Length > 0).Select(l => l.Key).ToImmutableHashSet(StringComparer.Ordinal);

            // A production holds a unit when it refers to a unit or a holder, or when it
            // has lines and a misplaced line can be one. Each round finds at least as many
            // holders as the last, so it stops when a round finds no more.
            var holders = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
            while (true)
            {
                var misplaced = onLines.Any(p => units.Contains(p) || holders.Contains(p));
                var next = productions
                    .Where(p => references[p].Any(r => units.Contains(r) || holders.Contains(r)) || (misplaced && withLines.Contains(p)))
                    .ToImmutableHashSet(StringComparer.Ordinal);
                if (next.SetEquals(holders))
                {
                    return new SweepKinds(
                        units.OrderBy(p => p, StringComparer.Ordinal).ToImmutableArray(),
                        holders.OrderBy(p => p, StringComparer.Ordinal).ToImmutableArray(),
                        misplaced);
                }

                holders = next;
            }
        }
    }
}
