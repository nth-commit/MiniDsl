using System.Collections.Immutable;

namespace Playlists
{
    /// <summary>A playlist, bound. A playlist it is written over is in <paramref name="From"/>, bound too.</summary>
    public sealed record BoundPlaylist(BoundFrom? From, BoundPeriod? Added, ImmutableArray<BoundField> Show, ImmutableArray<BoundSort> Sort);

    public union BoundFrom(SavedPlaylist, BoundPlaylist);

    public sealed record SavedPlaylist(string Name);

    /// <summary>A range, on the date the tracks were added when <paramref name="Field"/> is null.</summary>
    public sealed record BoundPeriod(string? Field, BoundRange Range);

    public union BoundRange(Units, Between, Variable);

    /// <summary><paramref name="Count"/> units, before the current one where negative; 0 is the current one.</summary>
    public sealed record Units(int Count, PlaylistParser.Unit Unit);

    public sealed record Between(string Start, string End);

    public sealed record Variable(string Name);

    /// <summary>A field: an expression's text, or a field by a unit.</summary>
    public sealed record BoundField(string Name, string Value, PlaylistParser.Unit? By);

    public sealed record BoundSort(string Field, bool Descending);
}
