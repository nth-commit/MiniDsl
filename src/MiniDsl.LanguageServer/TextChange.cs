namespace MiniDsl.LanguageServer
{
    /// <summary>
    /// How a text changed, as one region replaced: a client with full sync sends the whole new
    /// text, so the change is what lies between the longest common start and end of the two texts.
    /// It moves a span of the old text to the new one, so a problem found in the old text stays at
    /// its place until a check of the new text replaces it.
    /// </summary>
    /// <param name="Start">Where the replaced region starts, in both texts.</param>
    /// <param name="OldLength">The region's length in the old text.</param>
    /// <param name="NewLength">The region's length in the new text.</param>
    public readonly record struct TextChange(int Start, int OldLength, int NewLength)
    {
        public static TextChange Between(string oldText, string newText)
        {
            var start = 0;
            var shorter = System.Math.Min(oldText.Length, newText.Length);
            while (start < shorter && oldText[start] == newText[start])
            {
                start++;
            }

            var end = 0;
            while (end < shorter - start && oldText[oldText.Length - 1 - end] == newText[newText.Length - 1 - end])
            {
                end++;
            }

            return new TextChange(start, oldText.Length - start - end, newText.Length - start - end);
        }

        /// <summary>
        /// The span's place in the new text: unchanged before the region, moved after it, and
        /// null when it overlaps the region, whose text is gone.
        /// </summary>
        public TextSpan? Map(TextSpan span) =>
            span.End <= Start ? span
            : span.Start >= Start + OldLength ? span with { Start = span.Start + NewLength - OldLength }
            : null;
    }
}
