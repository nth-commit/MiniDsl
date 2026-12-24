using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;

namespace MiniDsl.Yaml
{
    /// <summary>An entry of a mapping in a grammar: <c>KEY 'from' Value</c>, or with a null Key, <c>KEY Name Value</c>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly struct YamlSchemaEntry<TPlace> where TPlace : struct, Enum
    {
        public YamlSchemaEntry(string? key, TPlace place, Func<JsonObject> value)
        {
            Key = key;
            Place = place;
            Value = value;
        }

        /// <summary>The quoted key, or null for a key the grammar reads with a terminal.</summary>
        public string? Key { get; }

        public TPlace Place { get; }

        public Func<JsonObject> Value { get; }
    }

    /// <summary>
    /// Builds a JSON Schema for the code MiniDsl.Yaml's generator writes, calling the hooks at each
    /// place. A schema class makes one for each schema it gives.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class YamlSchemaWriter<TPlace> where TPlace : struct, Enum
    {
        private readonly YamlSchemaHooks<TPlace> _hooks;
        private readonly Dictionary<string, JsonObject?> _definitions = new Dictionary<string, JsonObject?>(StringComparer.Ordinal);
        private readonly List<string> _order = new List<string>();

        public YamlSchemaWriter(YamlSchemaHooks<TPlace> hooks) => _hooks = hooks;

        /// <summary>Whether the hooks keep <paramref name="place"/> in the schema.</summary>
        public bool Includes(TPlace place) => _hooks.Includes(place);

        /// <summary>A scalar: YamlLexer reads any YAML scalar, which JSON holds as a string, a number or a boolean.</summary>
        public JsonObject Scalar() => new JsonObject { ["type"] = new JsonArray("string", "number", "boolean") };

        /// <summary>A key with no value.</summary>
        public JsonObject Null() => new JsonObject { ["type"] = "null" };

        /// <summary>A value that can be left out: <paramref name="schema"/>, or a key with no value.</summary>
        public JsonObject Optional(JsonObject schema) => AnyOf(schema, Null());

        /// <summary><paramref name="schema"/> as the hooks give it for <paramref name="place"/>, with its description.</summary>
        public JsonObject Hook(TPlace place, JsonObject schema)
        {
            var value = _hooks.Value(place, schema);
            if (_hooks.Describe(place) is { } description && !value.ContainsKey("description"))
            {
                value["description"] = description;
            }

            return value;
        }

        /// <summary>
        /// The items of a sequence that a production's choice gives, as the hooks give them for the
        /// production's <paramref name="place"/>; null when none is kept.
        /// </summary>
        public JsonObject? HookItems(TPlace place, params JsonObject?[] items) =>
            items.Any(i => i != null) ? Hook(place, AnyOf(items)) : null;

        /// <summary>A reference to the production <paramref name="name"/>, built once, with its place's hooks.</summary>
        public JsonObject Ref(string name, TPlace place, Func<JsonObject> build)
        {
            if (!_definitions.ContainsKey(name))
            {
                // Registered before it is built, so a production inside itself refers to itself.
                _definitions[name] = null;
                _order.Add(name);
                _definitions[name] = Hook(place, build());
            }

            return new JsonObject { ["$ref"] = "#/$defs/" + name };
        }

        /// <summary>One of <paramref name="options"/>; a null option is left out. With none left, anything.</summary>
        public JsonObject AnyOf(params JsonObject?[] options)
        {
            var kept = options.Where(o => o != null).ToList();
            if (kept.Count == 1)
            {
                return kept[0]!;
            }

            return kept.Count == 0 ? new JsonObject() : new JsonObject { ["anyOf"] = new JsonArray(kept.ToArray<JsonNode?>()) };
        }

        /// <summary>
        /// A mapping or a sequence: an object of <paramref name="entries"/>, an array of
        /// <paramref name="items"/>, or, where a block can be either, one of the two. A null item is
        /// left out.
        /// </summary>
        public JsonObject Block(YamlSchemaEntry<TPlace>[] entries, params JsonObject?[] items)
        {
            var kept = entries.Where(e => _hooks.Includes(e.Place)).ToList();
            var element = items.Where(i => i != null).ToList();
            var obj = kept.Count > 0 ? Object(kept) : null;
            var array = element.Count > 0 ? new JsonObject { ["type"] = "array", ["items"] = AnyOf(element.ToArray()) } : null;
            return AnyOf(obj, array);
        }

        /// <summary>The schema of a whole document: <paramref name="root"/>, with the productions it refers to.</summary>
        public JsonObject Document(JsonObject root)
        {
            var document = new JsonObject { ["$schema"] = "https://json-schema.org/draft/2020-12/schema" };
            foreach (var property in root.ToList())
            {
                root.Remove(property.Key);
                document[property.Key] = property.Value;
            }

            // A hook can replace a value that referred to a production, so only those still referred to are kept.
            var used = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Stack<JsonNode?>();
            todo.Push(document);
            while (todo.Count > 0)
            {
                foreach (var name in References(todo.Pop()))
                {
                    if (used.Add(name))
                    {
                        todo.Push(_definitions[name]);
                    }
                }
            }

            if (used.Count > 0)
            {
                var definitions = new JsonObject();
                foreach (var name in _order.Where(used.Contains))
                {
                    definitions[name] = _definitions[name];
                }

                document["$defs"] = definitions;
            }

            return document;
        }

        /// <summary>The productions <paramref name="node"/> refers to, anywhere inside it.</summary>
        private IEnumerable<string> References(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var property in obj)
                    {
                        if (property.Key == "$ref" && property.Value is JsonValue value && value.TryGetValue<string>(out var target) && target.StartsWith("#/$defs/", StringComparison.Ordinal))
                        {
                            var name = target.Substring("#/$defs/".Length);
                            if (_definitions.ContainsKey(name))
                            {
                                yield return name;
                            }
                        }
                        else
                        {
                            foreach (var name in References(property.Value))
                            {
                                yield return name;
                            }
                        }
                    }

                    break;
                case JsonArray array:
                    foreach (var item in array)
                    {
                        foreach (var name in References(item))
                        {
                            yield return name;
                        }
                    }

                    break;
            }
        }

        private JsonObject Object(List<YamlSchemaEntry<TPlace>> entries)
        {
            var quoted = entries.Where(e => e.Key != null).ToList();
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var key in quoted.GroupBy(e => e.Key!, StringComparer.Ordinal))
            {
                properties[key.Key] = AnyOf(key.Select(e => Hook(e.Place, e.Value())).ToArray());
                if (key.Any(e => _hooks.IsRequired(e.Place)))
                {
                    required.Add(key.Key);
                }
            }

            var any = entries
                .Where(e => e.Key == null && !(_hooks.IsCatchAll(e.Place) ?? quoted.Count > 0))
                .Select(e => Hook(e.Place, e.Value()))
                .ToArray();

            var schema = new JsonObject { ["type"] = "object" };
            if (properties.Count > 0)
            {
                schema["properties"] = properties;
            }

            if (required.Count > 0)
            {
                schema["required"] = required;
            }

            schema["additionalProperties"] = any.Length == 0 ? false : AnyOf(any);
            return schema;
        }
    }
}
