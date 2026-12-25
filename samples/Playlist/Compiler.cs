using MiniDsl;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static Playlists.PlaylistParser;

namespace Playlists
{
    [GeneratedCompiler(typeof(PlaylistParser), Binds = typeof(BoundPlaylist), BindingUnits = new[] { "Playlist" })]
    public static partial class PlaylistCompiler
    {
        private static partial Bound<BoundPlaylist> Process(BindingUnit unit, Binding binding) => unit switch
        {
            PlaylistSyntax playlist => Playlist(playlist, binding),
        };

        // The sections are independent, so each one's errors are reported.
        private static Bound<BoundPlaylist> Playlist(PlaylistSyntax playlist, Binding binding) =>
            Given<BoundFrom>(playlist.From is { } from ? From(from, binding) : null)
                .Zip(Given<BoundPeriod>(playlist.Added is { } added ? Period(added) : null), (f, a) => (From: f.IsGiven ? f.Value : (BoundFrom?)null, Added: a.Value))
                .Zip(Bound.All(playlist.Show, Show), (p, show) => (p.From, p.Added, Show: show))
                .Zip(Bound.All(playlist.Sort, sort => Sort(sort, playlist.Show)), (p, sort) =>
                    new BoundPlaylist(p.From, p.Added, p.Show.ToImmutableArray(), sort.ToImmutableArray()));

        private static Bound<BoundFrom> From(Origin from, Binding binding) => from switch
        {
            ScalarToken name => Bound<BoundFrom>.Of(new SavedPlaylist(name.Text)),
            // A playlist in a playlist is a unit of its own.
            PlaylistSyntax playlist => binding.Read<BoundPlaylist>(playlist).Select(p => new BoundFrom(p)),
        };

        private static Bound<BoundPeriod> Period(Period period) => period switch
        {
            DateRange range => Range(range).Select(r => new BoundPeriod(null, r)),
            FieldRangeSyntax other =>
                from field in Bound.From(other.Field?.Text)
                from range in other.Within is { } within ? Range(within) : Bound<BoundRange>.Failed
                select new BoundPeriod(field, range),
        };

        private static Bound<BoundRange> Range(DateRange range) => range switch
        {
            CurrentUnitSyntax current => Units(0, current.Current),
            PastUnitsSyntax past => Count(past.Past).SelectMany(count => Units(-count, past.Unit)),
            ComingUnitsSyntax coming => Count(coming.Coming).SelectMany(count => Units(count, coming.Unit)),
            VariableToken variable => Bound<BoundRange>.Of(new Variable(variable.Text)),
            DatesSyntax dates =>
                from start in Bound.From(dates.Start?.Text)
                from end in Bound.From(dates.End?.Text)
                select (BoundRange)new Between(start, end),
        };

        private static Bound<BoundRange> Units(int count, UnitToken? unit) => Bound.From(unit?.Value).Select(u => (BoundRange)new Units(count, u));

        // The schema has checked that it is an integer, and at least 1. It can still be too large for an int.
        private static Bound<int> Count(ScalarToken? count) =>
            count is null ? Bound<int>.Failed
            : int.TryParse(count.Text, out var value) ? Bound<int>.Of(value)
            : Bound<int>.Error(count.Span, $"'{count.Text}' is too many");

        private static Bound<BoundField> Show(ShowEntrySyntax entry) =>
            from name in Bound.From(entry.Name?.Text)
            from shown in entry.Value is { } value ? Shown(name, value) : Bound<BoundField>.Failed
            select shown;

        private static Bound<BoundField> Shown(string name, Shown shown) => shown switch
        {
            ExpressionSyntax expression => Bound<BoundField>.Of(new BoundField(name, expression.Node.Words(), null)),
            BucketSyntax bucket =>
                from field in Bound.From(bucket.Field?.Text)
                from unit in Bound.From(bucket.By?.Value)
                select new BoundField(name, field, unit),
        };

        private static Bound<BoundSort> Sort(Sort sort, IReadOnlyList<ShowEntrySyntax> show) => sort switch
        {
            ScalarToken field => SortField(field, show).Select(f => new BoundSort(f, false)),
            SortKeySyntax key =>
                from field in SortField(key.Field, show)
                from direction in key.Direction is { } d ? Bound.From(d.Value) : Bound<Direction>.Of(Direction.Asc)
                select new BoundSort(field, direction == Direction.Desc),
        };

        private static Bound<string> SortField(ScalarToken? field, IReadOnlyList<ShowEntrySyntax> show) =>
            field is null ? Bound<string>.Failed
            : show.Any(s => s.Name?.Text == field.Text) ? Bound<string>.Of(field.Text)
            : Bound<string>.Error(field.Span, $"There is no field '{field.Text}' to sort by");

        /// <summary>A part the text can leave out; null when it does.</summary>
        private static Bound<Part<T>> Given<T>(Bound<T>? part)
            where T : notnull => part is { } given ? given.Select(value => new Part<T>(true, value)) : Bound<Part<T>>.Of(default);

        private readonly record struct Part<T>(bool IsGiven, T? Value);
    }
}
