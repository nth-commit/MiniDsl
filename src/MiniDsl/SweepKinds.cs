using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace MiniDsl
{
    /// <summary>
    /// Where a sweep goes, from [GeneratedCompiler]'s Sections: <paramref name="Sections"/>, the
    /// productions whose nodes bind on their own, which it reads, and <paramref name="Holders"/>,
    /// the productions whose nodes can hold one, which it looks inside. A Misplaced node holds
    /// any production that stands on a line, so it can hold a section when one of those is a
    /// section or a holder: <paramref name="MisplacedHolds"/>.
    /// </summary>
    internal sealed record SweepKinds(ImmutableArray<string> Sections, ImmutableArray<string> Holders, bool MisplacedHolds)
    {
        public static SweepKinds Of(
            ImmutableHashSet<string> sections,
            GrammarFile file,
            ImmutableArray<string> productions,
            IReadOnlyDictionary<string, LineTargets> lines)
        {
            var references = productions.ToImmutableDictionary(
                p => p,
                p => Ebnf.References(file.Productions[p]).Intersect(productions),
                StringComparer.Ordinal);
            var onLines = lines.Values.SelectMany(l => l.Targets).ToImmutableHashSet(StringComparer.Ordinal);
            var withLines = lines.Where(l => l.Value.Targets.Length > 0).Select(l => l.Key).ToImmutableHashSet(StringComparer.Ordinal);

            // A production holds a section when it refers to a section or a holder, or when it
            // has lines and a misplaced line can be one. Each round finds at least as many
            // holders as the last, so it stops when a round finds no more.
            var holders = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
            while (true)
            {
                var misplaced = onLines.Any(p => sections.Contains(p) || holders.Contains(p));
                var next = productions
                    .Where(p => references[p].Any(r => sections.Contains(r) || holders.Contains(r)) || (misplaced && withLines.Contains(p)))
                    .ToImmutableHashSet(StringComparer.Ordinal);
                if (next.SetEquals(holders))
                {
                    return new SweepKinds(
                        sections.OrderBy(p => p, StringComparer.Ordinal).ToImmutableArray(),
                        holders.OrderBy(p => p, StringComparer.Ordinal).ToImmutableArray(),
                        misplaced);
                }

                holders = next;
            }
        }
    }
}
