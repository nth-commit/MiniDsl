using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MiniDsl
{
    /// <summary>
    /// What a parser gets from a schema: a view for each object and entry, a union for each anyOf,
    /// an enum for each enum, and the reader of the YAML's tokens, with the shapes it walks. They go
    /// in a file of their own, beside the parser of the grammar the schema points to.
    /// </summary>
    internal sealed partial class Emitter
    {
        private const string LinqEnumerable = "global::System.Linq.Enumerable";

        /// <summary>The schema of a lexer that has one, or null.</summary>
        private readonly SchemaFile? _schema;

        /// <summary>The kinds the tree has besides Error and Misplaced: the schema's, then the grammar's productions.</summary>
        private IEnumerable<string> TreeKinds => (_schema?.Kinds ?? Enumerable.Empty<string>()).Concat(_productions);

        /// <summary>The part of a schema's parser that isn't a grammar's: <see cref="Emit()"/> writes the rest.</summary>
        public string EmitSchema() => Emit(() =>
        {
            foreach (var type in _schema!.Types)
            {
                switch (type)
                {
                    case ObjectType o:
                        ObjectView(o);
                        break;
                    case EntryType entry:
                        EntryView(entry);
                        break;
                    case ListedType listed:
                        ListedView(listed);
                        break;
                    case UnionType union:
                        UnionOf(union);
                        break;
                    case EnumType values:
                        EnumOf(values);
                        ScalarToken(values, values.Name);
                        break;
                    case PatternType:
                        ScalarToken(type, null);
                        break;
                }
            }

            Lines($$"""
                /// <summary>What <paramref name="node"/> holds after its first <paramref name="skip"/> children, such as its key, layout aside.</summary>
                private static global::System.Collections.Generic.IEnumerable<Element> Held(Node? node, int skip) =>
                    node is null
                        ? {{LinqEnumerable}}.Empty<Element>()
                        : {{LinqEnumerable}}.Where({{LinqEnumerable}}.Skip(node.Children, skip), child => child is not Leaf { Terminal: "{{Newline}}" or "{{Indent}}" or "{{Dedent}}" });

                """);
            SchemaErrors();
            ReadAs();
            Shapes();
            Lines(SchemaRuntime.Reader.Replace("EMPTY_IS_ABSENT", _target.StrictEmptyValues ? "false" : "true").Replace("LEXER", Lexer));
        }, "using System.Linq;");

        private void SchemaErrors() => Lines(SchemaRuntime.Errors + "\n");

        /// <summary>The docs of a type or a property: its description, or <paramref name="otherwise"/>.</summary>
        private void Summary(string? description, string otherwise)
        {
            var lines = Escape(string.IsNullOrWhiteSpace(description) ? otherwise : description!).Replace("\r", "").Split('\n');
            if (lines.Length == 1)
            {
                Line($"/// <summary>{lines[0]}</summary>");
                return;
            }

            Line("/// <summary>");
            foreach (var line in lines)
            {
                Line(("/// " + line).TrimEnd());
            }

            Line("/// </summary>");
        }

        // ------------------------------------------------------------ views

        /// <summary>The C# type a value is read as, in full.</summary>
        private string TypeOf(SchemaType type) => Q + type switch
        {
            ObjectType or EntryType or ListedType => ((NamedType)type).Name + "Syntax",
            UnionType union => union.Name,
            EnumType or PatternType => ((NamedType)type).Name + "Token",
            ProductionType production => production.Production + "Syntax",
            TerminalType terminal => MiniDsl.Views.TokenType(terminal.Terminal),
            _ => MiniDsl.Views.TokenType("Scalar"),
        };

        /// <summary>The kind of node or the terminal of the leaf a value is; null for a union.</summary>
        private static (string? Kind, string? Terminal) MarkOf(SchemaType type) => type switch
        {
            ObjectType or EntryType or ListedType => (((NamedType)type).Name, null),
            ProductionType production => (production.Production, null),
            EnumType or PatternType => (null, ((NamedType)type).Name),
            TerminalType terminal => (null, terminal.Terminal),
            ScalarType => (null, "Scalar"),
            _ => (null, null),
        };

        /// <summary>The pattern of the element a value is, which names it <c>read</c>.</summary>
        private string PatternOf(SchemaType type) => MarkOf(type) switch
        {
            ({ } kind, _) => $"{Q}Node {{ Kind: {Q}Kind.{Id(kind)} }} read",
            (_, { } terminal) => $"{Q}Leaf {{ Terminal: {Quote(terminal)} }} read",
            _ => throw new InvalidOperationException("a union has no pattern"),
        };

        /// <summary>The element <c>element</c> as <paramref name="type"/>, or null for another element, such as an error.</summary>
        private string Reading(SchemaType type) => type is UnionType
            ? $"{TypeOf(type)}.From(element)"
            : $"element is {PatternOf(type)} ? new {TypeOf(type)}(read) : ({TypeOf(type)}?)null";

        /// <summary>A view's property for a value in <paramref name="elements"/>: a list for an array or a map, and else the value or null.</summary>
        private void ValueMember(string member, SchemaType type, string elements)
        {
            var item = type switch
            {
                ArrayType array => array.Item,
                MapType map => map.Entry,
                _ => null,
            };
            Line(item is null
                ? $"public {TypeOf(type)}? {Id(member)} => {LinqEnumerable}.FirstOrDefault({LinqEnumerable}.Select({elements}, element => {Reading(type)}), read => read is not null);"
                : $"public {ReadOnlyList}<{TypeOf(item)}> {Id(member)} => {LinqEnumerable}.ToList({LinqEnumerable}.OfType<{TypeOf(item)}>({LinqEnumerable}.Select({elements}, element => {Reading(item)})));");
        }

        private void SchemaView(NamedType type, string otherwise)
        {
            Summary(type.Description, otherwise);
            Line($"public sealed partial class {type.Name}Syntax");
            Open();
            Line($"/// <summary>A view of <paramref name=\"node\"/>, a {type.Name} node.</summary>");
            Line($"public {type.Name}Syntax({Q}Node node) => Node = node;");
            Line();
            Line("/// <summary>The node the view reads.</summary>");
            Line($"public {Q}Node Node {{ get; }}");
        }

        private void ObjectView(ObjectType type)
        {
            SchemaView(type, $"A {type.Name}: a mapping.");
            foreach (var property in type.Properties)
            {
                Line();
                Summary(property.Description, $"The value of '{property.Key}'.");
                Line(property.Type is ArrayType or MapType
                    ? "/// <remarks>Empty when the text has none. What the parser reported an error for isn't among them.</remarks>"
                    : property.Required
                        ? "/// <remarks>Null when the text doesn't have it, or has something else there, which the parser reports.</remarks>"
                        : "/// <remarks>Null when the text doesn't have it, or has something else there, which the parser reports; <c>Node.First</c> of its kind tells the two apart.</remarks>");
                ValueMember(property.Member, property.Type, $"{Q}Held(Node.First({Q}Kind.{Id(property.Kind)}), 2)");
            }

            Close();
            Line();
        }

        private void EntryView(EntryType type)
        {
            SchemaView(type, "An entry: its key, and its value.");
            Line();
            Line(type.Terminal is null ? "/// <summary>The entry's key.</summary>" : $"/// <summary>The entry's key; null when it isn't {Article(type.Terminal)}, which the parser reports.</summary>");
            var key = type.Terminal ?? "Scalar";
            Line($"public {Q}{MiniDsl.Views.TokenType(key)}? {Id(type.KeyMember)} => Node.HasLeaf(1, {Quote(key)}) ? new {Q}{MiniDsl.Views.TokenType(key)}(({Q}Leaf)Node.Children[1]) : null;");
            Line();
            Line(type.Value is ArrayType or MapType
                ? "/// <summary>The entry's value.</summary>"
                : "/// <summary>The entry's value; null when the text has something else there, which the parser reports.</summary>");
            ValueMember("Value", type.Value, $"{Q}Held(Node, 2)");
            Close();
            Line();
        }

        private void ListedView(ListedType type)
        {
            var array = type.Type is ArrayType;
            SchemaView(type, array ? $"A {type.Name}: a sequence." : $"A {type.Name}: a mapping of names.");
            Line();
            Line(array ? "/// <summary>The sequence's items.</summary>" : "/// <summary>The mapping's entries.</summary>");
            ValueMember(array ? "Items" : "Entries", type.Type, $"{Q}Held(Node, 0)");
            Close();
            Line();
        }

        private void UnionOf(UnionType type)
        {
            Summary(type.Description, $"One of the branches of {type.Name}.");
            Line($"public union {type.Name}({string.Join(", ", type.Branches.Select(TypeOf))})");
            Open();
            Line("/// <summary>The branch <paramref name=\"element\"/> was read as; null for an error.</summary>");
            Line($"public static {Q}{type.Name}? From({Q}Element element)");
            Open();
            Line("switch (element)");
            Open();
            foreach (var branch in type.Branches.Where(b => b is not UnionType))
            {
                Line($"case {PatternOf(branch)}: return new {Q}{type.Name}(new {TypeOf(branch)}(read));");
            }

            foreach (var branch in type.Branches.OfType<UnionType>())
            {
                Line($"case var _ when {TypeOf(branch)}.From(element) is {{ }} read: return new {Q}{type.Name}(read);");
            }

            Line("default: return null;");
            Close();
            Close();
            Close();
            Line();
        }

        private void EnumOf(EnumType type)
        {
            Summary(type.Description, $"The values of {type.Name}.");
            Line($"public enum {type.Name}");
            Open();
            foreach (var (text, member, _) in type.Values)
            {
                Line($"/// <summary><c>{Escape(text)}</c></summary>");
                Line($"{Id(member)},");
            }

            Close();
            Line();
        }

        /// <summary>The token of a scalar with a type of its own: one of an enum's values, or text that matches a pattern.</summary>
        private void ScalarToken(NamedType type, string? values)
        {
            var name = type.Name + "Token";
            Summary(values is null ? type.Description : null, $"A scalar that is {Article(type.Name)}.");
            Line($"public sealed partial class {name}");
            Open();
            Lines($$"""
                /// <summary>A view of <paramref name="leaf"/>, a scalar read as {{type.Name}}.</summary>
                public {{name}}({{Q}}Leaf leaf) => Leaf = leaf;

                /// <summary>The leaf in the tree that holds the scalar.</summary>
                public {{Q}}Leaf Leaf { get; }

                /// <summary>The scalar.</summary>
                public {{Token}} Token => Leaf.Token;

                /// <summary>The scalar's text.</summary>
                public string Text => Leaf.Token.Text;

                /// <summary>Where the scalar is in the input.</summary>
                public {{Shared}}.Span Span => Leaf.Token.Span;

                """);
            if (type is EnumType { Values: var members })
            {
                Line("/// <summary>Which value it is; null for text that is none of them, which the parser reports.</summary>");
                Line($"public {Q}{values}? Value => Text switch");
                Line("{");
                foreach (var (text, member, _) in members)
                {
                    Line($"    {Literal(text)} => {Q}{values}.{Id(member)},");
                }

                Line("    _ => null,");
                Line("};");
                Line();
            }

            Line("public override string ToString() => Text;");
            Close();
            Line();
        }

        // ------------------------------------------------------------ the reader

        /// <summary>
        /// Parse and ExpectedAt of a text; with more than one document, also the Root enum, and both for
        /// a root, where those without one read the first.
        /// </summary>
        private void Documents()
        {
            var roots = _schema!.Roots;
            var first = roots[0].Name;
            var many = roots.Length > 1;
            var asFirst = many ? $" It is read as the first root, {Escape(first)}." : "";
            Lines($$"""
                /// <summary>
                /// Parses <paramref name="text"/> by the schema: its structure as the schema has it, and
                /// each scalar with a grammar as the grammar does. What doesn't fit becomes an Error node,
                /// and parsing goes on after it. <paramref name="problems"/> gets what the lexer can't read,
                /// and what the structure has right but the schema doesn't allow, such as an unknown key.{{asFirst}}
                /// </summary>
                public static Result Parse(string text, {{Shared}}.Problems problems) => new SchemaReader(text, problems, Kind.{{Id(first)}}).Run();

                /// <summary>
                /// What can stand at <paramref name="offset"/>: a mapping's keys and an enum's values, in
                /// quotes, or in a scalar with a grammar, what the grammar lets stand there.{{asFirst}}
                /// </summary>
                public static {{ReadOnlyList}}<string> ExpectedAt(string text, int offset) => SchemaReader.ExpectedAt(text, offset, Kind.{{Id(first)}});

                """);
            if (!many)
            {
                return;
            }

            Lines($$"""
                /// <summary>The documents a text can be, as Roots on [GeneratedParser] names them.</summary>
                public enum Root
                {
                {{string.Join("\n", roots.Select(r => $"    /// <summary>A text that is {Escape(r.Name)}.</summary>\n    {Id(r.Name)},"))}}
                }

                /// <summary>Every root, in the order of <see cref="Root"/>.</summary>
                public static {{ReadOnlyList}}<Root> AllRoots { get; } = new[] { {{string.Join(", ", roots.Select(r => $"Root.{Id(r.Name)}"))}} };

                /// <summary>What <see cref="Parse(string, {{Shared}}.Problems)"/> gives, with the text read as <paramref name="root"/>.</summary>
                public static Result Parse(string text, {{Shared}}.Problems problems, Root root) => new SchemaReader(text, problems, KindOf(root)).Run();

                /// <summary>What <see cref="ExpectedAt(string, int)"/> gives, with the text read as <paramref name="root"/>.</summary>
                public static {{ReadOnlyList}}<string> ExpectedAt(string text, int offset, Root root) => SchemaReader.ExpectedAt(text, offset, KindOf(root));

                private static Kind KindOf(Root root) => root switch
                {
                {{string.Join("\n", roots.Select(r => $"    Root.{Id(r.Name)} => Kind.{Id(r.Name)},"))}}
                    _ => throw new global::System.ArgumentOutOfRangeException(nameof(root), root, null),
                };

                """);
        }

        /// <summary>What the reader asks of the grammar's parser: a token as a terminal, and a scalar as a production.</summary>
        private void ReadAs()
        {
            var tokens = $"{ReadOnlyList}<{Token}> tokens";
            var many = _roots.Length > 1;
            var parse = _roots.Length == 0 ? "throw new global::System.InvalidOperationException(\"The schema has no scalar with a grammar.\")"
                : many ? $"Parse(tokens, ScalarRootOf(root))" : "Parse(tokens)";
            var expected = _roots.Length == 0 ? $"global::System.Array.Empty<string>()" : many ? "ExpectedAt(tokens, index, ScalarRootOf(root))" : "ExpectedAt(tokens, index)";
            var allowed = _allowed.Count == 0 ? "null" : $"StandsFor(token, terminal, false) is {{ }} kind ? new {Token}(kind, token.Text, token.Span, token.Extent) : null";
            Lines($$"""
                /// <summary><paramref name="token"/> as <paramref name="terminal"/>; null when it isn't one.</summary>
                private static {{Token}}? ReadAs({{Token}} token, string terminal) => Matches(token, terminal) ? token : {{allowed}};

                private sealed partial class SchemaReader
                {
                    /// <summary>What a scalar with a grammar is: the node the grammar's parser gives.</summary>
                    private static Result ParseScalar(Kind root, {{tokens}}) => {{Qualified(parse)}};

                    private static {{ReadOnlyList}}<string> ExpectedInScalar(Kind root, {{tokens}}, int index) => {{Qualified(expected)}};

                    private static string TerminalWords(string terminal) => {{TerminalWords()}};
                """);
            if (many)
            {
                _indent++;
                Line();
                Line($"private static {Q}ScalarRoot ScalarRootOf(Kind kind) => kind switch");
                Line("{");
                foreach (var root in _roots)
                {
                    Line($"    Kind.{Id(root)} => {Q}ScalarRoot.{Id(root)},");
                }

                Line("    _ => throw new global::System.ArgumentOutOfRangeException(nameof(kind), kind, null),");
                Line("};");
                _indent--;
            }

            Line("}");
            Line();
        }

        /// <summary>A call of the parser class's own Parse or ExpectedAt, from the reader, which has an ExpectedAt too.</summary>
        private string Qualified(string call) => call.StartsWith("Parse(", StringComparison.Ordinal) || call.StartsWith("ExpectedAt(", StringComparison.Ordinal) ? Q + call : call;

        /// <summary>What an error calls a terminal: the language's words for its kind of token, or its name.</summary>
        private string TerminalWords()
        {
            var terminals = _schema!.Types.OfType<EntryType>().Select(e => e.Terminal).OfType<string>()
                .Concat(_schema.Pointers.Select(p => p.Name).Where(_terminals.Contains))
                .Distinct(StringComparer.Ordinal).ToList();
            return _roots.Length == 0 || terminals.Count == 0
                ? "terminal"
                : "terminal switch { " + string.Join(" ", terminals.Select(t => $"{Quote(t)} => ExpectedLabel({TokenKind}.{_kinds[t]}) ?? terminal,")) + " _ => terminal }";
        }

        /// <summary>The schema, as the reader walks it: a field for each type with a name, which others refer to.</summary>
        private void Shapes()
        {
            Line("private sealed partial class SchemaReader");
            Open();
            Line($"/// <summary>{Escape(_target.SchemaName)}, as the reader walks it.</summary>");
            Line("private static class Shapes");
            Open();
            Line("public static Mapping RootOf(Kind root) => root switch");
            Line("{");
            foreach (var root in _schema!.Roots)
            {
                Line($"    Kind.{Id(root.Name)} => {root.Name}Shape,");
            }

            Line("    _ => throw new global::System.ArgumentOutOfRangeException(nameof(root), root, null),");
            Line("};");
            foreach (var type in _schema.Types.Where(t => t is not EntryType))
            {
                Line();
                switch (type)
                {
                    case ObjectType { Properties: { Count: > 0 } properties }:
                        Line($"private static readonly Mapping {type.Name}Shape = new Mapping(");
                        Line($"    Kind.{Id(type.Name)},");
                        foreach (var property in properties)
                        {
                            var end = ReferenceEquals(property, properties[properties.Count - 1]) ? ")" : ",";
                            Line($"    new Property({Literal(property.Key)}, Kind.{Id(property.Kind)}, {ShapeOf(property.Type)}{(property.Required ? ", required: true" : "")}){(end == "," ? "," : ")" + Rest((ObjectType)type) + ";")}");
                        }

                        break;
                    case ObjectType:
                        Line($"private static readonly Mapping {type.Name}Shape = new Mapping(Kind.{Id(type.Name)}){Rest((ObjectType)type)};");
                        break;
                    case UnionType union:
                        Line($"private static readonly Shape {type.Name}Shape = new Choice({Quote(union.Name)}, {string.Join(", ", union.Branches.Select(ShapeOf))});");
                        break;
                    case ListedType listed:
                        Line($"private static readonly Shape {type.Name}Shape = {ShapeOf(listed.Type, "Kind." + Id(type.Name))};");
                        break;
                    case EnumType values:
                        Line($"private static readonly Shape {type.Name}Shape = new Scalar({Quote(type.Name)}, values: new[] {{ {string.Join(", ", values.Values.Select(v => Literal(v.Text)))} }}{(values.Values.Any(v => v.Type != "string") ? $", types: new[] {{ {string.Join(", ", values.Values.Select(v => Literal(v.Type)))} }}" : "")});");
                        break;
                    case PatternType pattern:
                        Line($"private static readonly Shape {type.Name}Shape = new Scalar({Quote(type.Name)}, options: new[] {{ {pattern.Option.Code} }});");
                        break;
                }
            }

            Close();
            Close();
            Line();
        }

        private string ShapeOf(SchemaType type) => ShapeOf(type, null);

        /// <param name="node">The kind of an array's or a map's own node; null for none.</param>
        private string ShapeOf(SchemaType type, string? node)
        {
            var own = node is null ? "" : ", " + node;
            return type switch
            {
                ArrayType array => $"new Items({ShapeOf(array.Item)}{own}){LimitsOf(array.Limits)}",
                MapType map => $"new Names(Kind.{Id(map.Entry.Name)}, {(map.Entry.Terminal is { } terminal ? Quote(terminal) : "null")}, {ShapeOf(map.Entry.Value)}{own}){LimitsOf(map.Limits)}",
                ProductionType production => $"new Grammar(Kind.{Id(production.Production)}, {Quote(Article(Spaced(production.Production)))})",
                TerminalType single => $"new Single({Quote(single.Terminal)})",
                NamedType named => $"new Reference(() => {named.Name}Shape)",
                ScalarType { Options: { Length: 1 } options } when options[0].TakesAny && options[0].Types.Length == 1 => "new Scalar()",
                ScalarType scalar => $"new Scalar(options: new[] {{ {string.Join(", ", scalar.Options.Select(o => o.Code))} }})",
                _ => throw new InvalidOperationException("a type with no shape"),
            };
        }

        /// <summary>What a mapping's shape has besides its properties.</summary>
        private static string Rest(ObjectType type)
        {
            var choices = type.Choices.Select(c => $"new KeyChoice({(c.One ? "true" : "false")}, {string.Join(", ", c.Sets.Select(set => $"new[] {{ {string.Join(", ", set.Select(Literal))} }}"))})").ToList();
            var parts = new List<string>();
            if (!type.Limits.IsEmpty)
            {
                parts.Add($"Limits = new[] {{ {string.Join(", ", type.Limits.Select(l => l.Code))} }}");
            }

            if (choices.Count > 0)
            {
                parts.Add($"Choices = new[] {{ {string.Join(", ", choices)} }}");
            }

            return parts.Count == 0 ? "" : $" {{ {string.Join(", ", parts)} }}";
        }

        private static string LimitsOf(System.Collections.Immutable.ImmutableArray<SchemaLimit> limits) =>
            limits.IsEmpty ? "" : $" {{ Limits = new[] {{ {string.Join(", ", limits.Select(l => l.Code))} }} }}";

        /// <summary>A production's name in words: <c>OrderBy</c> is order by.</summary>
        private static string Spaced(string name)
        {
            var words = new StringBuilder();
            for (var i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]) && name[i - 1] != '_')
                {
                    words.Append(' ');
                }

                words.Append(name[i] == '_' ? ' ' : char.ToLowerInvariant(name[i]));
            }

            return words.ToString();
        }

        /// <summary>Text the schema gives as a C# string, whatever is in it.</summary>
        private static string Literal(string text) => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(text, quote: true);

        private static string Article(string name) => ("aeiouAEIOU".IndexOf(name[0]) >= 0 ? "an " : "a ") + name;
    }
}
