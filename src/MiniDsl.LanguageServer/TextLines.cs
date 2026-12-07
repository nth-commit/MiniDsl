using System;
using System.Collections.Immutable;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace MiniDsl.LanguageServer
{
    /// <summary>
    /// Where each line of a text starts, to turn an offset in the text into an LSP position and
    /// back. A line ends at "\n", "\r\n" or "\r". A position's character counts UTF-16 code
    /// units, as LSP's default encoding and .NET strings both do, so it is the offset from the
    /// line's start.
    /// </summary>
    public sealed class TextLines
    {
        private readonly ImmutableArray<int> _starts;

        private TextLines(string text, ImmutableArray<int> starts)
        {
            Text = text;
            _starts = starts;
        }

        public string Text { get; }

        public int Count => _starts.Length;

        public static TextLines From(string text)
        {
            var starts = ImmutableArray.CreateBuilder<int>();
            starts.Add(0);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                if (text[i] is '\n' or '\r')
                {
                    starts.Add(i + 1);
                }
            }

            return new TextLines(text, starts.ToImmutable());
        }

        /// <summary>The position of <paramref name="offset"/>, clamped to the text.</summary>
        public Position PositionOf(int offset)
        {
            offset = Math.Clamp(offset, 0, Text.Length);
            var line = LineOf(offset);
            return new Position(line, offset - _starts[line]);
        }

        /// <summary>The range of the span from <paramref name="start"/>, <paramref name="length"/> long.</summary>
        public Range RangeOf(int start, int length) => new(PositionOf(start), PositionOf(start + Math.Max(length, 0)));

        public Range RangeOf(TextSpan span) => RangeOf(span.Start, span.Length);

        /// <summary>
        /// The offset of <paramref name="position"/>. A line past the end is the end of the text;
        /// a character past the end of its line is the end of the line, before its line break.
        /// </summary>
        public int OffsetOf(Position position)
        {
            if (position.Line < 0)
            {
                return 0;
            }

            if (position.Line >= _starts.Length)
            {
                return Text.Length;
            }

            var start = _starts[position.Line];
            return start + Math.Clamp(position.Character, 0, LineEnd(position.Line) - start);
        }

        /// <summary>The line that holds <paramref name="offset"/>.</summary>
        public int LineOf(int offset)
        {
            var index = _starts.BinarySearch(offset);
            return index >= 0 ? index : ~index - 1;
        }

        /// <summary>The offset where <paramref name="line"/> ends, before its line break.</summary>
        public int LineEnd(int line)
        {
            var end = line + 1 < _starts.Length ? _starts[line + 1] : Text.Length;
            while (end > _starts[line] && Text[end - 1] is '\n' or '\r')
            {
                end--;
            }

            return end;
        }

        public int LineStart(int line) => _starts[line];
    }
}
