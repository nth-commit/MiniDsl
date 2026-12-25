using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MiniDsl
{
    /// <summary>What a value of a schema is. Two values of one definition, or of one production, are the same instance.</summary>
    internal abstract class SchemaType
    {
        protected SchemaType(JsonNode at) => At = at;

        /// <summary>Where the schema says it.</summary>
        public JsonNode At { get; }

        /// <summary>Its description, for the docs of what it generates.</summary>
        public string? Description { get; set; }
    }

    /// <summary>A type with a C# name: its title, its name in $defs, or its parent's name and its property's.</summary>
    internal abstract class NamedType : SchemaType
    {
        protected NamedType(JsonNode at, string name)
            : base(at) => Name = name;

        public string Name { get; }
    }

    /// <summary>A keyword that limits a value, such as minimum, and its number.</summary>
    internal readonly struct SchemaLimit
    {
        public SchemaLimit(string keyword, decimal value)
        {
            Keyword = keyword;
            Value = value;
        }

        public string Keyword { get; }

        /// <summary>The number; 1 for uniqueItems.</summary>
        public decimal Value { get; }

        /// <summary>The limit as C#, for the reader.</summary>
        public string Code => $"new Limit(\"{Keyword}\", {Value.ToString(CultureInfo.InvariantCulture)}m)";
    }

    /// <summary>An object with properties, and no others: a node.</summary>
    internal sealed class ObjectType : NamedType
    {
        public ObjectType(JsonNode at, string name)
            : base(at, name)
        {
        }

        /// <summary>How many it can have, and whether they can repeat.</summary>
        public ImmutableArray<SchemaLimit> Limits { get; set; } = ImmutableArray<SchemaLimit>.Empty;

        public List<SchemaProperty> Properties { get; } = new List<SchemaProperty>();

        /// <summary>The object's anyOf and oneOf: sets of keys, of which it must have one, and with oneOf only one.</summary>
        public ImmutableArray<(bool One, ImmutableArray<ImmutableArray<string>> Sets)> Choices { get; set; } = ImmutableArray<(bool, ImmutableArray<ImmutableArray<string>>)>.Empty;
    }

    /// <summary>A property of an object: a node of its key and its value.</summary>
    internal sealed class SchemaProperty
    {
        public SchemaProperty(string key, string member, SchemaType type, bool required, string? description, JsonMember at)
        {
            Key = key;
            Member = member;
            Type = type;
            Required = required;
            Description = description;
            At = at;
        }

        public string Key { get; }

        /// <summary>The view's property.</summary>
        public string Member { get; }

        public SchemaType Type { get; }

        public bool Required { get; }

        public string? Description { get; }

        public JsonMember At { get; }

        /// <summary>The kind of its node. <see cref="SchemaFile"/> sets it, once every type has its name.</summary>
        public string Kind { get; set; } = "";
    }

    /// <summary>An object with additionalProperties: an entry for each key. It is a node of its own only where <see cref="ListedType"/> holds it.</summary>
    internal sealed class MapType : NamedType
    {
        public MapType(JsonNode at, string name)
            : base(at, name)
        {
        }

        /// <summary>How many it can have, and whether they can repeat.</summary>
        public ImmutableArray<SchemaLimit> Limits { get; set; } = ImmutableArray<SchemaLimit>.Empty;

        public EntryType Entry { get; set; } = null!;
    }

    /// <summary>An entry of a <see cref="MapType"/>: a node of its key and its value.</summary>
    internal sealed class EntryType : NamedType
    {
        public EntryType(JsonNode at, string name, string? terminal, SchemaType value, string? description)
            : base(at, name)
        {
            Terminal = terminal;
            Value = value;
            Description = description;
        }

        /// <summary>The terminal its key is, from propertyNames; null for any key.</summary>
        public string? Terminal { get; }

        public SchemaType Value { get; }

        /// <summary>The view's property for the key.</summary>
        public string KeyMember => Terminal is null ? "Key" : SchemaFile.MemberOf(Terminal == "Value" ? "ValueKey" : Terminal);
    }

    /// <summary>An array. It is a node of its own only where <see cref="ListedType"/> holds it.</summary>
    internal sealed class ArrayType : NamedType
    {
        public ArrayType(JsonNode at, string name)
            : base(at, name)
        {
        }

        /// <summary>How many it can have, and whether they can repeat.</summary>
        public ImmutableArray<SchemaLimit> Limits { get; set; } = ImmutableArray<SchemaLimit>.Empty;

        public SchemaType Item { get; set; } = null!;
    }

    /// <summary>An array or a map as an item or a branch, where its items would mix with its neighbours': a node of its own.</summary>
    internal sealed class ListedType : NamedType
    {
        public ListedType(NamedType type)
            : base(type.At, type.Name)
        {
            Type = type;
            Description = type.Description;
        }

        /// <summary>The <see cref="ArrayType"/> or <see cref="MapType"/>.</summary>
        public NamedType Type { get; }
    }

    /// <summary>
    /// What a scalar can be: its types, and what limits a value of each. A number's limits say nothing of a
    /// string, and a string's nothing of a number, as in JSON Schema.
    /// </summary>
    internal sealed class ScalarOption
    {
        public ScalarOption(ImmutableArray<string> types, ImmutableArray<SchemaLimit> limits, string? pattern, string? format, ImmutableArray<(string Text, string Type)> not, string? notPattern)
        {
            Not = not;
            NotPattern = notPattern;
            Types = types;
            Limits = limits;
            Pattern = pattern;
            Format = format;
        }

        public ImmutableArray<string> Types { get; }

        public ImmutableArray<SchemaLimit> Limits { get; }

        /// <summary>The pattern, as the schema writes it.</summary>
        public string? Pattern { get; }

        public string? Format { get; }

        /// <summary>The values <c>not</c> leaves out, with the type of each.</summary>
        public ImmutableArray<(string Text, string Type)> Not { get; }

        /// <summary>The pattern <c>not</c> leaves out, as the schema writes it.</summary>
        public string? NotPattern { get; }

        /// <summary>Whether any scalar with text fits. A string can be written without quotes, so 3 is one too.</summary>
        public bool TakesAny => Types.Contains("string") && Pattern is null && Format is null && Limits.IsEmpty && Not.IsEmpty && NotPattern is null;

        /// <summary>The option as C#, for the reader.</summary>
        public string Code
        {
            get
            {
                static string Literal(string text) => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(text, quote: true);
                var code = new StringBuilder($"new Option(new[] {{ {string.Join(", ", Types.Select(Literal))} }})");
                var given = new List<string>();
                if (!Limits.IsEmpty)
                {
                    given.Add($"Limits = new[] {{ {string.Join(", ", Limits.Select(l => l.Code))} }}");
                }

                if (Pattern != null)
                {
                    given.Add($"Pattern = {Literal(Pattern)}");
                    given.Add($"Regex = {Literal(SchemaFile.DotNet(Pattern))}");
                }

                if (Format != null)
                {
                    given.Add($"Format = {Literal(Format)}");
                }

                if (!Not.IsEmpty)
                {
                    given.Add($"Not = new[] {{ {string.Join(", ", Not.Select(n => $"({Literal(n.Text)}, {Literal(n.Type)})"))} }}");
                }

                if (NotPattern != null)
                {
                    given.Add($"NotPattern = {Literal(NotPattern)}");
                    given.Add($"NotRegex = {Literal(SchemaFile.DotNet(NotPattern))}");
                }

                return given.Count == 0 ? code.ToString() : code.Append(" { ").Append(string.Join(", ", given)).Append(" }").ToString();
            }
        }
    }

    /// <summary>A scalar with no type of its own in C#: text, a number, true or false. It is one of its options.</summary>
    internal sealed class ScalarType : SchemaType
    {
        public ScalarType(JsonNode at, ImmutableArray<ScalarOption> options)
            : base(at) => Options = options;

        public ImmutableArray<ScalarOption> Options { get; }

        public bool TakesAny => Options.Any(o => o.TakesAny);
    }

    /// <summary>A scalar that is one of an enum's values, each with its name in C#.</summary>
    internal sealed class EnumType : NamedType
    {
        public EnumType(JsonNode at, string name, ImmutableArray<(string Text, string Member, string Type)> values)
            : base(at, name) => Values = values;

        /// <summary>Each value, with its name in C# and its JSON type. One that isn't a string can't be in quotes.</summary>
        public ImmutableArray<(string Text, string Member, string Type)> Values { get; }
    }

    /// <summary>A scalar that matches a pattern.</summary>
    internal sealed class PatternType : NamedType
    {
        public PatternType(JsonNode at, string name, ScalarOption option)
            : base(at, name) => Option = option;

        public ScalarOption Option { get; }
    }

    /// <summary>A scalar a production of the grammar reads.</summary>
    internal sealed class ProductionType : SchemaType
    {
        public ProductionType(JsonNode at, string production)
            : base(at) => Production = production;

        public string Production { get; }
    }

    /// <summary>A scalar that is one terminal of the grammar.</summary>
    internal sealed class TerminalType : SchemaType
    {
        public TerminalType(JsonNode at, string terminal)
            : base(at) => Terminal = terminal;

        public string Terminal { get; }
    }

    /// <summary>An anyOf, or a oneOf: a union of its branches.</summary>
    internal sealed class UnionType : NamedType
    {
        public UnionType(JsonNode at, string name)
            : base(at, name)
        {
        }

        public List<SchemaType> Branches { get; } = new List<SchemaType>();

        /// <summary>The branches, with those of a branch that is a union in its place.</summary>
        public IEnumerable<SchemaType> Flat => Branches.SelectMany(b => b is UnionType inner ? inner.Flat : new[] { b });
    }

    /// <summary>
    /// A JSON Schema of a YAML document, as the generator reads it: the document's structure, with
    /// the name of a production of the lexer's grammar, <c>"$ebnf": "Expression"</c>, at each scalar
    /// the grammar reads.
    /// </summary>
    /// <remarks>
    /// The parser checks everything the schema says, so this rejects what it wouldn't: a keyword it
    /// doesn't know, and one where it would say nothing, such as <c>minimum</c> on text. Only the
    /// annotations of JSON Schema, such as <c>default</c>, change nothing.
    /// </remarks>
    internal sealed class SchemaFile
    {
        /// <summary>What a lexer's grammar ends with when it is a schema.</summary>
        public const string Extension = ".schema.json";

        /// <summary>The terminals of a schema's lexer: an empty token before each key, and a whole scalar.</summary>
        public static readonly ImmutableArray<string> Terminals = ImmutableArray.Create("KEY", "Scalar");

        private const string PointerKeyword = "$ebnf";

        /// <summary>Keywords about the schema itself, which change nothing here.</summary>
        private static readonly HashSet<string> Annotations = new HashSet<string>(StringComparer.Ordinal)
        {
            "$schema", "$id", "$comment", "$defs", "definitions", "title", "description", "markdownDescription",
            "default", "example", "examples", "deprecated", "readOnly", "writeOnly",
        };

        /// <summary>Keywords that limit a value without changing its shape, and what each limits.</summary>
        private static readonly Dictionary<string, string> Limits = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["minimum"] = "number",
            ["maximum"] = "number",
            ["exclusiveMinimum"] = "number",
            ["exclusiveMaximum"] = "number",
            ["multipleOf"] = "number",
            ["minLength"] = "string",
            ["maxLength"] = "string",
            ["format"] = "string",
            ["minItems"] = "array",
            ["maxItems"] = "array",
            ["uniqueItems"] = "array",
            ["minProperties"] = "object",
            ["maxProperties"] = "object",
        };

        /// <summary>The formats the reader checks.</summary>
        private static readonly string[] Formats = { "date", "time", "date-time" };

        /// <summary>The keywords that give a value its shape, by what they make of it.</summary>
        private static readonly Dictionary<string, string> Shapes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["properties"] = "object",
            ["required"] = "object",
            ["additionalProperties"] = "object",
            ["propertyNames"] = "object",
            ["items"] = "array",
            ["enum"] = "enum",
            ["const"] = "const",
            ["pattern"] = "pattern",
            [PointerKeyword] = PointerKeyword,
            ["anyOf"] = "anyOf",
            ["oneOf"] = "oneOf",
        };

        private static readonly HashSet<string> ScalarTypes = new HashSet<string>(StringComparer.Ordinal) { "string", "number", "integer", "boolean", "null" };

        /// <summary>Member names every view has.</summary>
        private static readonly HashSet<string> ViewMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "Node", "Equals", "ReferenceEquals", "GetHashCode", "GetType", "ToString", "MemberwiseClone", "Finalize",
        };

        /// <summary>Member names every union has, which its own name can't be.</summary>
        private static readonly HashSet<string> UnionMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "From", "Value", "HasValue", "TryGetValue", "Equals", "ReferenceEquals", "GetHashCode", "GetType", "ToString", "MemberwiseClone", "Finalize",
        };

        /// <summary>What the parser class of a schema has besides its views, and what a parser of a grammar has that its views don't reserve.</summary>
        private static readonly string[] ParserMembers =
        {
            "SchemaReader", "SchemaError", "UnknownKey", "MissingKey", "NotOneOf", "WrongShape", "WrongType", "WrongFormat", "OutsideLimit", "RepeatedItem", "ExcludedValue", "MissingChoice", "NoMatch", "ConflictingKey", "UndecidedKeys", "ErrorMessage", "Held", "ReadAs",
            "Position", "Expectation", "ExpectedLabel", "FoundLabel", "Root", "AllRoots", "ScalarRoot", "Frame", "Parse", "ExpectedAt", "All", "Matches", "StandsFor",
            "Describe", "IsEnd", "IsError", "KindOf", "TextOf", "Reword", "ReportMisplaced",
        };

        private readonly JsonNode _root;
        private readonly string _fileName;
        private readonly ImmutableHashSet<string> _terminals;
        private readonly Dictionary<JsonNode, SchemaType> _types = new Dictionary<JsonNode, SchemaType>();
        private readonly Dictionary<string, ProductionType> _productions = new Dictionary<string, ProductionType>(StringComparer.Ordinal);
        private readonly Dictionary<string, TerminalType> _terminalTypes = new Dictionary<string, TerminalType>(StringComparer.Ordinal);
        private readonly Dictionary<NamedType, ListedType> _listed = new Dictionary<NamedType, ListedType>();
        private readonly List<NamedType> _named = new List<NamedType>();
        private readonly List<(string Name, JsonNode At)> _pointers = new List<(string, JsonNode)>();
        private readonly Dictionary<string, ScalarType> _scalars = new Dictionary<string, ScalarType>(StringComparer.Ordinal);

        /// <summary>The branches of each oneOf, before any are merged.</summary>
        private readonly List<(string Name, List<(JsonNode At, SchemaType Type)> Branches)> _exclusive = new List<(string, List<(JsonNode, SchemaType)>)>();

        private SchemaFile(JsonNode root, string fileName, ImmutableHashSet<string> terminals)
        {
            _root = root;
            _fileName = fileName;
            _terminals = terminals;
        }

        /// <summary>The documents a text can be: those the parser's Roots names, or the schema itself. Empty for a lexer whose schema has only $defs, as only the parser knows them.</summary>
        public ImmutableArray<ObjectType> Roots { get; private set; } = ImmutableArray<ObjectType>.Empty;

        /// <summary>The names in the parser's Roots that nothing in the schema has.</summary>
        public ImmutableArray<string> UnknownRoots { get; private set; } = ImmutableArray<string>.Empty;

        /// <summary>Whether the schema is a document itself; one with only $defs isn't, and its documents are among those.</summary>
        public bool IsDocument => _root.Kind != JsonKind.Object || _root.Members.Any(m => !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal));

        /// <summary>The productions a scalar is, in the order the schema first points to them.</summary>
        public ImmutableArray<string> Productions { get; private set; }

        /// <summary>Every production and terminal the schema names, and where, in a part no document has too: a lexer doesn't know the documents.</summary>
        public ImmutableArray<(string Name, JsonNode At)> AllPointers { get; private set; }

        /// <summary>Every production and terminal the documents point to, and where.</summary>
        public IReadOnlyList<(string Name, JsonNode At)> Pointers => _pointers;

        /// <summary>The types that generate something of their own, in the order the schema first uses them.</summary>
        public ImmutableArray<NamedType> Types { get; private set; }

        /// <summary>The types that are nodes: objects, entries, and arrays and maps that need one.</summary>
        public IEnumerable<NamedType> Nodes => Types.Where(t => t is ObjectType or EntryType or ListedType);

        /// <summary>Every kind of node the schema adds: each of <see cref="Nodes"/>, and each property after its object.</summary>
        public IEnumerable<string> Kinds => Nodes.SelectMany(t => new[] { t.Name }.Concat(t is ObjectType o ? o.Properties.Select(p => p.Kind) : Enumerable.Empty<string>()));

        /// <summary>Whether a node of <paramref name="kind"/> has a view of its own; a property's doesn't.</summary>
        public bool HasView(string kind) => Nodes.Any(t => t.Name == kind);

        /// <param name="terminals">The lexer's terminals, which a pointer can name too.</param>
        /// <param name="roots">The parser's Roots; none for the schema itself, and for a lexer, which doesn't know them.</param>
        public static SchemaFile Read(string text, string fileName, ImmutableHashSet<string> terminals, IReadOnlyCollection<string> roots)
        {
            var file = new SchemaFile(Json.Read(text), fileName, terminals);
            var pointers = new List<(string, JsonNode)>();
            FindPointers(file._root, pointers);
            file.AllPointers = pointers.ToImmutableArray();
            file.Read(roots);
            return file;
        }

        /// <summary>Finds each "$ebnf" in <paramref name="schema"/>, past what isn't a schema: a property's name, or a value of an enum.</summary>
        private static void FindPointers(JsonNode schema, List<(string Name, JsonNode At)> into)
        {
            foreach (var item in schema.Kind == JsonKind.Array ? schema.Items : ImmutableArray<JsonNode>.Empty)
            {
                FindPointers(item, into);
            }

            foreach (var member in schema.Kind == JsonKind.Object ? schema.Members : ImmutableArray<JsonMember>.Empty)
            {
                if (member.Name == PointerKeyword)
                {
                    if (member.Value.Kind == JsonKind.String && IsProductionName(member.Value.Text))
                    {
                        into.Add((member.Value.Text, member.Value));
                    }
                }
                else if (member.Name is "properties" or "$defs" or "definitions")
                {
                    foreach (var named in member.Value.Kind == JsonKind.Object ? member.Value.Members : ImmutableArray<JsonMember>.Empty)
                    {
                        FindPointers(named.Value, into);
                    }
                }
                else if (member.Name is not ("enum" or "const") && !Annotations.Contains(member.Name) && !member.Name.StartsWith("x-", StringComparison.Ordinal))
                {
                    FindPointers(member.Value, into);
                }
            }
        }

        private static bool IsProductionName(string name) => name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c == '_');

        /// <summary>The name the document has when its title gives none.</summary>
        private string FileTitle
        {
            get
            {
                var name = _fileName.Substring(_fileName.LastIndexOf('/') + 1);
                return Pascal(name.Substring(0, name.Length - Extension.Length));
            }
        }

        /// <summary>The schemas a root can name, by the names their types have: the document, and each of the $defs.</summary>
        private IEnumerable<(string Name, JsonNode Schema)> Named()
        {
            var definitions = new[] { "$defs", "definitions" }.Select(d => _root[d]).Where(d => d?.Kind == JsonKind.Object).SelectMany(d => d!.Members);
            foreach (var (given, schema) in (IsDocument ? new[] { (FileTitle, _root) } : Array.Empty<(string, JsonNode)>()).Concat(definitions.Select(d => (Pascal(d.Name), d.Value))))
            {
                if (schema.Kind == JsonKind.Object)
                {
                    var (target, name) = schema["$ref"] is { } reference ? Follow(schema, reference) : (schema, given);
                    yield return (NameOf(target, name), target);
                }
            }
        }

        private static string NameOf(JsonNode node, string name) =>
            node["title"] is { Kind: JsonKind.String } title && Pascal(title.Text) is { Length: > 0 } titled ? titled : name;

        private void Read(IReadOnlyCollection<string> roots)
        {
            Types = ImmutableArray<NamedType>.Empty;
            if (roots.Count > 0)
            {
                var named = Named().ToList();
                UnknownRoots = roots.Where(r => named.All(n => n.Name != r)).ToImmutableArray();
                Roots = roots.Except(UnknownRoots, StringComparer.Ordinal).Select(r => Read(named.First(n => n.Name == r).Schema, r) as ObjectType
                    ?? throw new SchemaException(named.First(n => n.Name == r).Schema, $"{r} is one of the parser's Roots, so it must be an object with properties")).ToImmutableArray();
            }
            else if (IsDocument)
            {
                Roots = ImmutableArray.Create(Read(_root, FileTitle) as ObjectType
                    ?? throw new SchemaException(_root, "the document must be an object with properties"));
            }
            else
            {
                Productions = AllPointers.Select(p => p.Name).Where(n => !_terminals.Contains(n)).Distinct(StringComparer.Ordinal).ToImmutableArray();
                return;
            }

            Productions = _productions.Keys.ToImmutableArray();

            var types = ImmutableArray.CreateBuilder<NamedType>();
            var seen = new HashSet<SchemaType>();
            foreach (var root in Roots)
            {
                Collect(root, types, seen);
            }

            Types = types.ToImmutable();
            foreach (var union in Types.OfType<UnionType>())
            {
                CheckBranches(union);
            }

            foreach (var (name1, branches) in _exclusive)
            {
                CheckExclusive(name1, branches);
            }

            // A property's node has no view, so it is the one that gives way when a type has its name.
            var taken = new HashSet<string>(Nodes.Select(t => t.Name), StringComparer.Ordinal);
            foreach (var type in Types.OfType<ObjectType>())
            {
                foreach (var property in type.Properties)
                {
                    property.Kind = type.Name + property.Member;
                    while (!taken.Add(property.Kind))
                    {
                        property.Kind += "Property";
                    }
                }
            }
        }

        /// <summary>
        /// The names that more than one type of the parser class would take, those of the
        /// grammar's views in <paramref name="views"/> included, and where the schema has them.
        /// </summary>
        public IEnumerable<(string Name, JsonNode At)> Clashes(IEnumerable<string> views, IEnumerable<string> productions)
        {
            var taken = new HashSet<string>(views.Concat(MiniDsl.Views.FixedTypes).Concat(ParserMembers), StringComparer.Ordinal);
            var kinds = new HashSet<string>(productions, StringComparer.Ordinal) { "Error", "Misplaced" };
            foreach (var type in Types)
            {
                foreach (var name in TypeNames(type))
                {
                    if (!taken.Add(name) || (type is UnionType && UnionMembers.Contains(name)))
                    {
                        yield return (name, type.At);
                    }
                }

                if (type is ObjectType or EntryType or ListedType && !kinds.Add(type.Name))
                {
                    yield return (type.Name, type.At);
                }
            }

            // The kind of a property isn't in the schema's words, so it changes and says nothing.
            foreach (var property in Types.OfType<ObjectType>().SelectMany(t => t.Properties))
            {
                while (!kinds.Add(property.Kind))
                {
                    property.Kind += "Property";
                }
            }
        }

        private static IEnumerable<string> TypeNames(NamedType type) => type switch
        {
            ObjectType or EntryType or ListedType => new[] { type.Name + "Syntax" },
            EnumType => new[] { type.Name, type.Name + "Token" },
            PatternType => new[] { type.Name + "Token" },
            _ => new[] { type.Name },
        };

        /// <summary>The kinds a value of <paramref name="type"/> puts in the node that holds it.</summary>
        public static IEnumerable<string> KindsIn(SchemaType type) => type switch
        {
            ObjectType or ListedType => new[] { ((NamedType)type).Name },
            MapType map => new[] { map.Entry.Name },
            ArrayType array => KindsIn(array.Item),
            UnionType union => union.Branches.SelectMany(KindsIn),
            ProductionType production => new[] { production.Production },
            _ => Enumerable.Empty<string>(),
        };

        /// <summary>The kinds that can stand right inside each kind the schema adds.</summary>
        public ImmutableDictionary<string, ImmutableHashSet<string>> References()
        {
            var references = ImmutableDictionary.CreateBuilder<string, ImmutableHashSet<string>>(StringComparer.Ordinal);
            foreach (var node in Nodes)
            {
                references[node.Name] = (node switch
                {
                    ObjectType o => o.Properties.Select(p => p.Kind),
                    EntryType entry => KindsIn(entry.Value),
                    ListedType listed => KindsIn(listed.Type),
                    _ => Enumerable.Empty<string>(),
                }).ToImmutableHashSet(StringComparer.Ordinal);
                foreach (var property in node is ObjectType owner ? owner.Properties : new List<SchemaProperty>())
                {
                    references[property.Kind] = KindsIn(property.Type).ToImmutableHashSet(StringComparer.Ordinal);
                }
            }

            return references.ToImmutable();
        }

        private static void Collect(SchemaType type, ImmutableArray<NamedType>.Builder into, HashSet<SchemaType> seen)
        {
            if (!seen.Add(type))
            {
                return;
            }

            if (type is NamedType named and not (MapType or ArrayType))
            {
                into.Add(named);
            }

            var inner = type switch
            {
                ObjectType o => o.Properties.Select(p => p.Type),
                MapType map => new[] { map.Entry },
                EntryType entry => new[] { entry.Value },
                ArrayType array => new[] { array.Item },
                ListedType listed => new[] { listed.Type },
                UnionType union => union.Branches,
                _ => Enumerable.Empty<SchemaType>(),
            };
            foreach (var child in inner.ToList())
            {
                Collect(child, into, seen);
            }
        }

        // ------------------------------------------------------------ reading

        /// <param name="name">The type's name when the schema gives it none.</param>
        private SchemaType Read(JsonNode node, string name)
        {
            if (node.Kind != JsonKind.Object)
            {
                throw new SchemaException(node, node.Kind is JsonKind.True or JsonKind.False ? $"{node.Text} as a schema isn't supported: say what the value is" : "expected a schema, an object");
            }

            if (node["$ref"] is { } reference)
            {
                var (target, targetName) = Follow(node, reference);
                return Read(target, targetName);
            }

            if (_types.TryGetValue(node, out var known))
            {
                return known;
            }

            name = NameOf(node, name);
            var shape = ShapeOf(node);
            SchemaType type = shape switch
            {
                "object" => ReadObject(node, name),
                "array" => ReadArray(node, name),
                "enum" or "const" => ReadEnum(node, name),
                "pattern" => ReadPattern(node, name),
                PointerKeyword => ReadPointer(node[PointerKeyword]!),
                "anyOf" or "oneOf" => ReadUnion(node, node[shape]!, name),
                _ => ScalarOf(node, new[] { OptionOf(node) }),
            };
            if (type is not ScalarType && type.Description is null)
            {
                type.Description = DescriptionOf(node);
            }

            _types[node] = type;
            return type;
        }

        private static string? DescriptionOf(JsonNode node) => node["description"] is { Kind: JsonKind.String } description ? description.Text : null;

        /// <summary>The definition <paramref name="reference"/> leads to, past those that only refer to another, and its name.</summary>
        private (JsonNode Target, string Name) Follow(JsonNode node, JsonNode reference)
        {
            var seen = new HashSet<JsonNode>();
            while (true)
            {
                if (node.Members.FirstOrDefault(m => m.Name != "$ref" && !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal)) is { } beside)
                {
                    throw new SchemaException(beside.Start, beside.End, $"\"{beside.Name}\" beside \"$ref\" isn't supported: put it in what \"$ref\" refers to");
                }

                var path = reference.Kind == JsonKind.String ? reference.Text : "";
                JsonNode? target = null;
                var name = "";
                if (path == "#")
                {
                    return (_root, FileTitle);
                }

                if (new[] { "$defs", "definitions" }.FirstOrDefault(d => path.StartsWith($"#/{d}/", StringComparison.Ordinal)) is { } definitions)
                {
                    var defined = Uri.UnescapeDataString(path.Substring(definitions.Length + 3)).Replace("~1", "/").Replace("~0", "~");
                    target = _root[definitions]?[defined];
                    name = Pascal(defined);
                }

                if (target is null)
                {
                    throw new SchemaException(reference, path.StartsWith("#", StringComparison.Ordinal)
                        ? $"\"{path}\" refers to nothing; a \"$ref\" is \"#\", or \"#/$defs/\" and a name in the schema's $defs"
                        : $"\"{path}\" is in another file, which isn't supported: a \"$ref\" is \"#\", or \"#/$defs/\" and a name in the schema's $defs");
                }

                if (!seen.Add(target))
                {
                    throw new SchemaException(reference, $"\"{path}\" refers only to itself");
                }

                if (target["$ref"] is not { } next)
                {
                    return (target, name);
                }

                node = target;
                reference = next;
            }
        }

        /// <summary>Which of <see cref="Shapes"/> the keywords of <paramref name="node"/> give it, or scalar.</summary>
        private static string ShapeOf(JsonNode node)
        {
            string? shape = null;
            string? by = null;
            foreach (var member in node.Members)
            {
                // Beside "properties", they are sets of keys, which ReadObject reads.
                if (member.Name is "anyOf" or "oneOf" && node["properties"] != null)
                {
                    continue;
                }

                if (Shapes.TryGetValue(member.Name, out var given))
                {
                    if (shape != null && shape != given)
                    {
                        throw new SchemaException(member.Start, member.End, $"\"{member.Name}\" beside \"{by}\" isn't supported");
                    }

                    shape = given;
                    by = member.Name;
                }
                else if (member.Name is not ("type" or "not") && !Annotations.Contains(member.Name) && !Limits.ContainsKey(member.Name) && !member.Name.StartsWith("x-", StringComparison.Ordinal))
                {
                    throw new SchemaException(member.Start, member.End, $"\"{member.Name}\" isn't supported");
                }
            }

            var limits = node.Members.Where(m => Limits.ContainsKey(m.Name)).ToList();
            if (shape is "enum" or "const" or "anyOf" or "oneOf" or PointerKeyword && limits.Count > 0)
            {
                throw new SchemaException(limits[0].Start, limits[0].End, $"\"{limits[0].Name}\" beside \"{by}\" isn't supported"
                    + (shape is "anyOf" or "oneOf" ? ": put it in each branch it limits" : shape == PointerKeyword ? ", as the grammar says what the text is" : ""));
            }

            if (shape is not (null or "pattern") && node.Members.FirstOrDefault(m => m.Name == "not") is { } not)
            {
                throw new SchemaException(not.Start, not.End, $"\"not\" beside \"{by}\" isn't supported: it goes with a scalar's \"type\" or \"pattern\"");
            }

            // A limit on another type would say nothing, and look as if it did.
            void CheckLimits(IEnumerable<string> of)
            {
                foreach (var limit in limits.Where(l => !of.Contains(Limits[l.Name])))
                {
                    throw new SchemaException(limit.Start, limit.End, $"\"{limit.Name}\" limits {Limits[limit.Name] switch { "number" => "a number, so it needs the type integer or number", "string" => "text, so it needs the type string", "array" => "an array", _ => "an object" }}");
                }
            }

            if (node["type"] is not { } type)
            {
                CheckLimits(new[] { shape == "pattern" ? "string" : shape ?? Limits.Values.First() });
                return shape ?? throw new SchemaException(node, "the schema doesn't say what the value is: give it a \"type\"");
            }

            var types = type.Kind == JsonKind.Array ? type.Items : ImmutableArray.Create(type);
            foreach (var one in types)
            {
                if (one.Kind != JsonKind.String || !(ScalarTypes.Contains(one.Text) || one.Text is "object" or "array"))
                {
                    throw new SchemaException(one, "expected a type: object, array, string, number, integer, boolean or null");
                }
            }

            var kinds = types.Select(t => ScalarTypes.Contains(t.Text) ? "scalar" : t.Text).Distinct().ToList();
            if (kinds.Count != 1)
            {
                throw new SchemaException(type, kinds.Count == 0 ? "\"type\" has no types" : "a value of more than one of a scalar, an object and an array needs an \"anyOf\" with a branch for each");
            }

            if (shape is "anyOf" or "oneOf")
            {
                throw new SchemaException(type, $"\"type\" beside \"{by}\" isn't supported: put it in each branch");
            }

            if (shape is "pattern" or PointerKeyword && kinds[0] == "scalar" && types.All(t => t.Text != "string"))
            {
                throw new SchemaException(type, $"\"{by}\" reads text, so it needs the type string");
            }

            CheckLimits(types.Select(t => t.Text == "integer" ? "number" : t.Text));
            if (shape is not null && kinds[0] != (shape is "object" or "array" ? shape : "scalar"))
            {
                throw new SchemaException(type, $"\"{by}\" doesn't go with the type {string.Join(" or ", types.Select(t => t.Text))}");
            }

            return (shape, kinds[0]) switch
            {
                (null, "object") => throw new SchemaException(type, "an object needs \"properties\", or \"additionalProperties\" for one with names of its own"),
                (null, "array") => throw new SchemaException(type, "an array needs \"items\""),
                _ => shape ?? "scalar",
            };
        }

        // ------------------------------------------------------------ limits

        /// <summary>The numbers that limit <paramref name="node"/>, checked: <see cref="ShapeOf(JsonNode)"/> says they belong there.</summary>
        private static ImmutableArray<SchemaLimit> LimitsOf(JsonNode node)
        {
            var limits = ImmutableArray.CreateBuilder<SchemaLimit>();
            foreach (var member in node.Members.Where(m => Limits.ContainsKey(m.Name) && m.Name != "format"))
            {
                var given = member.Value;
                if (member.Name == "uniqueItems")
                {
                    if (given.Kind is not (JsonKind.True or JsonKind.False))
                    {
                        throw new SchemaException(given, "expected true or false");
                    }

                    if (given.Kind == JsonKind.True)
                    {
                        limits.Add(new SchemaLimit(member.Name, 1));
                    }

                    continue;
                }

                if (given.Kind != JsonKind.Number)
                {
                    throw new SchemaException(given, "expected a number");
                }

                if (!decimal.TryParse(given.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                {
                    throw new SchemaException(given, "the number is too large to check");
                }

                if (Limits[member.Name] != "number" && (value < 0 || value > int.MaxValue || value != decimal.Truncate(value)))
                {
                    throw new SchemaException(given, "expected a whole number, 0 or more");
                }

                if (member.Name == "multipleOf" && value <= 0)
                {
                    throw new SchemaException(given, "expected a number above 0");
                }

                limits.Add(new SchemaLimit(member.Name, value));
            }

            foreach (var (least, most, strict) in new[]
            {
                ("minimum", "maximum", false), ("exclusiveMinimum", "maximum", true), ("minimum", "exclusiveMaximum", true), ("exclusiveMinimum", "exclusiveMaximum", true),
                ("minLength", "maxLength", false), ("minItems", "maxItems", false), ("minProperties", "maxProperties", false),
            })
            {
                if (limits.Any(low => low.Keyword == least && limits.Any(high => high.Keyword == most && (low.Value > high.Value || (strict && low.Value == high.Value)))))
                {
                    throw new SchemaException(node[most]!, $"nothing fits both \"{least}\" and \"{most}\"");
                }
            }

            return limits.ToImmutable();
        }

        /// <summary>What a scalar can be, from its type, its limits, its pattern and its format.</summary>
        private static ScalarOption OptionOf(JsonNode node)
        {
            var types = node["type"] is not { } type ? ImmutableArray.Create("string")
                : (type.Kind == JsonKind.Array ? type.Items : ImmutableArray.Create(type)).Select(t => t.Text).Distinct(StringComparer.Ordinal).ToImmutableArray();
            var format = node["format"];
            if (format != null && !(format.Kind == JsonKind.String && Formats.Contains(format.Text)))
            {
                throw new SchemaException(format, $"the parser can't check this format, so it isn't supported: it checks {string.Join(", ", Formats)}. A \"pattern\" can say what the text is");
            }

            types = types.Contains("number") ? types.Remove("integer") : types;
            var (values, pattern) = node["not"] is { } not ? ReadNot(not, types) : (ImmutableArray<(string, string)>.Empty, null);
            return new ScalarOption(types, LimitsOf(node), node["pattern"]?.Text, format?.Text, values, pattern);
        }

        /// <summary>What <c>not</c> leaves out of a scalar of <paramref name="types"/>: an enum's values, or what matches a pattern.</summary>
        private static (ImmutableArray<(string Text, string Type)> Values, string? Pattern) ReadNot(JsonNode not, ImmutableArray<string> types)
        {
            var given = not.Members.Where(m => !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal)).ToList();
            if (given.Count != 1 || given[0].Name is not ("enum" or "const" or "pattern"))
            {
                throw new SchemaException(not, "\"not\" can only have an \"enum\", a \"const\" or a \"pattern\"");
            }

            var value = given[0].Value;
            if (given[0].Name == "pattern")
            {
                // A pattern says nothing of a number, so "not" would leave out every one.
                return types.All(t => t is "string")
                    ? (ImmutableArray<(string, string)>.Empty, PatternOf(value))
                    : throw new SchemaException(value, "a \"pattern\" in \"not\" needs the type string, and no other");
            }

            var values = ValuesOf(given[0].Name, value);
            foreach (var one in values)
            {
                CheckType(one, types);
            }

            return (values.Select(v => (v.Text, JsonType(v))).ToImmutableArray(), null);
        }

        /// <summary>The values of an enum, or the one of a const.</summary>
        private static ImmutableArray<JsonNode> ValuesOf(string keyword, JsonNode given)
        {
            var values = keyword == "const" ? ImmutableArray.Create(given) : given.Items;
            if (values.Length == 0)
            {
                throw new SchemaException(given, "an enum needs a list of values");
            }

            return values.FirstOrDefault(v => v.Kind is JsonKind.Object or JsonKind.Array or JsonKind.Null) is { } wrong
                ? throw new SchemaException(wrong, "a value of an enum is a string, a number or a boolean")
                : values;
        }

        private static string JsonType(JsonNode value) => value.Kind switch { JsonKind.String => "string", JsonKind.Number => IsWhole(value.Text) ? "integer" : "number", _ => "boolean" };

        /// <summary>Checks that a value of an enum can be of <paramref name="types"/>.</summary>
        private static void CheckType(JsonNode value, ImmutableArray<string> types)
        {
            var type = JsonType(value);
            if (!types.Contains(type) && !(type == "integer" && types.Contains("number")))
            {
                throw new SchemaException(value, $"{(type == "string" ? $"\"{value.Text}\"" : value.Text)} isn't of the type {string.Join(" or ", types)}, so it could never be the value");
            }
        }

        /// <summary>The scalar with <paramref name="options"/>: the same one for the same options, so that what holds it is the same too.</summary>
        private ScalarType ScalarOf(JsonNode at, IEnumerable<ScalarOption> options)
        {
            // Any text leaves nothing for the other options that read text to limit.
            var all = options.GroupBy(o => o.Code).Select(g => g.First()).ToImmutableArray();
            var key = string.Join(", ", all.Select(o => o.Code));
            return _scalars.TryGetValue(key, out var known) ? known : _scalars[key] = new ScalarType(at, all);
        }

        /// <summary>
        /// A pattern of JSON Schema, a regular expression of JavaScript, as one of .NET: there <c>$</c> also
        /// matches before a last line end, and <c>\d</c> and <c>\w</c> any script's digits and letters.
        /// </summary>
        public static string DotNet(string pattern)
        {
            var result = new StringBuilder();
            var inClass = false;
            for (var i = 0; i < pattern.Length; i++)
            {
                var c = pattern[i];
                if (c == '\\' && i + 1 < pattern.Length)
                {
                    c = pattern[++i];
                    result.Append((c, inClass) switch
                    {
                        ('d', false) => "[0-9]",
                        ('d', true) => "0-9",
                        ('D', false) => "[^0-9]",
                        ('w', false) => "[A-Za-z0-9_]",
                        ('w', true) => "A-Za-z0-9_",
                        ('W', false) => "[^A-Za-z0-9_]",
                        _ => "\\" + c,
                    });
                    continue;
                }

                // In .NET "[" in a class can start a class to take away: "[a-z-[aeiou]]".
                result.Append(c == '$' && !inClass ? "\\z" : c == '[' && inClass ? "\\[" : c.ToString());
                inClass = c == '[' || (inClass && c != ']');
            }

            return result.ToString();
        }

        private NamedType ReadObject(JsonNode node, string name)
        {
            var additional = node["additionalProperties"];
            if (node["properties"] is not { } properties)
            {
                return additional is { Kind: JsonKind.Object } value
                    ? ReadMap(node, value, name)
                    : throw new SchemaException(additional ?? node, "an object needs \"properties\", or a schema in \"additionalProperties\" for one with names of its own");
            }

            if (node["propertyNames"] is { } names)
            {
                throw new SchemaException(names, "\"propertyNames\" beside \"properties\" isn't supported");
            }

            // The parser reports a key that isn't there, so the schema has to say the same to its other readers.
            if (additional?.Kind != JsonKind.False)
            {
                throw new SchemaException(additional ?? node, "an object with \"properties\" needs \"additionalProperties\": false, as the parser reports any other key");
            }

            if (properties.Kind != JsonKind.Object)
            {
                throw new SchemaException(properties, "expected an object, with a schema for each property");
            }

            var type = new ObjectType(node, name) { Limits = LimitsOf(node) };
            _types[node] = type;
            var required = Required(node, properties);
            type.Choices = node.Members.Where(m => m.Name is "anyOf" or "oneOf").Select(m => (m.Name == "oneOf", KeySets(m, properties))).ToImmutableArray();
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in properties.Members)
            {
                var member = MemberOf(NameIn(property.Name, property.Start, property.End, "property"));
                member = member == name + "Syntax" ? member + "Property" : member;
                if (members.TryGetValue(member, out var other))
                {
                    throw new SchemaException(property.Start, property.End, $"\"{property.Name}\" and \"{other}\" would both be named {member}");
                }

                members[member] = property.Name;
                var read = Read(property.Value, name + member);
                type.Properties.Add(new SchemaProperty(property.Name, member, read, required.Contains(property.Name), DescriptionOf(property.Value) ?? read.Description, property));
            }

            return type;
        }

        /// <summary>The sets of keys an object's anyOf or oneOf chooses from: each branch is only "required".</summary>
        private static ImmutableArray<ImmutableArray<string>> KeySets(JsonMember choice, JsonNode properties)
        {
            if (choice.Value.Kind != JsonKind.Array || choice.Value.Items.Length == 0)
            {
                throw new SchemaException(choice.Value, "expected a list of schemas");
            }

            var sets = ImmutableArray.CreateBuilder<ImmutableArray<string>>();
            foreach (var branch in choice.Value.Items)
            {
                if (branch["required"] is null || branch.Members.FirstOrDefault(m => m.Name != "required" && !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal)) != null)
                {
                    throw new SchemaException(branch, $"a branch of \"{choice.Name}\" beside \"properties\" can only have \"required\"; for branches with properties of their own, leave out the \"properties\" beside it");
                }

                var keys = Required(branch, properties);
                if (keys.Count == 0)
                {
                    throw new SchemaException(branch, "every object fits a branch that requires no keys");
                }

                if (choice.Name == "oneOf" && sets.Any(s => keys.SetEquals(s)))
                {
                    throw new SchemaException(branch, "a branch before it requires the same keys, and \"oneOf\" allows neither then");
                }

                sets.Add(keys.ToImmutableArray());
            }

            return sets.ToImmutable();
        }

        private static HashSet<string> Required(JsonNode node, JsonNode properties)
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            if (node["required"] is { } listed)
            {
                foreach (var key in listed.Kind == JsonKind.Array ? listed.Items : ImmutableArray.Create(listed))
                {
                    if (key.Kind != JsonKind.String || properties[key.Text] is null)
                    {
                        throw new SchemaException(key, key.Kind == JsonKind.String ? $"\"{key.Text}\" isn't one of the object's properties" : "expected a list of the object's properties");
                    }

                    required.Add(key.Text);
                }
            }

            return required;
        }

        private MapType ReadMap(JsonNode node, JsonNode value, string name)
        {
            if (node["required"] is { } required)
            {
                throw new SchemaException(required, "\"required\" needs \"properties\"");
            }

            var type = new MapType(node, name) { Limits = LimitsOf(node) };
            _types[node] = type;

            // Its title, or what it refers to: a title beside a $ref names the entry, and leaves what it refers to its own name.
            var title = value["title"] is { Kind: JsonKind.String } given ? Pascal(given.Text) : "";
            var entry = title.Length > 0 ? title : value["$ref"] is { } reference ? Follow(value, reference).Name : name;
            var terminal = node["propertyNames"] is { } names ? KeyTerminal(names) : null;
            var read = Read(value, name + "Value");
            var description = DescriptionOf(value) ?? read.Description;

            // Two maps of the same entries, such as params in two places, have one kind of entry.
            type.Entry = _named.OfType<EntryType>().FirstOrDefault(e => e.Name == entry + "Entry" && e.Terminal == terminal && ReferenceEquals(e.Value, read))
                ?? new EntryType(value, entry + "Entry", terminal, read, description);
            _named.Add(type.Entry);
            return type;
        }

        /// <summary>The terminal propertyNames points to; null when a key can be any text.</summary>
        private string? KeyTerminal(JsonNode names)
        {
            if (names.Kind == JsonKind.Object)
            {
                names = names["$ref"] is { } reference ? Follow(names, reference).Target : names;
                var shape = ShapeOf(names);
                if (shape == "scalar" && OptionOf(names).TakesAny)
                {
                    return null;
                }

                if (shape == PointerKeyword)
                {
                    return ReadPointer(names[PointerKeyword]!) is TerminalType terminal
                        ? terminal.Terminal
                        : throw new SchemaException(names[PointerKeyword]!, "a key is one token, so \"$ebnf\" in \"propertyNames\" names a terminal of the lexer, from its ExtraTerminals");
                }
            }

            throw new SchemaException(names, "\"propertyNames\" can only have \"$ebnf\", which names a terminal of the lexer");
        }

        private ArrayType ReadArray(JsonNode node, string name)
        {
            var type = new ArrayType(node, name) { Limits = LimitsOf(node) };
            _types[node] = type;
            type.Item = Listed(Read(node["items"]!, name + "Item"));
            return type;
        }

        /// <summary><paramref name="type"/> as an item or a branch.</summary>
        private SchemaType Listed(SchemaType type)
        {
            if (type is not (ArrayType or MapType))
            {
                return type;
            }

            var named = (NamedType)type;
            if (!_listed.TryGetValue(named, out var listed))
            {
                _listed[named] = listed = new ListedType(named) { Description = DescriptionOf(named.At) };
            }

            return listed;
        }

        private EnumType ReadEnum(JsonNode node, string name)
        {
            var given = node["enum"] ?? node["const"]!;
            var values = ImmutableArray.CreateBuilder<(string, string, string)>();
            var types = node["type"] is null ? default : OptionOf(node).Types;
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var value in ValuesOf(node["enum"] is null ? "const" : "enum", given))
            {
                if (!types.IsDefault)
                {
                    CheckType(value, types);
                }

                // Symbols, such as "<=", have the names a grammar's literals get.
                var member = Pascal(value.Text) is { Length: > 0 } pascal ? pascal : Positions.MemberName(new[] { value.Text });
                if (members.TryGetValue(member, out var other))
                {
                    throw new SchemaException(value, $"\"{value.Text}\" and \"{other}\" would both be named {member}");
                }

                members[member] = value.Text;
                values.Add((value.Text, member, JsonType(value)));
            }

            return new EnumType(node, name, values.ToImmutable());
        }

        private static bool IsWhole(string number) => decimal.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value == decimal.Truncate(value);

        private static PatternType ReadPattern(JsonNode node, string name)
        {
            _ = PatternOf(node["pattern"]!);
            return new PatternType(node, name, OptionOf(node));
        }

        /// <summary>The text of <paramref name="pattern"/>, checked to be a regular expression.</summary>
        private static string PatternOf(JsonNode pattern)
        {
            try
            {
                _ = new Regex(pattern.Kind == JsonKind.String ? DotNet(pattern.Text) : throw new SchemaException(pattern, "expected a regular expression, a string"), RegexOptions.CultureInvariant);
                return pattern.Text;
            }
            catch (ArgumentException e)
            {
                throw new SchemaException(pattern, e.Message);
            }
        }

        /// <summary>What <c>"$ebnf": "Expression"</c> names: a production, or a terminal.</summary>
        private SchemaType ReadPointer(JsonNode pointer)
        {
            var name = pointer.Kind == JsonKind.String ? pointer.Text : "";
            if (!IsProductionName(name))
            {
                throw new SchemaException(pointer, "\"$ebnf\" is the name of a production, such as \"Expression\", of the grammar the lexer's Ebnf names");
            }

            _pointers.Add((name, pointer));
            if (_terminals.Contains(name))
            {
                return _terminalTypes.TryGetValue(name, out var terminal) ? terminal : _terminalTypes[name] = new TerminalType(pointer, name);
            }

            return _productions.TryGetValue(name, out var production) ? production : _productions[name] = new ProductionType(pointer, name);
        }

        private SchemaType ReadUnion(JsonNode node, JsonNode branches, string name)
        {
            if (branches.Kind != JsonKind.Array || branches.Items.Length == 0)
            {
                throw new SchemaException(branches, "expected a list of schemas");
            }

            var all = new List<(JsonNode, SchemaType)>();
            if (node["oneOf"] != null)
            {
                _exclusive.Add((name, all));
            }

            // Branches that are all scalars with no type of their own in C#, such as a string or a number, make one.
            if (branches.Items.All(IsPlain))
            {
                all.AddRange(branches.Items.Select(b => (b, Read(b, name))));
                return ScalarOf(node, all.SelectMany(b => ((ScalarType)b.Item2).Options));
            }

            var type = new UnionType(node, name);
            _types[node] = type;
            foreach (var branch in branches.Items)
            {
                var read = Listed(Read(branch, name + SuffixOf(branch)));
                if (ReferenceEquals(read, type) || (read is UnionType inner && Holds(inner, type)))
                {
                    throw new SchemaException(branch, "a branch can't be the union it is in");
                }

                all.Add((branch, read));
                if (!type.Branches.Contains(read))
                {
                    type.Branches.Add(read);
                }
            }

            // Plain scalars are one branch, as C# tells them apart by nothing. It goes where the first that takes
            // any text is, so CheckBranches reports what that leaves nothing for, or else where the last is.
            var plain = type.Branches.OfType<ScalarType>().ToList();
            if (plain.Count > 1)
            {
                var at = plain.FirstOrDefault(p => p.TakesAny) ?? plain[plain.Count - 1];
                type.Branches[type.Branches.IndexOf(at)] = ScalarOf(branches, plain.SelectMany(p => p.Options));
                type.Branches.RemoveAll(b => plain.Contains(b));
            }

            return type;
        }

        private static bool Holds(UnionType union, UnionType other) => union.Branches.Any(b => ReferenceEquals(b, other) || (b is UnionType inner && Holds(inner, other)));

        private bool IsPlain(JsonNode node)
        {
            if (node.Kind != JsonKind.Object)
            {
                return false;
            }

            node = node["$ref"] is { } reference ? Follow(node, reference).Target : node;
            return ShapeOf(node) == "scalar";
        }

        /// <summary>What a branch with no name of its own adds to its union's.</summary>
        private static string SuffixOf(JsonNode branch) =>
            branch["properties"] != null ? "Object"
            : branch["additionalProperties"] != null ? "Map"
            : branch["items"] != null ? "List"
            : branch["enum"] != null || branch["const"] != null ? "Value"
            : branch["pattern"] != null ? "Text"
            : "Choice";

        // ------------------------------------------------------------ unions

        /// <summary>
        /// Checks that a value can say which branch it is, as the reader tells them apart: a
        /// scalar by its text, a mapping by its keys, and a sequence by being one.
        /// </summary>
        private static void CheckBranches(UnionType union)
        {
            var branches = union.Flat.ToList();
            SchemaException Ambiguous(SchemaType at, string message) => new SchemaException(at.At, $"{union.Name}: {message}");

            SchemaType? any = null;
            foreach (var branch in branches.Where(b => b is ScalarType or ProductionType or TerminalType or EnumType or PatternType))
            {
                if (any != null)
                {
                    throw Ambiguous(branch is ScalarType ? union : branch, $"{Words(any)} before {Words(branch)} takes every scalar, so put {Words(any)} last, or leave one out");
                }

                any = branch is EnumType or PatternType or ScalarType { TakesAny: false } ? null : branch;
            }

            if (branches.Count(b => b is ScalarType) > 1)
            {
                throw Ambiguous(union, "it has plain scalars, and so does a union in it, and C# can't tell whose a value is; put them in one \"anyOf\"");
            }

            var sequences = branches.Where(b => b is ListedType { Type: ArrayType }).ToList();
            if (sequences.Count > 1)
            {
                throw Ambiguous(sequences[1], $"nothing tells {Words(sequences[0])} from {Words(sequences[1])}, as both are arrays");
            }

            var maps = branches.Where(b => b is ListedType { Type: MapType }).ToList();
            var objects = branches.OfType<ObjectType>().ToList();
            if (maps.Count > 1 || (maps.Count == 1 && objects.Count > 0))
            {
                var other = maps.Count > 1 ? maps[1] : objects[0];
                throw Ambiguous(maps[0], $"nothing tells {Words(maps[0])}, which can have any keys, from {Words(other)}");
            }

            for (var i = 0; i < objects.Count; i++)
            {
                for (var j = 0; j < i; j++)
                {
                    // Each has every key the other must have, so a mapping of those keys is both.
                    if (Allows(objects[i], objects[j]) && Allows(objects[j], objects[i]))
                    {
                        throw Ambiguous(objects[i], $"a mapping can be both {objects[j].Name} and {objects[i].Name}; make a key only one of them has \"required\" in it");
                    }
                }
            }
        }

        /// <summary>
        /// Checks that no value can be two branches of a oneOf, which would then allow neither. Mappings and
        /// sequences can't, once <see cref="CheckBranches"/> can tell them apart, so this is about scalars.
        /// </summary>
        private static void CheckExclusive(string name, List<(JsonNode At, SchemaType Type)> branches)
        {
            static IEnumerable<SchemaType> Flat(SchemaType type) => type is UnionType union ? union.Flat : new[] { type };
            for (var i = 0; i < branches.Count; i++)
            {
                foreach (var (_, before) in branches.Take(i))
                {
                    if (ReferenceEquals(before, branches[i].Type) || Flat(before).Any(a => Flat(branches[i].Type).Any(b => Overlap(a, b))))
                    {
                        throw new SchemaException(branches[i].At, $"{name}: a value can be both this branch and one before it, and \"oneOf\" allows neither then; use \"anyOf\", which takes the first that fits");
                    }
                }
            }
        }

        private static bool Overlap(SchemaType a, SchemaType b)
        {
            static ImmutableArray<ScalarOption> Options(SchemaType type) => type switch
            {
                ScalarType scalar => scalar.Options,
                PatternType pattern => ImmutableArray.Create(pattern.Option),
                _ => ImmutableArray<ScalarOption>.Empty,
            };
            static bool Has(ScalarOption option, string type) => option.Types.Contains(type) || (type == "integer" && option.Types.Contains("number"));
            static bool Reads(SchemaType type) => type is ProductionType or TerminalType;
            static bool IsScalar(SchemaType type) => Reads(type) || type is ScalarType or PatternType or EnumType;

            if (!IsScalar(a) || !IsScalar(b))
            {
                return ReferenceEquals(a, b);
            }

            return (a, b) switch
            {
                _ when Reads(a) || Reads(b) => true,
                (EnumType x, EnumType y) => x.Values.Any(v => y.Values.Any(w => w.Text == v.Text && (w.Type == "string") == (v.Type == "string"))),
                (EnumType x, _) => x.Values.Any(v => Options(b).Any(o => Has(o, v.Type) && !(v.Type == "string" && o.Pattern != null && !Regex.IsMatch(v.Text, DotNet(o.Pattern), RegexOptions.CultureInvariant)))),
                (_, EnumType) => Overlap(b, a),
                _ => Options(a).Any(x => Options(b).Any(y => x.Types.Any(t => Has(y, t)) || y.Types.Any(t => Has(x, t)))),
            };
        }

        private static bool Allows(ObjectType type, ObjectType other) => other.Properties.Where(p => p.Required).All(p => type.Properties.Any(q => q.Key == p.Key));

        private static string Words(SchemaType type) => type switch
        {
            ScalarType => "any scalar",
            ProductionType production => production.Production,
            TerminalType terminal => terminal.Terminal,
            NamedType named => named.Name,
            _ => "a branch",
        };

        // ------------------------------------------------------------ names

        /// <summary>The name of a view's property: <paramref name="name"/>, unless every view has a member with that name.</summary>
        public static string MemberOf(string name) => ViewMembers.Contains(name) ? name + "Property" : name;

        private static string NameIn(string text, int start, int end, string what) =>
            Pascal(text) is { Length: > 0 } name ? name : throw new SchemaException(start, end, $"the {what} \"{text}\" has no letters or digits to name it by in C#");

        /// <summary>A key or a title as a C# name: <c>group-by</c> is GroupBy, <c>createdAt</c> CreatedAt, and <c>2d</c> _2d.</summary>
        private static string Pascal(string text)
        {
            var result = new StringBuilder();
            var starts = true;
            foreach (var c in text)
            {
                if (!char.IsLetterOrDigit(c))
                {
                    starts = true;
                    continue;
                }

                result.Append(starts ? char.ToUpperInvariant(c) : c);
                starts = false;
            }

            return result.Length > 0 && char.IsDigit(result[0]) ? "_" + result : result.ToString();
        }
    }
}
