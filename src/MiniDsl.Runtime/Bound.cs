using System;
using System.Collections.Generic;

namespace MiniDsl
{
    /// <summary>
    /// The binding of a part of a node: whether there is a value, whether something is
    /// wrong, and the problems binding the part found.
    /// <list type="bullet">
    /// <item>Ok: a value, and no errors.</item>
    /// <item>Recovered: a value, a stand-in for what didn't bind, and errors. It is on the Ok path: <see cref="TryGet"/>, <see cref="Select{TResult}"/> and <see cref="SelectMany{TNext, TResult}"/> go on with it.</item>
    /// <item>Failed: no value, and errors.</item>
    /// <item>Absent: no value, and no errors; the text leaves the part out.</item>
    /// </list>
    /// Errors are values: <see cref="Problems"/> holds them, and composing carries them
    /// along, so a value built from a failed or recovered part has its errors too. A part
    /// can be wrong with no problems of its own, when the error is someone else's: the
    /// parser's, for a part it stopped in, or another node's, read with
    /// <c>Binding.Read</c>. Bind independent parts first, then compose them in a query, so
    /// each part's errors are kept. A boundary decides what errors mean: it reads the
    /// result with <see cref="TryGetWithoutErrors"/> to drop a part that has any, or with
    /// <see cref="TryGet"/> to keep a recovered value.
    /// </summary>
    public readonly struct Bound<T>
        where T : notnull
    {
        private readonly T _value;

        private readonly IReadOnlyList<Problem>? _problems;

        private Bound(bool hasValue, bool hasErrors, T value, IReadOnlyList<Problem>? problems)
        {
            HasValue = hasValue;
            HasErrors = hasErrors;
            _value = value;
            _problems = problems is { Count: > 0 } ? problems : null;
        }

        /// <summary>The part is left out.</summary>
        public static Bound<T> Absent => default;

        /// <summary>The part didn't bind, and the error is someone else's: the parser's, or another node's.</summary>
        public static Bound<T> Failed => new Bound<T>(false, true, default!, null);

        /// <summary>Whether there is a value: Ok or recovered.</summary>
        public bool HasValue { get; }

        /// <summary>Whether something is wrong: failed or recovered.</summary>
        public bool HasErrors { get; }

        /// <summary>Whether the text leaves the part out.</summary>
        public bool IsAbsent => !HasValue && !HasErrors;

        /// <summary>The errors and warnings binding the part found, in the order found; not those of other nodes it read.</summary>
        public IReadOnlyList<Problem> Problems => _problems ?? Array.Empty<Problem>();

        /// <summary>The value, a stand-in when the part recovered; only when <see cref="HasValue"/>.</summary>
        public T Value => HasValue ? _value : throw new InvalidOperationException(IsAbsent ? "The part is absent" : "The part failed");

        /// <summary>A value that bound without errors.</summary>
        public static Bound<T> Of(T value) => new Bound<T>(true, false, value, null);

        /// <summary>A stand-in for a part that didn't bind, when the error is someone else's. Add one of its own with <see cref="WithError"/>.</summary>
        public static Bound<T> Recovered(T value) => new Bound<T>(true, true, value, null);

        /// <summary>A part that didn't bind, with the error that says why.</summary>
        public static Bound<T> Error(Span span, string message, string? code = null) =>
            Failed.WithError(span, message, code);

        /// <summary>The same, with an error: a value stays, as recovered.</summary>
        public Bound<T> WithError(Span span, string message, string? code = null) =>
            With(new Problem(Stage.Semantic, span, message, true, code));

        /// <summary>The same, with a warning: what is wrong doesn't change.</summary>
        public Bound<T> WithWarning(Span span, string message, string? code = null) =>
            With(new Problem(Stage.Semantic, span, message, false, code));

        /// <summary>The same, with <paramref name="problem"/>; an error makes it wrong, and a value stays, as recovered.</summary>
        public Bound<T> With(Problem problem) =>
            new Bound<T>(HasValue, HasErrors || problem.IsError, _value, Concat(_problems, new[] { problem }));

        /// <summary>The same, with <paramref name="problems"/> after its own, in order.</summary>
        public Bound<T> With(IEnumerable<Problem> problems)
        {
            var added = new List<Problem>(problems);
            return new Bound<T>(HasValue, HasErrors || added.Exists(problem => problem.IsError), _value, Concat(_problems, added));
        }

        /// <summary>
        /// The same, with <paramref name="problems"/> before its own: for checks that ran
        /// before it bound, so the problems stay in the order they were found.
        /// </summary>
        public Bound<T> After(IEnumerable<Problem> problems)
        {
            var added = new List<Problem>(problems);
            return new Bound<T>(HasValue, HasErrors || added.Exists(problem => problem.IsError), _value, Concat(added, _problems));
        }

        /// <summary>
        /// The same, with <paramref name="problems"/> after its own, when they hold no
        /// error; with an error, it has no value: for checks of the value that fail it.
        /// </summary>
        public Bound<T> Unless(IEnumerable<Problem> problems)
        {
            var added = new List<Problem>(problems);
            var fails = added.Exists(problem => problem.IsError);
            return new Bound<T>(HasValue && !fails, HasErrors || fails, fails ? default! : _value, Concat(_problems, added));
        }

        /// <summary>The value, when there is one: Ok or recovered.</summary>
        public bool TryGet(out T value)
        {
            value = _value;
            return HasValue;
        }

        /// <summary>
        /// The value, when it bound without errors. A boundary that keeps only such values,
        /// such as a declaration that is dropped when any of its parts has an error, reads
        /// its result with this; one that keeps recovered values reads it with <see cref="TryGet"/>.
        /// </summary>
        public bool TryGetWithoutErrors(out T value)
        {
            value = _value;
            return HasValue && !HasErrors;
        }

        /// <summary>The value mapped by <paramref name="map"/>; the same problems, and no value when there is none.</summary>
        public Bound<TResult> Select<TResult>(Func<T, TResult> map)
            where TResult : notnull =>
            new Bound<TResult>(HasValue, HasErrors, HasValue ? map(_value) : default!, _problems);

        /// <summary>
        /// Binds what depends on the value with <paramref name="bind"/>. The result has the
        /// problems of both, and a value when both have one. Without a value, <paramref name="bind"/>
        /// doesn't run: bind independent parts before composing them.
        /// </summary>
        public Bound<TNext> SelectMany<TNext>(Func<T, Bound<TNext>> bind)
            where TNext : notnull =>
            SelectMany(bind, (_, next) => next);

        /// <inheritdoc cref="SelectMany{TNext}"/>
        public Bound<TResult> SelectMany<TNext, TResult>(Func<T, Bound<TNext>> bind, Func<T, TNext, TResult> result)
            where TNext : notnull
            where TResult : notnull
        {
            if (!HasValue)
            {
                return new Bound<TResult>(false, HasErrors, default!, _problems);
            }

            var next = bind(_value);
            return new Bound<TResult>(
                next.HasValue,
                HasErrors || next.HasErrors,
                next.HasValue ? result(_value, next._value) : default!,
                Concat(_problems, next._problems));
        }

        /// <summary>
        /// This and <paramref name="other"/>, both bound already, joined by <paramref name="join"/>:
        /// a value when both have one, and the problems of each, this one's first. Unlike
        /// <see cref="SelectMany{TNext}"/>, the other's problems are kept when this has no value.
        /// </summary>
        public Bound<TResult> Zip<TOther, TResult>(Bound<TOther> other, Func<T, TOther, TResult> join)
            where TOther : notnull
            where TResult : notnull =>
            new Bound<TResult>(
                HasValue && other.HasValue,
                HasErrors || other.HasErrors,
                HasValue && other.HasValue ? join(_value, other._value) : default!,
                Concat(_problems, other._problems));

        /// <summary>The same value and state, without its problems: what a node that reads this one gets, since the problems are this one's to report.</summary>
        public Bound<T> WithoutProblems() => new Bound<T>(HasValue, HasErrors, _value, null);

        internal static IReadOnlyList<Problem>? Concat(IReadOnlyList<Problem>? first, IReadOnlyList<Problem>? second)
        {
            if (first is not { Count: > 0 })
            {
                return second;
            }

            if (second is not { Count: > 0 })
            {
                return first;
            }

            var both = new List<Problem>(first);
            both.AddRange(second);
            return both;
        }

        internal static Bound<T> Make(bool hasValue, bool hasErrors, T value, IReadOnlyList<Problem>? problems) =>
            new Bound<T>(hasValue, hasErrors, value, problems);

        public override string ToString() =>
            HasValue ? (HasErrors ? $"Recovered({_value})" : $"Ok({_value})") : HasErrors ? "Failed" : "Absent";
    }

