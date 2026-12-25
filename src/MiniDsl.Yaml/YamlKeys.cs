using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// The keys a language's grammar allows at each mapping, from the generated
    /// <c>Keys(start, hooks)</c> of a class marked [GeneratedYamlSchema]: what a key a mapping
    /// doesn't have could have meant, and the mappings that break an [ExclusiveKeys] group.
    /// Built for one kind of document; it holds no state but what its grammar gives.
    /// </summary>
    public sealed class YamlKeys
    {
        /// <summary>A recursive production is read this many times down one path.</summary>
        private const int Recursion = 2;

        /// <summary>More places than this, all as close to a key, are too many to name.</summary>
        private const int MostPlaces = 2;

        private readonly YamlKeyPlace _root;

        /// <summary>The places each key is allowed, such as <c>key</c> at <c>steps[*]</c> and <c>steps[*].join.left</c>.</summary>
        private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _places;

        private YamlKeys(YamlKeyPlace root, IReadOnlyDictionary<string, IReadOnlyList<string>> places)
        {
            _root = root;
            _places = places;
        }

        /// <summary>No grammar: a mapping's keys are only those a binder gives.</summary>
        public static YamlKeys None { get; } = new YamlKeys(new YamlKeyPlace(), new Dictionary<string, IReadOnlyList<string>>());

        /// <summary>
        /// The keys the grammar allows at the mapping at <paramref name="mappingPath"/>, such as
        /// <c>steps[1].join</c>, or <c>""</c> for the top; null where the grammar has no mapping.
        /// </summary>
        public IReadOnlyList<string>? Allowed(string mappingPath) => _root.Find(YamlKeyPath.Segments(mappingPath))?.Keys;

        /// <summary>
        /// The facts of a key its mapping doesn't have: the keys it has, the one it most likely
        /// meant, and the other places the key is allowed.
        /// </summary>
        /// <param name="keyPath">The key's path, such as <c>steps[1].join.right.key</c>.</param>
        /// <param name="present">The other keys the mapping's text has, which can rule out a place for the key.</param>
        /// <param name="allowed">The mapping's keys, where the language knows them better than the grammar; null for <see cref="Allowed"/>.</param>
        public UnknownName Unknown(string keyPath, IReadOnlyList<string> present, IReadOnlyList<string>? allowed = null)
        {
            var segments = YamlKeyPath.Segments(keyPath);
            var name = segments.Count == 0 ? keyPath : segments[segments.Count - 1];
            var mapping = segments.Take(segments.Count - 1).ToList();
            return UnknownName.Of(name, allowed ?? _root.Find(mapping)?.Keys, Elsewhere(name, mapping, present));
        }

        /// <summary>
        /// <see cref="Unknown"/> for the key that starts at <paramref name="offset"/> in
        /// <paramref name="text"/>, after any spaces and a sequence's <c>- </c>, as a syntax error
        /// at a key gives it, with the other keys its mapping has. Null when no key starts there.
        /// </summary>
        public UnknownName? UnknownAt(string text, int offset, IReadOnlyList<string>? allowed = null)
        {
            if (YamlPaths.EntryAt(text, offset) is not { } entry)
            {
                return null;
            }

            var present = entry.Mapping.Keys.Where(k => k.Span != entry.Key.Span).Select(k => k.Name).ToList();
            var path = entry.Mapping.Path.Length == 0 ? entry.Key.Name : entry.Mapping.Path + "." + entry.Key.Name;
            return Unknown(path, present, allowed);
        }

        /// <summary>
        /// The mappings of <paramref name="text"/> that break an exclusive group of their place: one
        /// with two or more of the group's keys, and one with none of a required group's. In the
        /// text's order. These are facts about a document whose YAML reads, whatever its syntax.
        /// </summary>
        public IReadOnlyList<YamlKeyGroupProblem> Check(string text)
        {
            var problems = new List<YamlKeyGroupProblem>();
            foreach (var mapping in YamlPaths.Mappings(text))
            {
                if (_root.Find(YamlKeyPath.Segments(mapping.Path)) is not { Groups.Count: > 0 } place)
                {
                    continue;
                }

                foreach (var group in place.Groups)
                {
                    var present = mapping.Keys.Where(k => group.Keys.Contains(k.Name)).ToList();
                    if (present.Count > 1)
                    {
                        problems.Add(new TooManyKeys(mapping.Path, group.Keys, present.Select(k => k.Name).ToList(), present[1].Span));
                    }
                    else if (present.Count == 0 && group.Required)
                    {
                        problems.Add(new MissingKey(mapping.Path, group.Keys, YamlSpan.FromBounds(mapping.Start, Math.Max(mapping.Start, mapping.End))));
                    }
                }
            }

            return problems;
        }

        /// <summary>The key index of a schema the grammar's shape gives, as YamlSchemaWriter.Keys writes it.</summary>
        internal static YamlKeys Of(JsonObject schema)
        {
            var root = new YamlKeyPlace();
            var places = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            Walk(schema, root, new List<string>(), schema["$defs"] as JsonObject, new List<string>(), places);
            return new YamlKeys(root, places.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal));
        }

        /// <summary>
        /// The places closest to <paramref name="mapping"/> where <paramref name="name"/> is a key,
        /// by how much of its path they share. Null when the grammar allows it nowhere; empty when
        /// there are too many to name, or the only place is the mapping itself.
        /// </summary>
        private IReadOnlyList<NamePlace>? Elsewhere(string name, IReadOnlyList<string> mapping, IReadOnlyList<string> present)
        {
            if (!_places.TryGetValue(name, out var places))
            {
                return null;
            }

            var others = places
                .Select(YamlKeyPath.Segments)
                .Select(segments => (Segments: segments, Shared: Shared(segments, mapping)))
                .Where(p => p.Shared != p.Segments.Count || p.Segments.Count != mapping.Count)
                .ToList();
            if (others.Count == 0)
            {
                // Allowed only at this mapping, which the language has said it isn't: no place to name.
                return new NamePlace[0];
            }

            var most = others.Max(p => p.Shared);
            var closest = others.Where(p => p.Shared == most).ToList();
            if (closest.Count > MostPlaces)
            {
                return new NamePlace[0];
            }

            if (closest.Any(p => p.Segments.Count == 0))
            {
                return new[] { new NamePlace("") };
            }

            return closest.Select(p => Place(p.Segments, p.Shared, mapping, present)).ToList();
        }

        /// <summary>A place, which can be under a key the mapping's other keys rule out, such as a step's source beside its join.</summary>
        private NamePlace Place(IReadOnlyList<string> place, int shared, IReadOnlyList<string> mapping, IReadOnlyList<string> present)
        {
            var excluding = shared == mapping.Count ? _root.Find(mapping)?.Excluding(place[shared], present) : null;
            return new NamePlace(YamlKeyPath.Join(place), excluding);
        }

        /// <summary>How many of a place's leading segments the mapping's path is at.</summary>
        private static int Shared(IReadOnlyList<string> place, IReadOnlyList<string> mapping) =>
            place.Zip(mapping, (p, m) => (p, m)).TakeWhile(pair => YamlKeyPath.Matches(pair.p, pair.m)).Count();

        private static void Walk(JsonNode? node, YamlKeyPlace place, List<string> path, JsonObject? defs, List<string> refs, Dictionary<string, List<string>> places)
        {
            if (node is not JsonObject schema)
            {
                return;
            }

            if (schema["$ref"] is JsonValue reference && reference.TryGetValue<string>(out var target))
            {
                var name = target.Substring(target.LastIndexOf('/') + 1);
                if (refs.Count(r => r == name) < Recursion && defs?[name] is { } definition)
                {
                    Walk(definition, place, path, defs, new List<string>(refs) { name }, places);
                }

                return;
            }

            if (schema["properties"] is JsonObject properties)
            {
                foreach (var property in properties)
                {
                    place.Add(property.Key);
                    var at = YamlKeyPath.Join(path);
                    if (!places.TryGetValue(property.Key, out var known))
                    {
                        places[property.Key] = known = new List<string>();
                    }

                    if (!known.Contains(at))
                    {
                        known.Add(at);
                    }

                    Walk(property.Value, place.Child(property.Key), new List<string>(path) { property.Key }, defs, refs, places);
                }
            }

            if (schema["additionalProperties"] is JsonObject named)
            {
                Walk(named, place.Named(), new List<string>(path) { YamlKeyPath.AnyName }, defs, refs, places);
            }

            if (schema["items"] is JsonObject items)
            {
                Walk(items, place.Items(), new List<string>(path) { YamlKeyPath.AnyItem }, defs, refs, places);
            }

            if (schema["oneOf"] is JsonArray branches && Group(branches) is { } group)
            {
                place.Group(group.Keys, group.Required);
            }

            foreach (var choice in new[] { "anyOf", "oneOf", "allOf" }.Select(k => schema[k]).OfType<JsonArray>().SelectMany(a => a))
            {
                Walk(choice, place, path, defs, refs, places);
            }
        }

        /// <summary>
        /// The exclusive group a <c>oneOf</c> holds, as YamlSchemaWriter writes one: a branch that
        /// requires each key, and for a group that needn't have one, a branch that has none of them.
        /// </summary>
        private static (IReadOnlyList<string> Keys, bool Required)? Group(JsonArray branches)
        {
            var keys = new List<string>();
            var required = true;
            foreach (var branch in branches)
            {
                if (branch is JsonObject { Count: 1 } only && only["required"] is JsonArray { Count: 1 } one && one[0] is JsonValue key && key.TryGetValue<string>(out var text))
                {
                    keys.Add(text);
                }
                else if (branch is JsonObject { Count: 1 } none && none["not"] is JsonObject { Count: 1 } not && not["anyOf"] is JsonArray)
                {
                    required = false;
                }
                else
                {
                    return null;
                }
            }

            return keys.Count == 0 ? null : (keys, required);
        }
    }

    /// <summary>A mapping that breaks an exclusive group of keys its place has, by [ExclusiveKeys].</summary>
    public abstract class YamlKeyGroupProblem
    {
        private protected YamlKeyGroupProblem(string mappingPath, IReadOnlyList<string> group, YamlSpan span)
        {
            MappingPath = mappingPath;
            Group = group;
            Span = span;
        }

        /// <summary>The mapping's path, such as <c>steps[1]</c>; empty at the top.</summary>
        public string MappingPath { get; }

        /// <summary>The group's keys, in the order [ExclusiveKeys] gives them.</summary>
        public IReadOnlyList<string> Group { get; }

        /// <summary>Where the problem is in the text.</summary>
        public YamlSpan Span { get; }
    }

    /// <summary>A mapping with two or more keys of a group it can have only one of. Its span is the second key's.</summary>
    public sealed class TooManyKeys : YamlKeyGroupProblem
    {
        public TooManyKeys(string mappingPath, IReadOnlyList<string> group, IReadOnlyList<string> present, YamlSpan span)
            : base(mappingPath, group, span) =>
            Present = present;

        /// <summary>The group's keys the mapping has, in the text's order.</summary>
        public IReadOnlyList<string> Present { get; }

        public override string ToString() => $"{MappingPath}: {string.Join(", ", Present)} of {string.Join(", ", Group)} at {Span}";
    }

    /// <summary>A mapping with none of the keys of a group it must have one of. Its span is the mapping's.</summary>
    public sealed class MissingKey : YamlKeyGroupProblem
    {
        public MissingKey(string mappingPath, IReadOnlyList<string> group, YamlSpan span)
            : base(mappingPath, group, span)
        {
        }

        public override string ToString() => $"{MappingPath}: none of {string.Join(", ", Group)} at {Span}";
    }
}
