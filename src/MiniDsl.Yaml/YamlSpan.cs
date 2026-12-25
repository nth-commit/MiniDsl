namespace MiniDsl.Yaml
{
    /// <summary>A span of the YAML text: where it starts, and how long it is.</summary>
    public readonly struct YamlSpan : System.IEquatable<YamlSpan>
    {
        public YamlSpan(int start, int length)
        {
            Start = start;
            Length = length;
        }

        public int Start { get; }

        public int Length { get; }

        /// <summary>The first position after the span.</summary>
        public int End => Start + Length;

        public static YamlSpan FromBounds(int start, int end) => new YamlSpan(start, end - start);

        public bool Equals(YamlSpan other) => Start == other.Start && Length == other.Length;

        public override bool Equals(object? obj) => obj is YamlSpan other && Equals(other);

        public override int GetHashCode() => unchecked((Start * 397) ^ Length);

        public static bool operator ==(YamlSpan left, YamlSpan right) => left.Equals(right);

        public static bool operator !=(YamlSpan left, YamlSpan right) => !left.Equals(right);

        public override string ToString() => $"[{Start}..{End})";
    }

    /// <summary>A problem a language's LexRange found: where, what, and its Detail.</summary>
    public readonly struct YamlProblem
    {
        public YamlProblem(YamlSpan span, string message, object? detail = null)
        {
            Span = span;
            Message = message;
            Detail = detail;
        }

        public YamlSpan Span { get; }

        public string Message { get; }

        /// <summary>What the language's lexer knows about the problem; null for none.</summary>
        public object? Detail { get; }
    }

    /// <summary>The tokens YamlLexer makes for the YAML's structure, beside its scalars'.</summary>
    public enum YamlLayout
    {
        /// <summary>Between two entries of a mapping, or two items of a sequence: NEWLINE.</summary>
        Newline,

        /// <summary>A mapping or a sequence inside another starts: INDENT.</summary>
        Indent,

        /// <summary>A mapping or a sequence inside another ends: DEDENT.</summary>
        Dedent,

        /// <summary>A mapping's key starts: KEY.</summary>
        Key,

        /// <summary>Something YamlLexer reported, which matches nothing, so the parser reports nothing more for it.</summary>
        Error,

        /// <summary>The end of the YAML. The tokens end with one.</summary>
        EndOfFile,
    }
}
