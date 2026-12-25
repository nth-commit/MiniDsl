using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// The keys a language's schema allows at each mapping of one kind of document: what a key a
    /// mapping doesn't have could have meant. The generated parser makes one, for the
    /// <c>Facts</c> of its <c>UnknownKey</c>.
    /// </summary>
    public sealed class YamlKeys
    {
        /// <summary>A definition inside itself is read this many times down one path.</summary>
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

        /// <summary>
        /// The key index of a schema of one document, as the generated parser writes it: <c>properties</c>,
        /// <c>additionalProperties</c>, <c>items</c>, <c>anyOf</c>, the keys that go one at a time, and each
        /// <c>$ref</c> to one of its <c>$defs</c>.
        /// </summary>
        public static YamlKeys Of(JsonObject schema)
        {
            var root = new YamlKeyPlace();
            var places = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            Walk(schema, root, new List<string>(), schema["$defs"] as JsonObject, new List<string>(), places);
            return new YamlKeys(root, places.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal));
        }

        /// <summary>
        /// The facts of <paramref name="name"/>, the key that starts at <paramref name="offset"/> in
        /// <paramref name="text"/>, whose mapping can't have it: the keys the mapping can have,
        /// <paramref name="allowed"/>, the one it most likely meant, and the other places it is allowed.
        /// </summary>
        public UnknownName UnknownAt(string text, int offset, string name, IReadOnlyList<string> allowed)
        {
            if (YamlPaths.EntryAt(text, offset) is not { } entry)
            {
                return UnknownName.Of(name, allowed);
            }

            // The mapping's other keys can rule out a place for this one.
            var present = entry.Mapping.Keys.Where(k => k.Span != entry.Key.Span).Select(k => k.Name).ToList();
            return UnknownName.Of(name, allowed, Elsewhere(name, YamlKeyPath.Segments(entry.Mapping.Path), present));
        }

        /// <summary>
        /// The places closest to <paramref name="mapping"/> where <paramref name="name"/> is a key,
        /// by how much of its path they share. Null when the schema allows it nowhere; empty when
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
                // Allowed only at this mapping, which the parser has said it isn't: no place to name.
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
                place.Group(group);
            }

            foreach (var choice in new[] { "anyOf", "allOf" }.Select(k => schema[k]).OfType<JsonArray>().SelectMany(a => a))
            {
                Walk(choice, place, path, defs, refs, places);
            }
        }

        /// <summary>The keys that go one at a time: those a <c>oneOf</c> requires, one in each of its branches. Null for another <c>oneOf</c>.</summary>
        private static IReadOnlyList<string>? Group(JsonArray branches)
        {
            var keys = new List<string>();
            foreach (var branch in branches)
            {
                if (branch?["required"] is not JsonArray { Count: 1 } required || required[0] is not JsonValue key || !key.TryGetValue<string>(out var text))
                {
                    return null;
                }

                keys.Add(text);
            }

            return keys.Count == 0 ? null : keys;
        }
    }
}
