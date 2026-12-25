using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MiniDsl.Yaml.Generator
{
    /// <summary>
    /// Writes the JSON Schema of a MiniDsl.Yaml language for a class marked [GeneratedYamlSchema]:
    /// Of, which builds the schema from the parser's grammar with a YamlSchemaWriter, a Place enum,
    /// with a value for each production and each option of a choice, and Hooks over it.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class YamlSchemaGenerator : IIncrementalGenerator
    {
        private static readonly DiagnosticDescriptor NotYaml = new DiagnosticDescriptor(
            "YS001", "The parser doesn't read YAML", "{0}'s parser, {1}, must read the tokens of a lexer marked [GeneratedYamlLexer] with KEY among its ExtraTerminals",
            "YamlSchemaGenerator", DiagnosticSeverity.Error, isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor NoGrammar = new DiagnosticDescriptor(
            "YS002", "The grammar can't be read", "{0}: {1}", "YamlSchemaGenerator", DiagnosticSeverity.Error, isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor NamesClash = new DiagnosticDescriptor(
            "YS003", "Definition names clash", "{0}: the productions {1} and {2} would both be the definition {3}; rename one",
            "YamlSchemaGenerator", DiagnosticSeverity.Error, isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor BadGroup = new DiagnosticDescriptor(
            "YS004", "Exclusive keys don't fit the grammar", "{0}: [ExclusiveKeys(\"{1}\", ...)]: {2}",
            "YamlSchemaGenerator", DiagnosticSeverity.Error, isEnabledByDefault: true);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var schemas = context.SyntaxProvider.ForAttributeWithMetadataName(
                "MiniDsl.Yaml.GeneratedYamlSchemaAttribute",
                (node, _) => node is ClassDeclarationSyntax,
                (ctx, _) => Read((INamedTypeSymbol)ctx.TargetSymbol, ctx.TargetNode.GetLocation()));

            var grammars = context.AdditionalTextsProvider
                .Where(t => t.Path.EndsWith(".ebnf", StringComparison.OrdinalIgnoreCase))
                .Select((t, ct) => (Path: t.Path.Replace('\\', '/'), Text: t.GetText(ct)?.ToString() ?? ""))
                .Collect();

            context.RegisterSourceOutput(schemas.Combine(grammars), (output, pair) =>
            {
                var target = pair.Left;
                if (target.Grammar is null)
                {
                    output.ReportDiagnostic(Diagnostic.Create(NotYaml, target.Location, target.ClassName, target.Parser));
                    return;
                }

                var name = target.Grammar.Replace('\\', '/');
                var text = pair.Right.FirstOrDefault(g => g.Path == name || g.Path.EndsWith("/" + name, StringComparison.Ordinal)).Text;
                if (text is null)
                {
                    output.ReportDiagnostic(Diagnostic.Create(NoGrammar, target.Location, target.Grammar, "no AdditionalFiles item has this name"));
                    return;
                }

                GrammarFile file;
                try
                {
                    file = Ebnf.ReadFile(text);
                }
                catch (GrammarException e)
                {
                    output.ReportDiagnostic(Diagnostic.Create(NoGrammar, target.Location, target.Grammar, e.Message));
                    return;
                }

                var clash = file.Productions.Keys
                    .GroupBy(p => DefinitionName(p, target.SnakeCase), StringComparer.Ordinal)
                    .FirstOrDefault(g => g.Count() > 1);
                if (clash != null)
                {
                    var both = clash.OrderBy(p => p, StringComparer.Ordinal).ToList();
                    output.ReportDiagnostic(Diagnostic.Create(NamesClash, target.Location, target.Grammar, both[0], both[1], clash.Key));
                    return;
                }

                var groups = new List<KeyGroup>();
                for (var i = 0; i < target.Groups.Length; i++)
                {
                    if (Misfit(file, target.Groups[i]) is { } misfit)
                    {
                        output.ReportDiagnostic(Diagnostic.Create(BadGroup, target.GroupLocations[i], target.Grammar, target.Groups[i].Production, misfit));
                    }
                    else
                    {
                        groups.Add(target.Groups[i]);
                    }
                }

                output.AddSource(target.HintName + ".Schema.g.cs", SourceText.From(new Writer(target, file, groups).Emit(), Encoding.UTF8));
            });
        }

        /// <summary>
        /// Why <paramref name="group"/> doesn't fit the grammar: its production isn't a choice of
        /// options with quoted keys, or a key isn't one of them. Null when it fits.
        /// </summary>
        private static string? Misfit(GrammarFile file, KeyGroup group)
        {
            if (!file.Productions.TryGetValue(group.Production, out var body) || body is not Alternatives choice)
            {
                return $"{group.Production} isn't a choice of options with quoted keys";
            }

            var quoted = choice.Options
                .Select(o => o is Sequence s ? s.Items : ImmutableArray.Create(o))
                .Select(items => items.Length >= 2 && items[0] is Reference { Name: "KEY" } && items[1] is Literal key ? key.Text : null)
                .Where(k => k != null)
                .Select(k => k!)
                .ToList();
            if (quoted.Count == 0)
            {
                return $"{group.Production} isn't a choice of options with quoted keys";
            }

            if (group.Keys.Length == 0)
            {
                return "it names no keys";
            }

            var unknown = group.Keys.Where(k => !quoted.Contains(k)).ToList();
            return unknown.Count > 0
                ? $"{string.Join(", ", unknown.Select(k => $"'{k}'"))} {(unknown.Count == 1 ? "isn't a quoted key" : "aren't quoted keys")} of {group.Production}'s options, which are {string.Join(", ", quoted.Select(k => $"'{k}'"))}"
                : null;
        }

        /// <summary>The schema class, its parser's starts and grammar; Grammar is null when the parser doesn't read YAML with KEY.</summary>
        private static Target Read(INamedTypeSymbol symbol, Location location)
        {
            var parser = symbol.GetAttributes()
                .First(a => a.AttributeClass?.ToDisplayString() == "MiniDsl.Yaml.GeneratedYamlSchemaAttribute")
                .ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol;
            var parsed = parser?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "MiniDsl.GeneratedParserAttribute");
            var lexer = parsed?.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol;
            var yaml = lexer?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "MiniDsl.Yaml.GeneratedYamlLexerAttribute");
            var keys = yaml != null && Strings(yaml, "ExtraTerminals").Contains("KEY");
            // SnakeCase is 0, the default; Production is 1.
            var snake = symbol.GetAttributes()
                .First(a => a.AttributeClass?.ToDisplayString() == "MiniDsl.Yaml.GeneratedYamlSchemaAttribute")
                .NamedArguments.All(n => n.Key != "DefinitionNames" || n.Value.Value is not int naming || naming == 0);
            var exclusive = symbol.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "MiniDsl.Yaml.ExclusiveKeysAttribute").ToList();
            var groups = exclusive
                .Select(a => new KeyGroup(
                    a.ConstructorArguments.Length > 0 ? a.ConstructorArguments[0].Value as string ?? "" : "",
                    a.ConstructorArguments.Length > 1 && !a.ConstructorArguments[1].IsNull
                        ? a.ConstructorArguments[1].Values.Select(v => v.Value as string).Where(k => k != null).Select(k => k!).ToImmutableArray()
                        : ImmutableArray<string>.Empty,
                    a.NamedArguments.Any(n => n.Key == "Required" && n.Value.Value is true)))
                .ToImmutableArray();
            var groupLocations = exclusive.Select(a => a.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? location).ToImmutableArray();
            return new Target(
                symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString(),
                symbol.Name,
                symbol.DeclaredAccessibility == Accessibility.Public ? "public" : "internal",
                parser?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "?",
                keys ? yaml!.ConstructorArguments.FirstOrDefault().Value as string : null,
                parsed == null ? ImmutableArray<string>.Empty : Strings(parsed, "Starts"),
                location,
                snake,
                groups,
                groupLocations);
        }

        private static ImmutableArray<string> Strings(AttributeData attribute, string name) =>
            attribute.NamedArguments
                .Where(n => n.Key == name && !n.Value.IsNull)
                .SelectMany(n => n.Value.Values.Select(v => v.Value as string))
                .Where(s => s != null)
                .Select(s => s!)
                .ToImmutableArray();

        /// <summary>
        /// The name of <paramref name="production"/>'s definition: the name itself, or with
        /// <paramref name="snake"/> its words in lowercase joined by underscores, such as
        /// <c>field_value</c> for FieldValue and <c>http_body</c> for HTTPBody.
        /// </summary>
        internal static string DefinitionName(string production, bool snake)
        {
            if (!snake)
            {
                return production;
            }

            var text = new StringBuilder();
            for (var i = 0; i < production.Length; i++)
            {
                var c = production[i];
                if (char.IsUpper(c) && i > 0 && production[i - 1] != '_'
                    && (char.IsLower(production[i - 1]) || char.IsDigit(production[i - 1]) || (i + 1 < production.Length && char.IsLower(production[i + 1]))))
                {
                    text.Append('_');
                }

                text.Append(char.ToLowerInvariant(c));
            }

            return text.ToString();
        }

        /// <summary>An [ExclusiveKeys] group: a choice production, its keys, and whether a mapping must have one.</summary>
        private sealed record KeyGroup(string Production, ImmutableArray<string> Keys, bool Required)
        {
            public bool Equals(KeyGroup? other) =>
                other != null && Production == other.Production && Keys.SequenceEqual(other.Keys) && Required == other.Required;

            public override int GetHashCode() => (Production, Keys.Length, Required).GetHashCode();
        }

        private sealed record Target(
            string? Namespace, string ClassName, string Accessibility, string Parser, string? Grammar, ImmutableArray<string> Starts, Location Location,
            bool SnakeCase, ImmutableArray<KeyGroup> Groups, ImmutableArray<Location> GroupLocations)
        {
            public string HintName => Namespace is null ? ClassName : Namespace + "." + ClassName;

            // A location isn't equatable across runs; the class's name and attributes are what count.
            public bool Equals(Target? other) =>
                other != null && Namespace == other.Namespace && ClassName == other.ClassName && Accessibility == other.Accessibility &&
                Parser == other.Parser && Grammar == other.Grammar && Starts.SequenceEqual(other.Starts) && SnakeCase == other.SnakeCase &&
                Groups.SequenceEqual(other.Groups);

            public override int GetHashCode() => (Namespace, ClassName, Parser, Grammar).GetHashCode();
        }

        /// <summary>The C# of one schema class: each production's schema as calls to the writer, w.</summary>
        private sealed class Writer
        {
            private const string Key = "KEY";
            private const string Newline = "NEWLINE";
            private const string Indent = "INDENT";
            private const string Dedent = "DEDENT";

            private readonly Target _target;
            private readonly GrammarFile _file;
            private readonly List<string> _places = new List<string>();
            private readonly Dictionary<(string Production, int Option), string> _optionPlaces = new Dictionary<(string, int), string>();
            private readonly HashSet<string> _structural;
            private readonly HashSet<string> _keyed;
            private readonly Queue<string> _pending = new Queue<string>();
            private readonly IReadOnlyList<KeyGroup> _groups;

            public Writer(Target target, GrammarFile file, IReadOnlyList<KeyGroup> groups)
            {
                _target = target;
                _file = file;
                _groups = groups;
                var taken = new HashSet<string>(StringComparer.Ordinal);
                foreach (var production in file.Productions.Keys.OrderBy(p => p, StringComparer.Ordinal))
                {
                    _places.Add(Take(taken, production));
                }

                foreach (var production in file.Productions.Keys.OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (file.Productions[production] is Alternatives alternatives)
                    {
                        for (var i = 0; i < alternatives.Options.Length; i++)
                        {
                            if (alternatives.Options[i] is Reference r && IsProduction(r.Name))
                            {
                                continue;
                            }

                            var name = !alternatives.Names.IsDefault && alternatives.Names[i] is { } given
                                ? given + production
                                : Items(alternatives.Options[i]) is { Count: >= 2 } items && items[0] is Reference { Name: Key } && items[1] is Literal key
                                    ? Pascal(key.Text) + production
                                    : production + (i + 1);
                            var place = Take(taken, name);
                            _places.Add(place);
                            _optionPlaces[(production, i)] = place;
                        }
                    }
                }

                _structural = Closure(n => n is Reference { Name: Key or Indent });
                _keyed = Keyed();
            }

            public string Emit()
            {
                var starts = _target.Starts.IsDefaultOrEmpty ? new[] { _file.First! } : _target.Starts.ToArray();
                var place = $"{_target.ClassName}.Place";
                var writer = $"global::MiniDsl.Yaml.YamlSchemaWriter<{place}>";
                var body = new StringBuilder();
                body.Append($$"""
                    static partial class {{_target.ClassName}}
                    {
                        /// <summary>A place of the grammar: a production, or an option of a choice, for the hooks.</summary>
                        {{_target.Accessibility}} enum Place
                        {
                    {{string.Join("\n", _places.Select(p => $"        {p},"))}}
                        }

                        /// <summary>What the language adds to the schema its grammar gives: descriptions, required keys, values.</summary>
                        {{_target.Accessibility}} abstract class Hooks : global::MiniDsl.Yaml.YamlSchemaHooks<Place>
                        {
                        }

                        private sealed class Defaults : Hooks
                        {
                        }

                    """);
                if (starts.Length == 1)
                {
                    body.Append($$"""
                            /// <summary>The JSON Schema of a document, with what <paramref name="hooks"/> add.</summary>
                            {{_target.Accessibility}} static global::System.Text.Json.Nodes.JsonObject Of(Hooks? hooks = null)
                            {
                                var w = new {{writer}}(hooks ?? new Defaults());
                                return w.Document({{Root(starts[0])}});
                            }

                            /// <summary>
                            /// The keys of a document's mappings, by the grammar's shape: the hooks say which places
                            /// are in it and which are catch-alls, and their values are left out.
                            /// </summary>
                            {{_target.Accessibility}} static global::MiniDsl.Yaml.YamlKeys Keys(Hooks? hooks = null)
                            {
                                var w = {{writer}}.Shape(hooks ?? new Defaults());
                                return w.Keys({{Root(starts[0])}});
                            }

                        """);
                }
                else
                {
                    body.Append($$"""
                            /// <summary>The JSON Schema of a document that is <paramref name="start"/>, with what <paramref name="hooks"/> add.</summary>
                            {{_target.Accessibility}} static global::System.Text.Json.Nodes.JsonObject Of({{_target.Parser}}.Start start, Hooks? hooks = null)
                            {
                                var w = new {{writer}}(hooks ?? new Defaults());
                                return w.Document(start switch
                                {
                        {{string.Join("\n", starts.Select(s => $"            {_target.Parser}.Start.{s} => {Root(s)},"))}}
                                    _ => throw new global::System.ArgumentOutOfRangeException(nameof(start)),
                                });
                            }

                            /// <summary>
                            /// The keys of the mappings of a document that is <paramref name="start"/>, by the grammar's
                            /// shape: the hooks say which places are in it and which are catch-alls, and their values are left out.
                            /// </summary>
                            {{_target.Accessibility}} static global::MiniDsl.Yaml.YamlKeys Keys({{_target.Parser}}.Start start, Hooks? hooks = null)
                            {
                                var w = {{writer}}.Shape(hooks ?? new Defaults());
                                return w.Keys(start switch
                                {
                        {{string.Join("\n", starts.Select(s => $"            {_target.Parser}.Start.{s} => {Root(s)},"))}}
                                    _ => throw new global::System.ArgumentOutOfRangeException(nameof(start)),
                                });
                            }

                        """);
                }

                // Each production a Ref names gets a method, written once, so one inside itself refers to itself.
                var written = new HashSet<string>(StringComparer.Ordinal);
                while (_pending.Count > 0)
                {
                    var production = _pending.Dequeue();
                    if (written.Add(production))
                    {
                        body.Append($"\n    private static global::System.Text.Json.Nodes.JsonObject {Method(production)}({writer} w) =>\n        {Body(production)};\n");
                    }
                }

                body.Append("}\n");
                var text = new StringBuilder("// <auto-generated/>\n#nullable enable\n\n");
                if (_target.Namespace is null)
                {
                    text.Append(body);
                }
                else
                {
                    text.Append("namespace ").Append(_target.Namespace).Append("\n{\n");
                    foreach (var line in body.ToString().TrimEnd('\n').Split('\n'))
                    {
                        text.Append(line.Length == 0 ? "" : "    " + line).Append('\n');
                    }

                    text.Append("}\n");
                }

                return text.ToString();
            }

            /// <summary>A start's schema: its production's, with its hooks, in place.</summary>
            private string Root(string start) => $"w.Hook(Place.{start}, {Body(start)})";

            /// <summary>A reference to a production, whose method Emit writes.</summary>
            private string Reference(string production)
            {
                _pending.Enqueue(production);
                return $"w.Ref(\"{DefinitionName(production, _target.SnakeCase)}\", Place.{production}, () => {Method(production)}(w))";
            }

            private static string Method(string production) => "Production_" + production;

            /// <summary>The schema of a production's body.</summary>
            private string Body(string production) => Value(Items(_file.Productions[production]), production);

            /// <summary>
            /// The schema of a value: what follows a key, an item of a sequence, or a production's body.
            /// A choice that is a production's body has places for its options.
            /// </summary>
            private string Value(IReadOnlyList<GrammarNode> items, string? production = null)
            {
                if (items.Count == 0)
                {
                    return "w.Null()";
                }

                if (items.Count >= 2 && items[0] is Reference { Name: Indent } && items[items.Count - 1] is Reference { Name: Dedent })
                {
                    // A block that can be empty is still a mapping or a sequence: [] and {} need no null.
                    var inner = items.Skip(1).Take(items.Count - 2).ToList();
                    return Value(inner.Count == 1 && inner[0] is Optional empty ? Items(empty.Item) : inner);
                }

                if (Collection(items) is { } element)
                {
                    return Block(element);
                }

                if (items.Count == 1)
                {
                    switch (items[0])
                    {
                        case Optional o:
                            return $"w.Optional({Value(Items(o.Item))})";
                        case Reference r when IsProduction(r.Name):
                            return _structural.Contains(r.Name)
                                ? Reference(r.Name)
                                : $"w.Hook(Place.{r.Name}, w.Scalar())";
                        case Alternatives a:
                            var options = a.Options.Select((option, i) =>
                            {
                                var place = PlaceOf(production, i, option);
                                var value = Value(Items(option));
                                return place is null ? value : $"w.Includes(Place.{place}) ? w.Hook(Place.{place}, {value}) : null";
                            });
                            return $"w.AnyOf({string.Join(", ", options)})";
                    }
                }

                // Starts with KEY: a production that is one entry, as a mapping's value.
                if (items[0] is Reference { Name: Key })
                {
                    return Block(new Sequence(items.ToImmutableArray()));
                }

                return "w.Scalar()";
            }

            /// <summary>The element of <c>X ( NEWLINE X )*</c>, or null for another shape.</summary>
            private static GrammarNode? Collection(IReadOnlyList<GrammarNode> items) =>
                items.Count == 2 && items[1] is Repeat { Item: Sequence { Items: { Length: >= 2 } repeated } } && repeated[0] is Reference { Name: Newline }
                    ? items[0]
                    : (GrammarNode?)null;

            /// <summary>A mapping, a sequence or either, of the entries <paramref name="element"/> reads.</summary>
            private string Block(GrammarNode element)
            {
                var entries = new List<string>();
                var items = new List<(string Code, string? Owner)>();
                var owners = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (option, place, owner) in Flatten(element, null))
                {
                    if (option.Count >= 1 && option[0] is Reference { Name: Key })
                    {
                        if (owner != null)
                        {
                            owners.Add(owner);
                        }

                        var key = option.Count >= 2 && option[1] is Literal l ? $"\"{l.Text}\"" : "null";
                        var value = Value(option.Skip(2).ToList());
                        entries.Add($"new global::MiniDsl.Yaml.YamlSchemaEntry<Place>({key}, Place.{place}, () => {value})");
                    }
                    else
                    {
                        items.Add(($"w.Includes(Place.{place}) ? w.Hook(Place.{place}, {Value(option)}) : null", owner));
                    }
                }

                // The items a production's choice gives are that production's value, so its hooks see them together.
                var all = new List<string> { $"new global::MiniDsl.Yaml.YamlSchemaEntry<Place>[] {{ {string.Join(", ", entries)} }}" };
                var groups = _groups.Where(g => owners.Contains(g.Production)).ToList();
                if (groups.Count > 0)
                {
                    var written = groups.Select(g => $"new global::MiniDsl.Yaml.YamlKeyGroup({(g.Required ? "true" : "false")}, {string.Join(", ", g.Keys.Select(k => $"\"{k}\""))})");
                    all.Add($"new global::MiniDsl.Yaml.YamlKeyGroup[] {{ {string.Join(", ", written)} }}");
                }

                foreach (var group in items.GroupBy(i => i.Owner))
                {
                    if (group.Key is null)
                    {
                        all.AddRange(group.Select(i => i.Code));
                    }
                    else
                    {
                        all.Add($"w.HookItems(Place.{group.Key}, {string.Join(", ", group.Select(i => i.Code))})");
                    }
                }
                return $"w.Block({string.Join(", ", all)})";
            }

            /// <summary>
            /// The options of an entry, each with its place: a production whose options start with KEY is
            /// read through, so its options are entries of the same mapping.
            /// </summary>
            private IEnumerable<(IReadOnlyList<GrammarNode> Items, string Place, string? Owner)> Flatten(GrammarNode node, string? production, ImmutableHashSet<string>? seen = null)
            {
                seen ??= ImmutableHashSet<string>.Empty;
                if (node is Reference r && IsProduction(r.Name) && !seen.Contains(r.Name))
                {
                    var body = _file.Productions[r.Name];
                    if (body is Alternatives a)
                    {
                        for (var i = 0; i < a.Options.Length; i++)
                        {
                            if (a.Options[i] is Reference inner && IsProduction(inner.Name) && _keyed.Contains(inner.Name))
                            {
                                foreach (var entry in Flatten(inner, null, seen.Add(r.Name)))
                                {
                                    yield return entry;
                                }
                            }
                            else
                            {
                                yield return (Items(a.Options[i]), PlaceOf(r.Name, i, a.Options[i]) ?? r.Name, r.Name);
                            }
                        }
                    }
                    else if (_keyed.Contains(r.Name))
                    {
                        yield return (Items(body), r.Name, null);
                    }
                    else
                    {
                        yield return (new[] { node }, r.Name, null);
                    }

                    yield break;
                }

                yield return (Items(node), production ?? "?", null);
            }

            /// <summary>The place of a production's option: its own, or for a lone reference, the production it names.</summary>
            private string? PlaceOf(string? production, int option, GrammarNode node) =>
                production != null && _optionPlaces.TryGetValue((production, option), out var place)
                    ? place
                    : node is Reference r && IsProduction(r.Name) ? r.Name : null;

            private bool IsProduction(string name) => _file.Productions.ContainsKey(name);

            private static IReadOnlyList<GrammarNode> Items(GrammarNode node) =>
                node is Sequence s ? s.Items : new[] { node };

            /// <summary>The productions that reach a node <paramref name="marks"/> holds, through references.</summary>
            private HashSet<string> Closure(Func<GrammarNode, bool> marks)
            {
                var found = new HashSet<string>(StringComparer.Ordinal);
                var changed = true;
                while (changed)
                {
                    changed = false;
                    foreach (var production in _file.Productions)
                    {
                        if (!found.Contains(production.Key) && Ebnf.Descendants(production.Value).Any(n => marks(n) || n is Reference r && found.Contains(r.Name)))
                        {
                            found.Add(production.Key);
                            changed = true;
                        }
                    }
                }

                return found;
            }

            /// <summary>The productions each of whose options starts with KEY, itself or through a production that does.</summary>
            private HashSet<string> Keyed()
            {
                var found = new HashSet<string>(StringComparer.Ordinal);
                var changed = true;
                while (changed)
                {
                    changed = false;
                    foreach (var production in _file.Productions)
                    {
                        var options = production.Value is Alternatives a ? a.Options : ImmutableArray.Create(production.Value);
                        if (!found.Contains(production.Key) && options.All(o => Items(o)[0] is Reference { Name: Key } || o is Reference r && found.Contains(r.Name)))
                        {
                            found.Add(production.Key);
                            changed = true;
                        }
                    }
                }

                return found;
            }

            private static string Take(HashSet<string> taken, string name)
            {
                var unique = name;
                for (var i = 2; !taken.Add(unique); i++)
                {
                    unique = name + i;
                }

                return unique;
            }

            /// <summary><c>run_report</c> as <c>RunReport</c>: a C# name of a key's words.</summary>
            private static string Pascal(string text)
            {
                var name = new StringBuilder();
                var upper = true;
                foreach (var c in text)
                {
                    if (!char.IsLetterOrDigit(c))
                    {
                        upper = true;
                        continue;
                    }

                    name.Append(upper ? char.ToUpperInvariant(c) : c);
                    upper = false;
                }

                return name.Length == 0 || char.IsDigit(name[0]) ? "Key" + name : name.ToString();
            }
        }
    }
}
