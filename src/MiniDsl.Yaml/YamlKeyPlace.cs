using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// A YAML path's segments: <c>steps[1].join</c> is <c>steps</c>, <c>[1]</c>, <c>join</c>. In a
    /// place of the schema, any item is <c>[*]</c> and any entry of a mapping of names is <c>*</c>.
    /// </summary>
    internal static class YamlKeyPath
    {
        public const string AnyItem = "[*]";

        public const string AnyName = "*";

        private static readonly Regex Segment = new Regex(@"\[[^\]]*\]|[^.\[]+", RegexOptions.CultureInvariant);

        public static IReadOnlyList<string> Segments(string path) => Segment.Matches(path).Cast<Match>().Select(m => m.Value).ToList();

        public static bool IsIndex(string segment) => segment.StartsWith("[", StringComparison.Ordinal);

        public static string Join(IEnumerable<string> segments) =>
            string.Concat(segments.Select((segment, index) => index == 0 || IsIndex(segment) ? segment : "." + segment));

        /// <summary>Whether a path's segment is at a place's segment.</summary>
        public static bool Matches(string place, string segment) => place switch
        {
            AnyItem => IsIndex(segment),
            AnyName => !IsIndex(segment),
            _ => place == segment,
        };
    }

    /// <summary>A mapping of the schema, by where it is: the places below it, and the groups of its keys that go one at a time.</summary>
    internal sealed class YamlKeyPlace
    {
        private readonly Dictionary<string, YamlKeyPlace> _children = new Dictionary<string, YamlKeyPlace>(StringComparer.Ordinal);
        private readonly List<IReadOnlyList<string>> _groups = new List<IReadOnlyList<string>>();
        private YamlKeyPlace? _named;
        private YamlKeyPlace? _items;

        /// <summary>Of <paramref name="keys"/>, the mapping can have one.</summary>
        public void Group(IReadOnlyList<string> keys) => _groups.Add(keys);

        public YamlKeyPlace Child(string key)
        {
            if (!_children.TryGetValue(key, out var child))
            {
                _children[key] = child = new YamlKeyPlace();
            }

            return child;
        }

        /// <summary>The place each entry of a mapping of names takes.</summary>
        public YamlKeyPlace Named() => _named ??= new YamlKeyPlace();

        public YamlKeyPlace Items() => _items ??= new YamlKeyPlace();

        /// <summary>
        /// A key the mapping has, <paramref name="present"/>, that rules out <paramref name="key"/>,
        /// being in a group with it. Null when none does, or the mapping has the key itself.
        /// </summary>
        public string? Excluding(string key, IReadOnlyList<string> present)
        {
            foreach (var group in _groups.Where(g => g.Contains(key)))
            {
                if (present.Contains(key))
                {
                    return null;
                }

                if (present.FirstOrDefault(p => p != key && group.Contains(p)) is { } other)
                {
                    return other;
                }
            }

            return null;
        }

        /// <summary>
        /// The place at a path's segments, such as <c>steps</c>, <c>[1]</c>, <c>join</c>. Null where
        /// the schema has nothing, such as under a key it doesn't know.
        /// </summary>
        public YamlKeyPlace? Find(IEnumerable<string> segments) =>
            segments.Aggregate((YamlKeyPlace?)this, (at, segment) => at?.Below(segment));

        private YamlKeyPlace? Below(string segment)
        {
            if (YamlKeyPath.IsIndex(segment))
            {
                return _items;
            }

            return _children.TryGetValue(segment, out var child) ? child : _named;
        }
    }
}
