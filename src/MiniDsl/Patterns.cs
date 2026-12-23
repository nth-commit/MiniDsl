using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MiniDsl
{
    /// <summary>A terminal the generated lexer reads with a pattern: its TokenKind member, and the pattern.</summary>
    internal sealed record TerminalPattern(string Kind, string Pattern);

    /// <summary>
    /// How a lexer gets Lex: the generator writes it from <see cref="Terminals"/>, or, when
    /// <see cref="Unwritten"/> says why it can't, the class writes it.
    /// </summary>
    /// <param name="Terminals">The terminals' patterns, in the order of the attribute's Terminals.</param>
    /// <param name="Unwritten">Why the generator can't write Lex, every reason, joined; null when it does.</param>
    /// <param name="Newline">Whether the lexer makes NEWLINE tokens.</param>
    /// <param name="Layout">Whether the lexer makes INDENT and DEDENT tokens from the lines' indentation, as well as NEWLINE.</param>
    /// <param name="Brackets">The pairs of brackets inside which a line break is only space, each an opening and a closing character.</param>
    /// <param name="SkipWhitespace">Whether the lexer skips spaces, tabs and line breaks between tokens.</param>
    /// <param name="Written">
    /// Whether the class writes Lex itself. Then <see cref="Terminals"/> are the terminals the
    /// grammar says how to read, for LexRange, and <see cref="Unwritten"/> says why LexRange can't be written.
    /// </param>
    internal sealed record LexPlan(ImmutableArray<TerminalPattern> Terminals, string? Unwritten, bool Newline, bool Layout, ImmutableArray<string> Brackets, bool SkipWhitespace = true, bool Written = false)
    {
        /// <summary>The plan for a class that writes Lex itself, without LexRange.</summary>
        public static readonly LexPlan WrittenAlone = new LexPlan(ImmutableArray<TerminalPattern>.Empty, "", false, false, ImmutableArray<string>.Empty, Written: true);

        /// <summary>
        /// The plan for a class that writes Lex itself: LexRange reads the terminals of
        /// <paramref name="terminals"/> that have a production in the grammar, and the quoted text.
        /// </summary>
        public static LexPlan ForWritten(GrammarFile file, IReadOnlyList<string> terminals, IReadOnlyDictionary<string, string> kinds)
        {
            var read = terminals.Where(t => t is not ("NEWLINE" or "INDENT" or "DEDENT") && file.Productions.ContainsKey(t)).ToList();
            var plan = Patterns.Plan(file, read, kinds, ImmutableArray<string>.Empty, true);
            return plan with { Written = true };
        }

        /// <summary>The plan for a class that doesn't write Lex, when the build has failed: a Lex that only compiles.</summary>
        public static readonly LexPlan Failed = new LexPlan(ImmutableArray<TerminalPattern>.Empty, "the build failed", false, false, ImmutableArray<string>.Empty);
    }

    /// <summary>
    /// Turns a terminal's lexical production into a .NET regular expression, with the helper
    /// productions it refers to written in place: <c>[a-z]</c> and <c>#x20</c> become character
    /// classes, a literal its escaped text, and <c>?</c>, <c>*</c>, <c>+</c> and <c>|</c> their own.
    /// <c>a - b</c> matches what <c>a</c> matches unless <c>b</c> matches the same text.
    /// </summary>
    /// <remarks>
    /// A pattern matches as .NET does: a choice takes the first option that leads to a match, and
    /// a repetition takes as many as it can. In <c>a - b</c>, <c>a</c> keeps the first match .NET
    /// finds for it: when <c>b</c> matches that, the exception fails, and doesn't try a shorter
    /// match of <c>a</c>. A lexical production can't refer to itself, since a pattern can't.
    /// </remarks>
    internal static class Patterns
    {
        /// <summary>
        /// The plan for a lexer with <paramref name="terminals"/>, in the attribute's order, whose
        /// class doesn't write Lex itself.
        /// </summary>
        public static LexPlan Plan(GrammarFile file, IReadOnlyList<string> terminals, IReadOnlyDictionary<string, string> kinds, ImmutableArray<string> brackets, bool skipWhitespace)
        {
            // Every reason, so a grammar can be fixed in one go.
            var reasons = new List<string>();
            var layout = terminals.Any(t => t is "INDENT" or "DEDENT");
            var unlisted = new[] { "INDENT", "DEDENT", "NEWLINE" }.Where(t => !terminals.Contains(t)).ToList();
            if (layout && unlisted.Count > 0)
            {
                reasons.Add($"it makes INDENT, DEDENT and NEWLINE together, and the terminals don't list {string.Join(" or ", unlisted)}");
            }

            var whitespace = terminals.Where(t => t is "NEWLINE" or "INDENT" or "DEDENT").Concat(brackets.Length > 0 ? new[] { "Brackets" } : Array.Empty<string>()).ToList();
            if (!skipWhitespace && whitespace.Count > 0)
            {
                reasons.Add($"SkipWhitespace is false, and {string.Join(", ", whitespace)} {(whitespace.Count == 1 ? "needs" : "need")} the whitespace it skips");
            }

            var patterns = ImmutableArray.CreateBuilder<TerminalPattern>();
            foreach (var terminal in terminals.Where(t => t is not ("NEWLINE" or "INDENT" or "DEDENT")))
            {
                if (!file.Productions.TryGetValue(terminal, out var production))
                {
                    reasons.Add($"the grammar has no production for the terminal {terminal}");
                    continue;
                }

                var found = new List<string>();
                var groups = 0;
                if (Pattern(production, file, new List<string> { terminal }, found, ref groups) is { } pattern)
                {
                    patterns.Add(new TerminalPattern(kinds[terminal], pattern));
                }

                reasons.AddRange(found.Distinct(StringComparer.Ordinal).Select(r => $"the terminal {terminal}'s production {r}"));
            }

            return reasons.Count > 0
                ? new LexPlan(ImmutableArray<TerminalPattern>.Empty, string.Join("; ", reasons), false, false, ImmutableArray<string>.Empty)
                : new LexPlan(patterns.ToImmutable(), null, terminals.Contains("NEWLINE"), layout, brackets, skipWhitespace);
        }

        /// <summary>The pattern of <paramref name="node"/>; null, with the reasons in <paramref name="reasons"/>, when it has none.</summary>
        /// <param name="path">The productions being written, outermost first: a reference to one of them is a cycle.</param>
        /// <param name="groups">How many exceptions the terminal's pattern has so far, which name their groups.</param>
        private static string? Pattern(GrammarNode node, GrammarFile file, List<string> path, List<string> reasons, ref int groups)
        {
            switch (node)
            {
                case Literal literal:
                    return Regex.Escape(literal.Text);

                case CharacterClass c:
                    return Class(c.Text, reasons);

                case Sequence sequence:
                    var items = new StringBuilder();
                    var whole = true;
                    foreach (var item in sequence.Items)
                    {
                        if (Pattern(item, file, path, reasons, ref groups) is { } part)
                        {
                            items.Append(Group(item, part));
                        }
                        else
                        {
                            whole = false;
                        }
                    }

                    return whole ? items.ToString() : null;

                case Alternatives alternatives:
                    var options = new List<string?>();
                    foreach (var option in alternatives.Options)
                    {
                        options.Add(Pattern(option, file, path, reasons, ref groups));
                    }

                    return options.All(o => o != null) ? string.Join("|", options) : null;

                case Except except:
                    // What the item matches, kept in a group, unless the excluded pattern matches
                    // that same text: matches it and ends where the item does, which the rest of the
                    // text after each shows. The cheap test, that the excluded pattern matches here
                    // at all, comes first, so the rest of the text is read only when it does.
                    var n = ++groups;
                    var kept = Pattern(except.Item, file, path, reasons, ref groups);
                    var excluded = Pattern(except.Excluded, file, path, reasons, ref groups);
                    return kept is null || excluded is null
                        ? null
                        : $@"(?=(?<x{n}>{kept}))(?!(?=(?:{excluded}))(?=\k<x{n}>(?<r{n}>[\s\S]*))(?:{excluded})\k<r{n}>\z)\k<x{n}>";

                case Optional optional:
                    return Pattern(optional.Item, file, path, reasons, ref groups) is { } inner ? Atom(inner) + "?" : null;

                case Repeat repeat:
                    return Pattern(repeat.Item, file, path, reasons, ref groups) is { } repeated ? Atom(repeated) + (repeat.AtLeastOnce ? "+" : "*") : null;

                case Reference reference:
                    if (path.Contains(reference.Name))
                    {
                        reasons.Add($"refers to itself, through {string.Join(" > ", path.SkipWhile(p => p != reference.Name).Append(reference.Name))}");
                        return null;
                    }

                    if (!file.Productions.TryGetValue(reference.Name, out var production))
                    {
                        reasons.Add($"refers to {reference.Name}, which the grammar doesn't define");
                        return null;
                    }

                    path.Add(reference.Name);
                    var referred = Pattern(production, file, path, reasons, ref groups);
                    path.RemoveAt(path.Count - 1);
                    return referred is null ? null : "(?:" + referred + ")";

                default:
                    reasons.Add("holds something a pattern can't");
                    return null;
            }
        }

        /// <summary>A part of a sequence: a choice in it needs a group, so its bars don't split the sequence.</summary>
        private static string Group(GrammarNode node, string pattern) =>
            node.Value is Alternatives ? "(?:" + pattern + ")" : pattern;

        /// <summary>The pattern as one atom, for a quantifier to follow.</summary>
        private static string Atom(string pattern) =>
            IsAtom(pattern) ? pattern : "(?:" + pattern + ")";

        /// <summary>Whether a quantifier after the pattern applies to all of it: one character, escape or class, or a group around the whole.</summary>
        private static bool IsAtom(string pattern)
        {
            if (pattern.Length == 1 || (pattern.Length == 2 && pattern[0] == '\\') || (pattern.Length == 6 && pattern.StartsWith("\\u", StringComparison.Ordinal)))
            {
                return true;
            }

            var close = pattern[0] == '[' ? ClassEnd(pattern) : pattern.StartsWith("(?:", StringComparison.Ordinal) ? GroupEnd(pattern) : -1;
            return close == pattern.Length - 1;
        }

        /// <summary>Where the class that starts the pattern ends.</summary>
        private static int ClassEnd(string pattern)
        {
            for (var i = 1; i < pattern.Length; i++)
            {
                if (pattern[i] == '\\')
                {
                    i++;
                }
                else if (pattern[i] == ']')
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Where the group that starts the pattern ends.</summary>
        private static int GroupEnd(string pattern)
        {
            var depth = 0;
            for (var i = 0; i < pattern.Length; i++)
            {
                switch (pattern[i])
                {
                    case '\\':
                        i++;
                        break;
                    case '[':
                        i += ClassEnd(pattern.Substring(i));
                        break;
                    case '(':
                        depth++;
                        break;
                    case ')':
                        if (--depth == 0)
                        {
                            return i;
                        }

                        break;
                }
            }

            return -1;
        }

        /// <summary>
        /// A W3C character class, <c>[a-z]</c>, <c>[^"#xA]</c> or <c>#x20</c>, as a .NET one. Each
        /// character is written as <c>\uXXXX</c>, so none means anything to .NET.
        /// </summary>
        private static string? Class(string text, List<string> reasons)
        {
            if (text[0] == '#')
            {
                return Character(text, 0, out _, reasons) is { } single ? single : null;
            }

            var result = new StringBuilder("[");
            var i = 1;
            if (i < text.Length - 1 && text[i] == '^')
            {
                result.Append('^');
                i++;
            }

            while (i < text.Length - 1)
            {
                if (Character(text, i, out i, reasons) is not { } from)
                {
                    return null;
                }

                result.Append(from);
                if (i < text.Length - 2 && text[i] == '-')
                {
                    if (Character(text, i + 1, out i, reasons) is not { } to)
                    {
                        return null;
                    }

                    result.Append('-').Append(to);
                }
            }

            return result.Append(']').ToString();
        }

        /// <summary>The character at <paramref name="at"/>, a letter or <c>#xN</c>, as <c>\uXXXX</c>.</summary>
        private static string? Character(string text, int at, out int next, List<string> reasons)
        {
            int code;
            if (text[at] == '#' && at + 2 < text.Length && text[at + 1] == 'x' && Uri.IsHexDigit(text[at + 2]))
            {
                next = at + 2;
                while (next < text.Length && Uri.IsHexDigit(text[next]))
                {
                    next++;
                }

                code = int.Parse(text.Substring(at + 2, next - at - 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
            else
            {
                code = text[at];
                next = at + 1;
            }

            if (code > 0xFFFF)
            {
                reasons.Add($"holds #x{code:X}, past the characters a .NET pattern reads one by one");
                return null;
            }

            return "\\u" + code.ToString("X4", CultureInfo.InvariantCulture);
        }
    }
}
