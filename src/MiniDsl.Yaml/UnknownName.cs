using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// A name a document uses where it isn't defined, with what it could have meant: the names
    /// defined here, the closest of them, and the other places it is defined. Facts only: a
    /// language words its own message from them.
    /// </summary>
    public sealed class UnknownName
    {
        /// <summary>The most edits between a name and the name it most likely meant.</summary>
        public const int MostEdits = 2;

        public UnknownName(string name, IReadOnlyList<string>? visible, string? closest, IReadOnlyList<NamePlace>? elsewhere)
        {
            Name = name;
            Visible = visible;
            Closest = closest;
            Elsewhere = elsewhere;
        }

        /// <summary>The name the document uses.</summary>
        public string Name { get; }

        /// <summary>The names defined here, in order. Null when they aren't known.</summary>
        public IReadOnlyList<string>? Visible { get; }

        /// <summary>
        /// The visible name the name most likely meant: within <see cref="MostEdits"/> edits, and
        /// fewer edits than the visible name is long, the nearest first. Null when none is.
        /// </summary>
        public string? Closest { get; }

        /// <summary>
        /// The other places the name is defined. Null when it is defined nowhere else; empty when
        /// it is defined in too many places to name.
        /// </summary>
        public IReadOnlyList<NamePlace>? Elsewhere { get; }

        /// <summary>The facts of <paramref name="name"/>, with its <see cref="Closest"/> among <paramref name="visible"/>.</summary>
        public static UnknownName Of(string name, IReadOnlyList<string>? visible, IReadOnlyList<NamePlace>? elsewhere = null) =>
            new UnknownName(name, visible, visible is null ? null : ClosestOf(name, visible), elsewhere);

        public override string ToString() =>
            $"{Name} (visible: {(Visible is null ? "?" : string.Join(", ", Visible))}; closest: {Closest ?? "-"}; elsewhere: {(Elsewhere is null ? "-" : string.Join(", ", Elsewhere))})";

        private static string? ClosestOf(string name, IReadOnlyList<string> visible) => visible
            .Select(candidate => (Candidate: candidate, Edits: Edits(name, candidate)))
            .Where(c => c.Edits <= MostEdits && c.Edits < c.Candidate.Length)
            .OrderBy(c => c.Edits)
            .Select(c => c.Candidate)
            .FirstOrDefault();

        /// <summary>The Levenshtein distance: the fewest insertions, deletions and substitutions from one to the other.</summary>
        private static int Edits(string first, string second)
        {
            var previous = Enumerable.Range(0, second.Length + 1).ToArray();
            for (var i = 1; i <= first.Length; i++)
            {
                var current = new int[second.Length + 1];
                current[0] = i;
                for (var j = 1; j <= second.Length; j++)
                {
                    var cost = first[i - 1] == second[j - 1] ? 0 : 1;
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                }

                previous = current;
            }

            return previous[second.Length];
        }
    }

    /// <summary>
    /// Another place a name is defined. For a key, <see cref="Place"/> is the path of its mapping in
    /// the schema, such as <c>steps[*].source</c>, with <c>[*]</c> for any item and <c>*</c> for any
    /// entry of a mapping of names, and empty at the top level.
    /// </summary>
    public sealed class NamePlace : IEquatable<NamePlace>
    {
        public NamePlace(string place, string? excludedBy = null)
        {
            Place = place;
            ExcludedBy = excludedBy;
        }

        public string Place { get; }

        /// <summary>
        /// A key the mapping has that rules this place out, as the mapping can have one of it and the
        /// key the place is under, such as <c>join</c> for <c>steps[*].source</c>. Null when nothing does.
        /// </summary>
        public string? ExcludedBy { get; }

        public bool Equals(NamePlace? other) => other is not null && Place == other.Place && ExcludedBy == other.ExcludedBy;

        public override bool Equals(object? obj) => Equals(obj as NamePlace);

        public override int GetHashCode() => unchecked((Place.GetHashCode() * 397) ^ (ExcludedBy?.GetHashCode() ?? 0));

        public override string ToString() => ExcludedBy is null ? $"'{Place}'" : $"'{Place}' (not with {ExcludedBy})";
    }
}
