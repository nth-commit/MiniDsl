using System;

namespace MiniDsl
{
    /// <summary>A span of the input: where something starts, and how long it is.</summary>
    public readonly struct Span : IEquatable<Span>
    {
        public Span(int start, int length)
        {
            Start = start;
            Length = length;
        }

        /// <summary>Where the span starts in the input.</summary>
        public int Start { get; }

        /// <summary>How long the span is.</summary>
        public int Length { get; }

        /// <summary>Where the span ends in the input: the first position after it.</summary>
        public int End => Start + Length;

        /// <summary>The span from <paramref name="start"/> up to <paramref name="end"/>.</summary>
        public static Span FromBounds(int start, int end) => new Span(start, end - start);

        public bool Equals(Span other) => Start == other.Start && Length == other.Length;

        public override bool Equals(object? obj) => obj is Span other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return Start * 31 + Length;
            }
        }

        public static bool operator ==(Span left, Span right) => left.Equals(right);

        public static bool operator !=(Span left, Span right) => !left.Equals(right);

        public override string ToString() => $"[{Start}..{End})";
    }
}