    /// <summary>Makes a <see cref="Bound{T}"/> from a bind.</summary>
    public static class Bound
    {
        /// <summary>A part that is there: Ok, or failed when its bind gave null.</summary>
        public static Bound<T> From<T>(T? value)
            where T : class =>
            value is null ? Bound<T>.Failed : Bound<T>.Of(value);

        /// <inheritdoc cref="From{T}(T)"/>
        public static Bound<T> From<T>(T? value)
            where T : struct =>
            value is { } bound ? Bound<T>.Of(bound) : Bound<T>.Failed;

        /// <summary>Binds a part when the text has it; absent when <paramref name="syntax"/> is null.</summary>
        public static Bound<T> Optional<TSyntax, T>(TSyntax? syntax, Func<TSyntax, T?> bind)
            where TSyntax : class
            where T : class =>
            syntax is null ? Bound<T>.Absent : From(bind(syntax));

        /// <inheritdoc cref="Optional{TSyntax, T}(TSyntax, Func{TSyntax, T})"/>
        public static Bound<T> Optional<TSyntax, T>(TSyntax? syntax, Func<TSyntax, T?> bind)
            where TSyntax : class
            where T : struct =>
            syntax is null ? Bound<T>.Absent : From(bind(syntax));

        /// <summary>
        /// Binds every item, so each finds its problems, and gives their values in order. It
        /// has the problems of every item, and a value when every item has one.
        /// </summary>
        public static Bound<IReadOnlyList<T>> All<TItem, T>(IEnumerable<TItem> items, Func<TItem, Bound<T>> bind)
            where T : notnull
        {
            var values = new List<T>();
            var hasValue = true;
            var hasErrors = false;
            IReadOnlyList<Problem>? problems = null;
            foreach (var item in items)
            {
                var part = bind(item);
                hasErrors |= part.HasErrors;
                problems = Bound<T>.Concat(problems, part.Problems);
                if (part.TryGet(out var value))
                {
                    values.Add(value);
                }
                else
                {
                    hasValue = false;
                }
            }

            return Bound<IReadOnlyList<T>>.Make(hasValue, hasErrors, hasValue ? values : default!, problems);
        }
    }
}
