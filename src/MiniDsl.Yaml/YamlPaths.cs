using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SharpYaml;
using SharpYaml.Events;

namespace MiniDsl.Yaml
{
    /// <summary>Paths in a YAML document, read from its text, as a reader names a place: <c>fields.total</c>, <c>where[0].value.a</c>.</summary>
    public static class YamlPaths
    {
        /// <summary>
        /// The path of the node at <paramref name="offset"/> in <paramref name="text"/>: the key of
        /// each mapping and the index of each sequence it is in, keys joined by dots and indices in
        /// brackets; empty at the document's own level. A key's path ends in that key, so an error
        /// at a key, such as one a mapping already has, is named by it. It reads the text, so it
        /// names a place the language's tree leaves out. Text after an error in the YAML has the
        /// path of the place the error is in.
        /// </summary>
        public static string At(string text, int offset)
        {
            var open = new List<Frame>();
            try
            {
                var parser = Parser.CreateParser(new StringReader(text));
                while (parser.MoveNext())
                {
                    var current = parser.Current!;
                    if (current.Start.Index > offset)
                    {
                        break;
                    }

                    switch (current)
                    {
                        case MappingStart or SequenceStart:
                            Node(open, "?");
                            open.Add(new Frame(current is MappingStart));
                            break;
                        case MappingEnd or SequenceEnd:
                            if (open.Count > 0)
                            {
                                open.RemoveAt(open.Count - 1);
                            }

                            break;
                        case Scalar scalar:
                            Node(open, scalar.Value);
                            break;
                        case AnchorAlias:
                            Node(open, "?");
                            break;
                    }
                }
            }
            catch (YamlException)
            {
            }

            var path = new StringBuilder();
            foreach (var frame in open)
            {
                if (frame.IsMapping && frame.Key != null)
                {
                    path.Append(path.Length > 0 ? "." : "").Append(frame.Key);
                }
                else if (!frame.IsMapping && frame.Nodes > 0)
                {
                    path.Append('[').Append(frame.Nodes - 1).Append(']');
                }
                else
                {
                    break;
                }
            }

            return path.ToString();
        }

        /// <summary>
        /// The key of a mapping that starts at <paramref name="offset"/> in <paramref name="text"/>,
        /// after any spaces and a sequence's <c>- </c>, as an error at a key gives its place. Null
        /// when no key starts there.
        /// </summary>
        public static string? KeyAt(string text, int offset) => EntryAt(text, offset)?.Key.Name;

        /// <summary>
        /// The keys <paramref name="text"/> gives the mapping at <paramref name="mappingPath"/>, such
        /// as <c>steps[1].join</c>, in order; empty when there is no mapping there.
        /// </summary>
        public static IReadOnlyList<string> Keys(string text, string mappingPath) =>
            Mappings(text).FirstOrDefault(m => m.Path == mappingPath)?.Keys.Select(k => k.Name).ToList() ?? new List<string>();

        /// <summary>The key that starts at <paramref name="offset"/>, after spaces and a sequence's <c>- </c>, with its mapping.</summary>
        internal static (YamlMapping Mapping, YamlKey Key)? EntryAt(string text, int offset)
        {
            var at = Math.Max(0, Math.Min(offset, text.Length));
            while (true)
            {
                while (at < text.Length && (text[at] == ' ' || text[at] == '\t'))
                {
                    at++;
                }

                if (at + 1 < text.Length && text[at] == '-' && (text[at + 1] == ' ' || text[at + 1] == '\t'))
                {
                    at++;
                    continue;
                }

                break;
            }

            foreach (var mapping in Mappings(text))
            {
                foreach (var key in mapping.Keys)
                {
                    if (key.Span.Start == at)
                    {
                        return (mapping, key);
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Each mapping of <paramref name="text"/>, in order, with its path and its scalar keys. A
        /// text with an error in its YAML gives the mappings before the error.
        /// </summary>
        internal static List<YamlMapping> Mappings(string text)
        {
            var mappings = new List<YamlMapping>();
            var open = new List<Frame>();
            try
            {
                var parser = Parser.CreateParser(new StringReader(text));
                while (parser.MoveNext())
                {
                    var current = parser.Current!;
                    switch (current)
                    {
                        case MappingStart or SequenceStart:
                            Node(open, "?");
                            var frame = new Frame(current is MappingStart);
                            if (frame.IsMapping)
                            {
                                frame.Mapping = new YamlMapping(PathOf(open), current.Start.Index);
                                mappings.Add(frame.Mapping);
                            }

                            open.Add(frame);
                            break;
                        case MappingEnd or SequenceEnd:
                            if (open.Count > 0)
                            {
                                if (open[open.Count - 1].Mapping is { } ended)
                                {
                                    ended.End = current.End.Index;
                                }

                                open.RemoveAt(open.Count - 1);
                            }

                            break;
                        case Scalar scalar:
                            if (open.Count > 0 && open[open.Count - 1] is { IsMapping: true } mapping && mapping.Nodes % 2 == 0)
                            {
                                mapping.Mapping!.Keys.Add(new YamlKey(scalar.Value, new YamlSpan(scalar.Start.Index, scalar.End.Index - scalar.Start.Index)));
                            }

                            Node(open, scalar.Value);
                            break;
                        case AnchorAlias:
                            Node(open, "?");
                            break;
                    }
                }
            }
            catch (YamlException)
            {
            }

            return mappings;
        }

        /// <summary>The path of the node that has just started in the innermost of <paramref name="open"/>.</summary>
        private static string PathOf(List<Frame> open)
        {
            var path = new StringBuilder();
            foreach (var frame in open)
            {
                if (frame.IsMapping && frame.Key != null)
                {
                    path.Append(path.Length > 0 ? "." : "").Append(frame.Key);
                }
                else if (!frame.IsMapping && frame.Nodes > 0)
                {
                    path.Append('[').Append(frame.Nodes - 1).Append(']');
                }
            }

            return path.ToString();
        }

        /// <summary>A node starts in the innermost open collection: in a mapping, every other node is a key.</summary>
        private static void Node(List<Frame> open, string key)
        {
            if (open.Count == 0)
            {
                return;
            }

            var frame = open[open.Count - 1];
            if (frame.IsMapping && frame.Nodes % 2 == 0)
            {
                frame.Key = key;
            }

            frame.Nodes++;
        }

        private sealed class Frame
        {
            public Frame(bool isMapping) => IsMapping = isMapping;

            public bool IsMapping { get; }

            public int Nodes { get; set; }

            public string? Key { get; set; }

            public YamlMapping? Mapping { get; set; }
        }
    }

    /// <summary>A mapping of a YAML text: its path, where it is, and its keys in order.</summary>
    internal sealed class YamlMapping
    {
        public YamlMapping(string path, int start)
        {
            Path = path;
            Start = start;
            End = start;
        }

        public string Path { get; }

        public int Start { get; }

        public int End { get; set; }

        public List<YamlKey> Keys { get; } = new List<YamlKey>();
    }

    /// <summary>A key of a mapping, and where it is.</summary>
    internal readonly struct YamlKey
    {
        public YamlKey(string name, YamlSpan span)
        {
            Name = name;
            Span = span;
        }

        public string Name { get; }

        public YamlSpan Span { get; }
    }
}
