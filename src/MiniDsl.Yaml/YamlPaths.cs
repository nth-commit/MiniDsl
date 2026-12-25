using System.Collections.Generic;
using System.IO;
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
        }
    }
}
