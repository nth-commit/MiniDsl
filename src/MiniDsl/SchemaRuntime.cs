namespace MiniDsl
{
    /// <summary>
    /// What the parser class of a schema gets that is the same for every schema: the errors, and
    /// the reader, which walks the shapes <see cref="Emitter"/> writes. LEXER stands for the
    /// lexer class. The lexer's LexScalar and IsQuoted are the format's, and so is UnknownName:
    /// MiniDsl.Yaml is the only format that reads a schema.
    /// </summary>
    internal static class SchemaRuntime
    {
        public const string Errors = """
            /// <summary>The words for <paramref name="error"/>; null for the default ones.</summary>
            private static partial string? ErrorMessage(SchemaError error);

            /// <summary>What a document has that its schema doesn't allow: the Detail of the problem that reports it.</summary>
            public union SchemaError(UnknownKey, MissingKey, NotOneOf, WrongShape, WrongType, WrongFormat, OutsideLimit, RepeatedItem, ExcludedValue, NoMatch, MissingChoice, ConflictingKey, UndecidedKeys);

            /// <summary>An error of a document, and where in it.</summary>
            public abstract class DocumentError
            {
                /// <summary>
                /// The path of what the error is of, such as <c>steps[1].source</c>, as MiniDsl.Yaml's YamlPaths writes one: a value,
                /// a key its mapping can't have, or the mapping that lacks a key. Empty for the document.
                /// </summary>
                public string Path { get; internal set; } = "";
            }

            /// <summary>An error of one value, or of an item, and which one: what a message calls it.</summary>
            public abstract class ValueError : DocumentError
            {
                /// <summary>The name of the type the schema gives the value; null for one with none, such as a plain integer.</summary>
                public string? Type { get; internal set; }

                /// <summary>The kind of the entry the value is in: of its own key, or for an item of the key its sequence is under. Null outside any key.</summary>
                public Kind? Entry { get; internal set; }

                /// <summary>The key the value is under; null for the document and for an item.</summary>
                public string? Owner { get; internal set; }
            }

            /// <summary>A key its mapping doesn't have.</summary>
            public sealed class UnknownKey : DocumentError
            {
                public UnknownKey(Kind mapping, global::MiniDsl.Yaml.UnknownName facts, global::System.Collections.Generic.IReadOnlyList<string> available)
                {
                    Mapping = mapping;
                    Facts = facts;
                    Available = available;
                }

                /// <summary>The keys its mapping has, without those another key there rules out, as a oneOf does. Facts has them all.</summary>
                public global::System.Collections.Generic.IReadOnlyList<string> Available { get; }

                /// <summary>The mapping's kind.</summary>
                public Kind Mapping { get; }

                /// <summary>The key, the keys its mapping has, the closest of them, and the other places of the document that have the key.</summary>
                public global::MiniDsl.Yaml.UnknownName Facts { get; }
            }

            /// <summary>A key a mapping must have.</summary>
            public sealed class MissingKey : DocumentError
            {
                public MissingKey(Kind mapping, string key, string? owner)
                {
                    Mapping = mapping;
                    Key = key;
                    Owner = owner;
                }

                /// <summary>The mapping's kind.</summary>
                public Kind Mapping { get; }

                /// <summary>The key that is missing.</summary>
                public string Key { get; }

                /// <summary>The key the mapping is under; null for the document or an item.</summary>
                public string? Owner { get; }
            }

            /// <summary>A scalar that isn't one of its enum's values.</summary>
            public sealed class NotOneOf : ValueError
            {
                public NotOneOf(global::MiniDsl.Yaml.UnknownName facts) => Facts = facts;

                /// <summary>The scalar's text, the enum's values, and the closest of them.</summary>
                public global::MiniDsl.Yaml.UnknownName Facts { get; }
            }

            /// <summary>One YAML shape where another goes, such as a scalar for a mapping.</summary>
            public sealed class WrongShape : ValueError
            {
                public WrongShape(string expected, string found)
                {
                    Expected = expected;
                    Found = found;
                }

                /// <summary>What goes there, in words.</summary>
                public string Expected { get; }

                /// <summary>What the text has, in words.</summary>
                public string Found { get; }
            }

            /// <summary>A scalar of another type than its schema's, such as text for an integer.</summary>
            public sealed class WrongType : ValueError
            {
                public WrongType(global::System.Collections.Generic.IReadOnlyList<string> types, string text, bool isQuoted)
                {
                    Types = types;
                    Text = text;
                    IsQuoted = isQuoted;
                }

                /// <summary>The types it can be, as JSON Schema names them: string, number, integer, boolean and null.</summary>
                public global::System.Collections.Generic.IReadOnlyList<string> Types { get; }

                /// <summary>The scalar's text.</summary>
                public string Text { get; }

                /// <summary>Whether it is text only because the YAML writes it in quotes or as a block.</summary>
                public bool IsQuoted { get; }
            }

            /// <summary>Text that isn't in its format, such as a date.</summary>
            public sealed class WrongFormat : ValueError
            {
                public WrongFormat(string format, string text)
                {
                    Format = format;
                    Text = text;
                }

                /// <summary>The format, as JSON Schema names it: date, time or date-time.</summary>
                public string Format { get; }

                /// <summary>The scalar's text.</summary>
                public string Text { get; }
            }

            /// <summary>A number, or a count of characters, items or keys, outside a limit of its schema.</summary>
            public sealed class OutsideLimit : ValueError
            {
                public OutsideLimit(string keyword, decimal limit, string found)
                {
                    Keyword = keyword;
                    Limit = limit;
                    Found = found;
                }

                /// <summary>The schema's keyword, such as minimum or maxItems.</summary>
                public string Keyword { get; }

                /// <summary>The keyword's number.</summary>
                public decimal Limit { get; }

                /// <summary>The scalar's text, or how many items or keys there are.</summary>
                public string Found { get; }
            }

            /// <summary>An item equal to one before it, where the schema has uniqueItems.</summary>
            public sealed class RepeatedItem : ValueError
            {
                public RepeatedItem(string? text) => Text = text;

                /// <summary>The item's text; null when it is a mapping or a sequence.</summary>
                public string? Text { get; }
            }

            /// <summary>A scalar that doesn't match its pattern.</summary>
            public sealed class NoMatch : ValueError
            {
                public NoMatch(string text, string pattern)
                {
                    Text = text;
                    Pattern = pattern;
                }

                /// <summary>The scalar's text.</summary>
                public string Text { get; }

                /// <summary>The pattern.</summary>
                public string Pattern { get; }
            }

            /// <summary>A scalar its schema leaves out with not.</summary>
            public sealed class ExcludedValue : ValueError
            {
                public ExcludedValue(string text, string? pattern)
                {
                    Text = text;
                    Pattern = pattern;
                }

                /// <summary>The scalar's text.</summary>
                public string Text { get; }

                /// <summary>The pattern it matches and mustn't; null when it is one of the values left out.</summary>
                public string? Pattern { get; }
            }

            /// <summary>A mapping with none of the sets of keys it must have one of.</summary>
            public sealed class MissingChoice : DocumentError
            {
                public MissingChoice(Kind mapping, global::System.Collections.Generic.IReadOnlyList<global::System.Collections.Generic.IReadOnlyList<string>> choices, string? owner)
                {
                    Mapping = mapping;
                    Choices = choices;
                    Owner = owner;
                }

                /// <summary>The mapping's kind.</summary>
                public Kind Mapping { get; }

                /// <summary>The sets: the keys of one of them must all be there.</summary>
                public global::System.Collections.Generic.IReadOnlyList<global::System.Collections.Generic.IReadOnlyList<string>> Choices { get; }

                /// <summary>The key the mapping is under; null for the document and for an item.</summary>
                public string? Owner { get; }
            }

            /// <summary>A key that can't be beside another: one of another branch of an anyOf than the mapping's keys chose, or of a second branch of a oneOf.</summary>
            public sealed class ConflictingKey : DocumentError
            {
                public ConflictingKey(Kind mapping, string key, string with)
                {
                    Mapping = mapping;
                    Key = key;
                    With = with;
                }

                /// <summary>The kind of the mapping they chose.</summary>
                public Kind Mapping { get; }

                /// <summary>The key.</summary>
                public string Key { get; }

                /// <summary>A key the mapping has that rules it out.</summary>
                public string With { get; }
            }

            /// <summary>A mapping whose keys fit two or more branches of an anyOf as well as each other.</summary>
            public sealed class UndecidedKeys : DocumentError
            {
                public UndecidedKeys(global::System.Collections.Generic.IReadOnlyList<string> expected, global::System.Collections.Generic.IReadOnlyList<string> found, bool fits)
                {
                    Expected = expected;
                    Found = found;
                    Fits = fits;
                }

                /// <summary>Keys that would each choose one.</summary>
                public global::System.Collections.Generic.IReadOnlyList<string> Expected { get; }

                /// <summary>The keys the mapping has.</summary>
                public global::System.Collections.Generic.IReadOnlyList<string> Found { get; }

                /// <summary>Whether the keys it has are among those branches' own.</summary>
                public bool Fits { get; }
            }
            """;

        public const string Reader = """
            /// <summary>
            /// Reads the YAML's tokens by the schema into the one tree, with the node Parser gives for each
            /// scalar with a grammar. What doesn't fit is an Error node and a problem, and reading goes on after it.
            /// </summary>
            private sealed partial class SchemaReader
            {
                /// <summary>What the schema says a value is.</summary>
                private abstract class Shape
                {
                    /// <summary>The shape, or the one it refers to.</summary>
                    public virtual Shape Resolved => this;

                    /// <summary>The name of its type; null for one with none.</summary>
                    public virtual string? Name => null;

                    /// <summary>How many items or keys it can have, and whether an item can repeat.</summary>
                    public Limit[] Limits { get; set; } = global::System.Array.Empty<Limit>();
                }

                /// <summary>A keyword of the schema that limits a value, and its number.</summary>
                private sealed class Limit
                {
                    public Limit(string keyword, decimal value)
                    {
                        Keyword = keyword;
                        Value = value;
                    }

                    public string Keyword { get; }

                    public decimal Value { get; }
                }

                /// <summary>An object with properties, and no others: a node with a node for each key.</summary>
                private sealed class Mapping : Shape
                {
                    public Mapping(Kind kind, params Property[] properties)
                    {
                        Kind = kind;
                        Properties = properties;
                    }

                    public Kind Kind { get; }

                    public override string? Name => Kind.ToString();

                    public global::System.Collections.Generic.IReadOnlyList<Property> Properties { get; }

                    /// <summary>The sets of keys it must have one of.</summary>
                    public KeyChoice[] Choices { get; set; } = global::System.Array.Empty<KeyChoice>();

                    public bool Has(string key) => Properties.Any(p => p.Key == key);

                    /// <summary>Whether <paramref name="key"/> can be beside the keys that are there.</summary>
                    public bool Takes(string key, global::System.Collections.Generic.IEnumerable<string> present)
                    {
                        var keys = present.Append(key).ToList();
                        return !Choices.Any(c => c.One && c.Sets.Count(set => set.All(keys.Contains)) > 1);
                    }
                }

                /// <summary>An anyOf or a oneOf of an object's keys: it must have all of one set, and with oneOf of only one.</summary>
                private sealed class KeyChoice
                {
                    public KeyChoice(bool one, params string[][] sets)
                    {
                        One = one;
                        Sets = sets;
                    }

                    public bool One { get; }

                    public string[][] Sets { get; }
                }

                private sealed class Property
                {
                    public Property(string key, Kind kind, Shape value, bool required = false)
                    {
                        Key = key;
                        Kind = kind;
                        Value = value;
                        Required = required;
                    }

                    public string Key { get; }

                    public Kind Kind { get; }

                    public Shape Value { get; }

                    public bool Required { get; }
                }

                /// <summary>An object with additionalProperties: a node for each entry.</summary>
                private sealed class Names : Shape
                {
                    public Names(Kind entry, string? terminal, Shape value, Kind? node = null)
                    {
                        Entry = entry;
                        Terminal = terminal;
                        Value = value;
                        Node = node;
                    }

                    public Kind Entry { get; }

                    /// <summary>The terminal of the grammar each key is; null for any key.</summary>
                    public string? Terminal { get; }

                    public Shape Value { get; }

                    /// <summary>The kind of its own node, where it is an item or a branch; null for none.</summary>
                    public Kind? Node { get; }

                    public override string? Name => Node?.ToString();
                }

                private sealed class Items : Shape
                {
                    public Items(Shape item, Kind? node = null)
                    {
                        Item = item;
                        Node = node;
                    }

                    public Shape Item { get; }

                    /// <summary>The kind of its own node, where it is an item or a branch; null for none.</summary>
                    public Kind? Node { get; }

                    public override string? Name => Node?.ToString();
                }

                /// <summary>What a scalar can be: its types, and what limits a value of each.</summary>
                private sealed class Option
                {
                    public Option(string[] types) => Types = types;

                    public string[] Types { get; }

                    public Limit[] Limits { get; set; } = global::System.Array.Empty<Limit>();

                    /// <summary>The pattern as the schema writes it, and as .NET reads it.</summary>
                    public string? Pattern { get; set; }

                    public string? Regex { get; set; }

                    public string? Format { get; set; }

                    /// <summary>The values not leaves out, and the type of each.</summary>
                    public (string Text, string Type)[] Not { get; set; } = global::System.Array.Empty<(string, string)>();

                    /// <summary>The pattern not leaves out, as the schema writes it, and as .NET reads it.</summary>
                    public string? NotPattern { get; set; }

                    public string? NotRegex { get; set; }

                    public bool Has(string type) => Types.Contains(type) || (type == "integer" && Types.Contains("number"));

                    /// <summary>Whether <paramref name="text"/>, of <paramref name="type"/>, is within the limits of its type, and what is wrong with it.</summary>
                    public bool Allows(string type, string text, out SchemaError error)
                    {
                        var number = type is "integer" or "number" ? Number.Of(text) : null;
                        var length = type == "string" ? text.Count(c => !char.IsLowSurrogate(c)) : 0;
                        foreach (var limit in Limits)
                        {
                            var fits = limit.Keyword switch
                            {
                                "minimum" => number is null || number.CompareTo(limit.Value) >= 0,
                                "maximum" => number is null || number.CompareTo(limit.Value) <= 0,
                                "exclusiveMinimum" => number is null || number.CompareTo(limit.Value) > 0,
                                "exclusiveMaximum" => number is null || number.CompareTo(limit.Value) < 0,
                                "multipleOf" => number is null || number.IsMultipleOf(limit.Value),
                                "minLength" => type != "string" || length >= limit.Value,
                                "maxLength" => type != "string" || length <= limit.Value,
                                _ => true,
                            };
                            if (!fits)
                            {
                                error = new OutsideLimit(limit.Keyword, limit.Value, text);
                                return false;
                            }
                        }

                        if (type == "string" && Regex is not null && !global::System.Text.RegularExpressions.Regex.IsMatch(text, Regex, global::System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                        {
                            error = new NoMatch(text, Pattern!);
                            return false;
                        }

                        if (type == "string" && Format is not null && !IsFormat(Format, text))
                        {
                            error = new WrongFormat(Format, text);
                            return false;
                        }

                        if (Not.Any(n => IsSame(n.Text, n.Type, text, type)))
                        {
                            error = new ExcludedValue(text, null);
                            return false;
                        }

                        if (type == "string" && NotRegex is not null && global::System.Text.RegularExpressions.Regex.IsMatch(text, NotRegex, global::System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                        {
                            error = new ExcludedValue(text, NotPattern);
                            return false;
                        }

                        error = default;
                        return true;
                    }

                    /// <summary>Whether two scalars are equal in JSON, where 1 and 1.0 are.</summary>
                    private static bool IsSame(string a, string aType, string b, string bType) => (aType, bType) switch
                    {
                        ("integer" or "number", "integer" or "number") => Number.Of(a)?.ToString() == Number.Of(b)?.ToString(),
                        ("boolean", "boolean") => string.Equals(a, b, global::System.StringComparison.OrdinalIgnoreCase),
                        _ => aType == bType && a == b,
                    };

                    /// <summary>Whether <paramref name="text"/> is a date, a time or both, as RFC 3339 writes them.</summary>
                    private static bool IsFormat(string format, string text)
                    {
                        var match = global::System.Text.RegularExpressions.Regex.Match(
                            text,
                            format switch
                            {
                                "date" => Date + "\\z",
                                "time" => "^" + Time + "\\z",
                                _ => Date + "[Tt]" + Time + "\\z",
                            },
                            global::System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                        int Part(string name) => match.Groups[name].Success ? int.Parse(match.Groups[name].Value, global::System.Globalization.CultureInfo.InvariantCulture) : 0;
                        if (!match.Success || (format != "time" && !(Part("y") > 0 && Part("m") is >= 1 and <= 12 && Part("d") >= 1 && Part("d") <= global::System.DateTime.DaysInMonth(Part("y"), Part("m")))))
                        {
                            return false;
                        }

                        if (Part("h") > 23 || Part("min") > 59 || Part("s") > 60 || Part("oh") > 23 || Part("om") > 59)
                        {
                            return false;
                        }

                        // A leap second is the last of a day in UTC.
                        var offset = (Part("oh") * 60 + Part("om")) * (match.Groups["sign"].Value == "-" ? -1 : 1);
                        return Part("s") < 60 || ((Part("h") * 60 + Part("min") - offset) % 1440 + 1440) % 1440 == 1439;
                    }

                    private const string Date = "^(?<y>[0-9]{4})-(?<m>[0-9]{2})-(?<d>[0-9]{2})";
                    private const string Time = "(?<h>[0-9]{2}):(?<min>[0-9]{2}):(?<s>[0-9]{2})(\\.[0-9]+)?([Zz]|(?<sign>[-+])(?<oh>[0-9]{2}):(?<om>[0-9]{2}))";
                }

                /// <summary>A number of YAML, exact when a decimal holds it.</summary>
                private sealed class Number
                {
                    private readonly decimal? _exact;
                    private readonly double _close;

                    private Number(decimal? exact, double close)
                    {
                        _exact = exact;
                        _close = close;
                    }

                    public bool IsWhole => _exact is { } exact ? exact == decimal.Truncate(exact) : _close == global::System.Math.Floor(_close);

                    /// <summary>The number <paramref name="text"/> is in YAML's core schema; null for other text, and for .inf and .nan, which JSON doesn't have.</summary>
                    public static Number? Of(string text)
                    {
                        var culture = global::System.Globalization.CultureInfo.InvariantCulture;
                        if (Is(text, "^0(x[0-9a-fA-F]+|o[0-7]+)\\z"))
                        {
                            var digits = text.Substring(2).Select(c => global::System.Convert.ToInt32(c.ToString(), 16)).ToList();
                            var radix = text[1] == 'x' ? 16 : 8;
                            var close = digits.Aggregate(0d, (value, digit) => value * radix + digit);
                            return new Number(close < 1e28 ? digits.Aggregate(0m, (value, digit) => value * radix + digit) : null, close);
                        }

                        if (!Is(text, "^[-+]?(\\.[0-9]+|[0-9]+(\\.[0-9]*)?)([eE][-+]?[0-9]+)?\\z"))
                        {
                            return null;
                        }

                        var style = global::System.Globalization.NumberStyles.Float;
                        _ = double.TryParse(text, style, culture, out var near);
                        // A decimal rounds a number too small for it to 0.
                        return new Number(decimal.TryParse(text, style, culture, out var exact) && (exact != 0 || !Is(text, "^[-+]?[0.]*[1-9]")) ? exact : null, near);
                    }

                    public int CompareTo(decimal limit) => _exact is { } exact ? exact.CompareTo(limit) : _close.CompareTo((double)limit);

                    public bool IsMultipleOf(decimal unit)
                    {
                        if (_exact is { } exact)
                        {
                            return exact % unit == 0;
                        }

                        return _close % (double)unit == 0;
                    }

                    /// <summary>The same text for equal numbers, however they are written.</summary>
                    public override string ToString() => _exact is { } exact
                        ? (exact / 1.0000000000000000000000000000m).ToString(global::System.Globalization.CultureInfo.InvariantCulture)
                        : _close.ToString("R", global::System.Globalization.CultureInfo.InvariantCulture);

                    private static bool Is(string text, string pattern) =>
                        global::System.Text.RegularExpressions.Regex.IsMatch(text, pattern, global::System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                }

                /// <summary>A scalar with no grammar: text, a number, true or false, or one of an enum's values.</summary>
                private sealed class Scalar : Shape
                {
                    private static readonly Option[] Text = { new Option(new[] { "string" }) };

                    /// <param name="types">The type of each of <paramref name="values"/>; null when all are strings.</param>
                    public Scalar(string terminal = "Scalar", string[]? values = null, string[]? types = null, Option[]? options = null)
                    {
                        Terminal = terminal;
                        Values = values;
                        Types = types;
                        Options = options ?? Text;
                    }

                    /// <summary>What its leaf is read as: the name of its type, or Scalar for one with none.</summary>
                    public string Terminal { get; }

                    public override string? Name => Terminal == "Scalar" ? null : Terminal;

                    public string[]? Values { get; }

                    private string[]? Types { get; }

                    public Option[] Options { get; }

                    /// <summary>What a completion offers.</summary>
                    public global::System.Collections.Generic.IEnumerable<string> Completions =>
                        Values ?? (Options.Any(o => o.Has("boolean")) && !Options.Any(o => o.Has("string")) ? new[] { "true", "false" } : global::System.Array.Empty<string>());

                    /// <summary>
                    /// Whether <paramref name="text"/> is one, and what is wrong with it. Text without quotes is of the type
                    /// YAML gives it, or a string where only a string goes: <c>name: 123</c> needs no quotes.
                    /// </summary>
                    /// <param name="quoted">Whether the YAML says it is a string, by its quotes or by being a block.</param>
                    public bool Fits(string text, bool quoted, out SchemaError error)
                    {
                        if (Values is not null)
                        {
                            var at = text.Length == 0 && !quoted ? -1 : global::System.Array.IndexOf(Values, text);
                            if (at >= 0 && quoted && Types is not null && Types[at] != "string")
                            {
                                error = new WrongType(new[] { Types[at] }, text, true);
                                return false;
                            }

                            error = at >= 0 ? default : new NotOneOf(global::MiniDsl.Yaml.UnknownName.Of(text, Values));
                            return at >= 0;
                        }

                        var type = quoted ? "string" : TypeOf(text);
                        var fitting = Options.Where(o => o.Has(type)).ToList();
                        if (fitting.Count == 0 && text.Length > 0)
                        {
                            type = "string";
                            fitting = Options.Where(o => o.Has(type)).ToList();
                        }

                        error = default;
                        if (fitting.Count == 0)
                        {
                            error = new WrongType(Options.SelectMany(o => o.Types).Distinct().ToArray(), text, quoted && Options.Any(o => o.Has(TypeOf(text))));
                            return false;
                        }

                        SchemaError? first = null;
                        foreach (var option in fitting)
                        {
                            if (option.Allows(type, text, out var wrong))
                            {
                                return true;
                            }

                            first ??= wrong;
                        }

                        error = first!.Value;
                        return false;
                    }

                    /// <summary>Whether plain <paramref name="text"/> that is null in YAML is a value here: null itself, or text that only looks like it, as in <c>name: null</c>.</summary>
                    public bool ReadsNull(string text) => Fits(text, false, out _) || (text.Length > 0 && Values is null && Options.Any(o => o.Has("string")));

                    /// <summary>The type of plain <paramref name="text"/> in YAML's core schema.</summary>
                    public static string TypeOf(string text) => text switch
                    {
                        "" or "~" or "null" or "Null" or "NULL" => "null",
                        "true" or "True" or "TRUE" or "false" or "False" or "FALSE" => "boolean",
                        _ => Number.Of(text) is { } number ? number.IsWhole ? "integer" : "number" : "string",
                    };
                }

                /// <summary>A scalar the generated Parser reads as a production.</summary>
                private sealed class Grammar : Shape
                {
                    public Grammar(Kind start, string words)
                    {
                        Start = start;
                        Words = words;
                    }

                    public Kind Start { get; }

                    public override string? Name => Start.ToString();

                    /// <summary>What it is, in an error.</summary>
                    public string Words { get; }
                }

                /// <summary>A scalar that is one terminal of the grammar.</summary>
                private sealed class Single : Shape
                {
                    public Single(string terminal) => Terminal = terminal;

                    public override string? Name => Terminal;

                    public string Terminal { get; }
                }

                /// <summary>An anyOf: the value is one of its branches, which can be anyOfs too.</summary>
                private sealed class Choice : Shape
                {
                    public Choice(string name, params Shape[] branches)
                    {
                        Name = name;
                        Branches = branches;
                    }

                    public override string? Name { get; }

                    public Shape[] Branches { get; }

                    /// <summary>The branches, with those of a branch that is an anyOf in its place.</summary>
                    public global::System.Collections.Generic.IEnumerable<Shape> Flat => Branches.SelectMany(b => b.Resolved is Choice inner ? inner.Flat : new[] { b.Resolved });
                }

                /// <summary>A shape by its field, which can hold this one.</summary>
                private sealed class Reference : Shape
                {
                    private readonly global::System.Func<Shape> _to;

                    public Reference(global::System.Func<Shape> to) => _to = to;

                    public override Shape Resolved => _to().Resolved;
                }

                /// <summary>Where each key of a document is allowed, for an unknown one's error: made when the document first has one.</summary>
                private static class Index
                {
                    private static readonly global::System.Collections.Concurrent.ConcurrentDictionary<Kind, global::MiniDsl.Yaml.YamlKeys> Made = new global::System.Collections.Concurrent.ConcurrentDictionary<Kind, global::MiniDsl.Yaml.YamlKeys>();

                    public static global::MiniDsl.Yaml.YamlKeys Of(Mapping root) => Made.GetOrAdd(root.Kind, _ =>
                    {
                        var definitions = new global::System.Text.Json.Nodes.JsonObject();
                        var schema = Write(root, definitions, new global::System.Collections.Generic.Dictionary<Shape, string>());
                        schema["$defs"] = definitions;
                        return global::MiniDsl.Yaml.YamlKeys.Of(schema);
                    });

                    /// <summary>The keys of <paramref name="shape"/> as a JSON Schema. A shape that holds others is a definition, as it can hold itself.</summary>
                    private static global::System.Text.Json.Nodes.JsonObject Write(Shape shape, global::System.Text.Json.Nodes.JsonObject definitions, global::System.Collections.Generic.Dictionary<Shape, string> names)
                    {
                        var resolved = shape.Resolved;
                        if (resolved is not (Mapping or Names or Items or Choice))
                        {
                            return new global::System.Text.Json.Nodes.JsonObject();
                        }

                        if (!names.TryGetValue(resolved, out var name))
                        {
                            names[resolved] = name = "d" + names.Count.ToString(global::System.Globalization.CultureInfo.InvariantCulture);
                            var written = new global::System.Text.Json.Nodes.JsonObject();
                            switch (resolved)
                            {
                                case Mapping mapping:
                                    var properties = new global::System.Text.Json.Nodes.JsonObject();
                                    foreach (var property in mapping.Properties)
                                    {
                                        properties[property.Key] = Write(property.Value, definitions, names);
                                    }

                                    written["properties"] = properties;
                                    var groups = mapping.Choices.Where(c => c.One && c.Sets.All(set => set.Length == 1))
                                        .Select(c => new global::System.Text.Json.Nodes.JsonObject { ["oneOf"] = All(c.Sets.Select(set => new global::System.Text.Json.Nodes.JsonObject { ["required"] = new global::System.Text.Json.Nodes.JsonArray(set[0]) })) });
                                    written["allOf"] = All(groups);
                                    break;
                                case Names entries:
                                    written["additionalProperties"] = Write(entries.Value, definitions, names);
                                    break;
                                case Items items:
                                    written["items"] = Write(items.Item, definitions, names);
                                    break;
                                case Choice choice:
                                    written["anyOf"] = All(choice.Branches.Select(b => Write(b, definitions, names)));
                                    break;
                            }

                            definitions[name] = written;
                        }

                        return new global::System.Text.Json.Nodes.JsonObject { ["$ref"] = "#/$defs/" + name };
                    }

                    private static global::System.Text.Json.Nodes.JsonArray All(global::System.Collections.Generic.IEnumerable<global::System.Text.Json.Nodes.JsonObject> schemas) =>
                        new global::System.Text.Json.Nodes.JsonArray(schemas.ToArray<global::System.Text.Json.Nodes.JsonNode?>());
                }

                private readonly string _text;
                private readonly LEXER.Problems _problems;

                /// <summary>The document the text is read as.</summary>
                private readonly Mapping _root;

                private readonly global::System.Collections.Generic.IReadOnlyList<LEXER.Token> _tokens;
                private readonly global::System.Collections.Generic.List<Diagnostic> _diagnostics = new global::System.Collections.Generic.List<Diagnostic>();
                private int _pos;

                /// <summary>Whether the lexer gave up: nothing after it is known, so nothing is missing or misshapen.</summary>
                private bool _unreadable;

                private int _watch = -1;
                private global::System.Collections.Generic.IReadOnlyList<string> _expected = global::System.Array.Empty<string>();

                public SchemaReader(string text, LEXER.Problems problems, Kind root)
                {
                    _root = Shapes.RootOf(root);
                    _text = text;
                    _problems = problems;
                    _tokens = LEXER.Lex(text, problems);
                    // Known from the start, so a mapping before the place it gave up at isn't misshapen for being cut short.
                    _unreadable = _tokens.Any(t => t.Kind == LEXER.TokenKind.Error);
                }

                public static global::System.Collections.Generic.IReadOnlyList<string> ExpectedAt(string text, int offset, Kind root)
                {
                    var reader = new SchemaReader(text, new LEXER.Problems(), root);
                    for (var i = 0; i < reader._tokens.Count && reader._watch < 0; i++)
                    {
                        if (reader._tokens[i].Kind == LEXER.TokenKind.Scalar && EndOf(text, reader._tokens[i]) >= offset)
                        {
                            reader._watch = i;
                        }
                    }

                    reader._offset = offset;
                    reader.Run();
                    return reader._expected;
                }

                /// <summary>Where <paramref name="scalar"/> ends, with the spaces after a key whose value isn't there yet.</summary>
                private static int EndOf(string text, LEXER.Token scalar)
                {
                    var end = scalar.Extent.End;
                    while (scalar.Extent.Length == 0 && end < text.Length && text[end] == ' ')
                    {
                        end++;
                    }

                    return end;
                }

                private int _offset;

                /// <summary>The kind of the entry being read; null outside any.</summary>
                private Kind? _entry;

                /// <summary>The path of the value being read.</summary>
                private string _path = "";

                /// <summary>Whether a property with no value is one the text leaves out: not so when the lexer's attribute says StrictEmptyValues.</summary>
                private static bool EmptyIsAbsent => EMPTY_IS_ABSENT;

                /// <summary>The KEY tokens of the properties read as left out.</summary>
                private readonly global::System.Collections.Generic.HashSet<int> _absent = new global::System.Collections.Generic.HashSet<int>();

                private string Under(string key) => _path.Length == 0 ? key : _path + "." + key;

                public Result Run()
                {
                    var children = new global::System.Collections.Generic.List<Element>();
                    // The document's own brackets have no tokens.
                    if (At(LEXER.TokenKind.EndOfFile) && global::System.Text.RegularExpressions.Regex.Match(_text, "^(?>\\s|\uFEFF|#[^\\n]*|---)*(?<open>\\[)") is { Success: true } list)
                    {
                        Semantic(new LEXER.Span(list.Groups["open"].Index, 1), new WrongShape(Words(_root), "a sequence"), _root);
                    }
                    else if (At(LEXER.TokenKind.KEY) || At(LEXER.TokenKind.EndOfFile))
                    {
                        // A text with nothing in it is a mapping with no keys, which can lack some.
                        Entries(_root, children, null, global::System.Array.Empty<Mapping>());
                    }
                    else
                    {
                        Misshapen(_root, children, null);
                    }

                    // What is left is where the lexer gave up.
                    if (!At(LEXER.TokenKind.EndOfFile))
                    {
                        var from = _pos;
                        _pos = _tokens.Count - 1;
                        children.Add(Make(Kind.Error, Leaves(from), from));
                    }

                    return new Result(Make(_root.Kind, children, 0), _diagnostics.OrderBy(d => d.Span.Start).ToList());
                }

                private bool At(LEXER.TokenKind kind) => _tokens[_pos].Kind == kind;

                private bool AtMapping => At(LEXER.TokenKind.Indent) && (_tokens[_pos + 1].Kind == LEXER.TokenKind.KEY || EndsEmpty(_pos + 1, '}'));

                private bool AtSequence => At(LEXER.TokenKind.Indent) && !AtMapping;

                /// <summary>Whether the token at <paramref name="at"/> ends an empty block written with <paramref name="bracket"/>: only {} and [] are empty, and their tokens are the same.</summary>
                private bool EndsEmpty(int at, char bracket) => _tokens[at] is { Kind: LEXER.TokenKind.Dedent } end && end.Span.Start > 0 && _text[end.Span.Start - 1] == bracket;

                /// <summary>Whether the current token is a value the text leaves out, as after "type:".</summary>
                private bool IsEmpty => _tokens[_pos] is { Kind: LEXER.TokenKind.Scalar, Text: "" } scalar && !LEXER.IsQuoted(_text, scalar);

                /// <summary>Whether <paramref name="scalar"/> is a string whatever its text: it is in quotes, or a block.</summary>
                private bool IsString(LEXER.Token scalar) => scalar.Extent.Length > 0 && _text[scalar.Extent.Start] is '"' or '\'' or '|' or '>';

                /// <summary>
                /// Whether the property whose key is the token at <paramref name="key"/> has no value, so it is as if the text left
                /// it out. One that can be null has null, and one that is in none of <paramref name="mappings"/> is an unknown key.
                /// Completions read what the text has, as the value is still to come.
                /// </summary>
                private bool IsAbsent(int key, global::System.Collections.Generic.IEnumerable<Mapping> mappings)
                {
                    var value = _tokens[key + 1];
                    if (!EmptyIsAbsent || _watch >= 0 || value.Kind != LEXER.TokenKind.Scalar || IsString(value) || LEXER.IsQuoted(_text, value) || Scalar.TypeOf(value.Text) != "null")
                    {
                        return false;
                    }

                    var properties = mappings.SelectMany(m => m.Properties).Where(p => p.Key == _tokens[key].Text).ToList();
                    return properties.Count > 0 && !properties.Any(p => ReadsNull(p.Value.Resolved, value.Text));
                }

                /// <summary>Whether <paramref name="text"/>, which is null in YAML, is a value of <paramref name="shape"/>. A grammar reads any text, but not a value that isn't there.</summary>
                private static bool ReadsNull(Shape shape, string text) => shape switch
                {
                    Choice choice => choice.Flat.Any(branch => ReadsNull(branch, text)),
                    Scalar scalar => scalar.ReadsNull(text),
                    Grammar or Single => text.Length > 0,
                    _ => false,
                };

                private bool Fits(Scalar shape, LEXER.Token scalar) => shape.Fits(scalar.Text, IsString(scalar), out _);

                private void Take(global::System.Collections.Generic.List<Element> into, string terminal) => into.Add(new Leaf(_tokens[_pos++], terminal));

                /// <summary>Reads the value at the current token as <paramref name="shape"/>.</summary>
                /// <param name="owner">The key the value is under; null for an item.</param>
                private void Value(Shape shape, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner)
                {
                    switch (shape.Resolved)
                    {
                        case Choice choice:
                            Choose(choice, into, owner);
                            break;
                        case Mapping mapping when AtMapping:
                            ReadMapping(mapping, into, owner, global::System.Array.Empty<Mapping>());
                            break;
                        case Names names when AtMapping:
                            Listed(names.Node, into, children => Entries(names, children, owner));
                            break;
                        case Items items when AtSequence:
                            Listed(items.Node, into, children => Each(items, children, owner));
                            break;
                        case Scalar scalar when At(LEXER.TokenKind.Scalar) && (!IsEmpty || Fits(scalar, _tokens[_pos])):
                            ReadScalar(scalar, into, owner);
                            break;
                        case Grammar grammar when At(LEXER.TokenKind.Scalar):
                            ReadGrammar(grammar, into);
                            break;
                        case Single single when At(LEXER.TokenKind.Scalar) && !IsEmpty:
                            ReadSingle(single.Terminal, into);
                            break;
                        default:
                            Misshapen(shape, into, owner);
                            break;
                    }
                }

                /// <summary>A block of entries or items, in a node of its own when it has a kind.</summary>
                private void Listed(Kind? node, global::System.Collections.Generic.List<Element> into, global::System.Action<global::System.Collections.Generic.List<Element>> read)
                {
                    var from = _pos;
                    var children = node is null ? into : new global::System.Collections.Generic.List<Element>();
                    Block(children, () => read(children));
                    if (node is { } kind)
                    {
                        into.Add(Make(kind, children, from));
                    }
                }

                /// <param name="others">The other mappings the value could have been.</param>
                private void ReadMapping(Mapping mapping, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner, global::System.Collections.Generic.IReadOnlyList<Mapping> others)
                {
                    var from = _pos;
                    var children = new global::System.Collections.Generic.List<Element>();
                    Block(children, () => Entries(mapping, children, owner, others));
                    into.Add(Make(mapping.Kind, children, from));
                }

                /// <summary>
                /// Reads the value as the branch it fits: by whether it is a scalar, a mapping or a sequence, then a
                /// scalar by its text, and a mapping by its keys. What it reads is the branch's own node or leaf.
                /// </summary>
                private void Choose(Choice choice, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner)
                {
                    var branches = choice.Flat.ToList();
                    if (At(LEXER.TokenKind.Scalar))
                    {
                        // The only scalar branch is what the text was meant as, so its own error says what is wrong.
                        var empty = IsEmpty;
                        var scalars = branches.Where(b => b is Scalar || (b is Grammar or Single && !empty)).ToList();
                        if ((scalars.Count == 1 && !empty ? scalars[0] : scalars.FirstOrDefault(b => b is not Scalar scalar || Fits(scalar, _tokens[_pos]))) is { } fits)
                        {
                            Value(fits, into, owner);
                            return;
                        }
                    }
                    else if (AtSequence && branches.OfType<Items>().FirstOrDefault() is { } items)
                    {
                        Value(items, into, owner);
                        return;
                    }
                    else if (AtMapping && branches.OfType<Mapping>().ToList() is { Count: > 0 } mappings)
                    {
                        ChooseMapping(mappings, into, owner);
                        return;
                    }
                    else if (AtMapping && branches.OfType<Names>().FirstOrDefault() is { } names)
                    {
                        Value(names, into, owner);
                        return;
                    }

                    Misshapen(choice, into, owner);
                }

                /// <summary>
                /// Reads a mapping as the one of <paramref name="mappings"/> its keys fit. Where they fit none, that is
                /// the one with the most of its keys, then the most of keys close to its own, then the fewest missing. A tie
                /// with keys missing is no choice: an error says which keys would make one.
                /// </summary>
                private void ChooseMapping(global::System.Collections.Generic.IReadOnlyList<Mapping> mappings, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner)
                {
                    var keys = Keys().Where(k => !IsAbsent(k, mappings)).ToList();
                    var watched = keys.Any(k => k == _watch);
                    var texts = keys.Where(k => k != _watch).Select(k => _tokens[k].Text).ToList();
                    var completions = mappings.Where(m => texts.All(m.Has))
                        .SelectMany(m => m.Properties.Where(p => m.Takes(p.Key, texts))).Select(p => p.Key).Where(k => !texts.Contains(k)).Distinct().Select(Quoted).ToArray();

                    texts = keys.Select(k => _tokens[k].Text).ToList();
                    var strange = texts.Where(t => !mappings.Any(m => m.Has(t))).ToList();
                    var scored = mappings.Select(m =>
                    {
                        var close = strange.Select(t => global::MiniDsl.Yaml.UnknownName.Of(t, m.Properties.Select(p => p.Key).Where(k => !texts.Contains(k)).ToArray()).Closest).OfType<string>().ToList();
                        var missing = m.Properties.Where(p => p.Required && !texts.Contains(p.Key) && !close.Contains(p.Key)).Select(p => p.Key).ToList();
                        return (Mapping: m, Known: texts.Count(m.Has), Close: close.Count, Missing: missing);
                    }).OrderByDescending(s => s.Known).ThenByDescending(s => s.Close).ThenBy(s => s.Missing.Count).ToList();
                    var best = scored[0];
                    var tied = best.Known + best.Close == 0 && (keys.Count > 0 || best.Missing.Count > 0)
                        ? scored
                        : scored.Where(s => (s.Known, s.Close, s.Missing.Count) == (best.Known, best.Close, best.Missing.Count)).ToList();

                    // With nothing missing, the first of a tie is it, and each key of another branch is an error.
                    if (mappings.Count == 1 || tied.Count == 1 || (best.Missing.Count == 0 && best.Known + best.Close > 0) || tied.All(s => s.Missing.Count == 0))
                    {
                        ReadMapping(best.Mapping, into, owner, mappings.Where(m => m != best.Mapping).ToList());
                    }
                    else
                    {
                        var from = _pos;
                        SkipValue();
                        var error = Make(Kind.Error, Leaves(from), from);
                        into.Add(error);
                        if (!_unreadable)
                        {
                            // In the schema's order, which scoring changed.
                            var expected = mappings.SelectMany(m => tied.Where(s => s.Mapping == m)).SelectMany(s => s.Missing.Take(1)).Distinct().ToArray();
                            Semantic(keys.Count > 0 ? _tokens[keys[0]].Span : owner?.Span ?? error.Span, new UndecidedKeys(expected, texts, best.Known > 0));
                        }
                    }

                    if (watched)
                    {
                        _expected = completions;
                    }
                }

                /// <summary>The tokens of the keys of the mapping at the current token, without those of the mappings in it.</summary>
                private global::System.Collections.Generic.IReadOnlyList<int> Keys() => KeysFrom(_pos, 0);

                /// <param name="from">The mapping's first token, or with <paramref name="depth"/> 1 the first inside it.</param>
                private global::System.Collections.Generic.IReadOnlyList<int> KeysFrom(int from, int depth)
                {
                    var keys = new global::System.Collections.Generic.List<int>();
                    for (var i = from; i < _tokens.Count; i++)
                    {
                        depth += _tokens[i].Kind switch { LEXER.TokenKind.Indent => 1, LEXER.TokenKind.Dedent => -1, _ => 0 };
                        if (depth == 0)
                        {
                            break;
                        }

                        if (depth == 1 && _tokens[i].Kind == LEXER.TokenKind.KEY)
                        {
                            keys.Add(i + 1);
                        }
                    }

                    return keys;
                }

                /// <summary>A nested mapping or sequence: INDENT to DEDENT, or to where the lexer gave up.</summary>
                private void Block(global::System.Collections.Generic.List<Element> into, global::System.Action read)
                {
                    Take(into, "INDENT");
                    read();
                    if (At(LEXER.TokenKind.Dedent))
                    {
                        Take(into, "DEDENT");
                    }
                }

                /// <summary>The entries of a block, with NEWLINE between them.</summary>
                private void Each(global::System.Collections.Generic.List<Element> into, global::System.Action entry)
                {
                    while (!(At(LEXER.TokenKind.Dedent) || At(LEXER.TokenKind.EndOfFile) || At(LEXER.TokenKind.Error)))
                    {
                        if (At(LEXER.TokenKind.Newline))
                        {
                            Take(into, "NEWLINE");
                        }
                        else
                        {
                            entry();
                        }
                    }
                }

                /// <summary>The items of a sequence.</summary>
                private void Each(Items items, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner)
                {
                    var start = _pos;
                    var count = 0;
                    var outer = _path;
                    var seen = items.Limits.Any(l => l.Keyword == "uniqueItems") ? new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal) : null;
                    Each(into, () =>
                    {
                        _path = $"{outer}[{count++}]";
                        var from = _pos;
                        Value(items.Item, into, null);
                        var at = from;
                        if (seen is not null && !_unreadable && !seen.Add(Canonical(ref at)))
                        {
                            // An item with nothing in it has no scalar to be at.
                            var first = _tokens.Skip(from).Take(_pos - from).Where(t => t.Kind == LEXER.TokenKind.Scalar).DefaultIfEmpty(_tokens[from]).First();
                            Semantic(first.Span, new RepeatedItem(_tokens[from].Kind == LEXER.TokenKind.Scalar ? first.Text : null), items.Item);
                        }
                    });
                    _path = outer;
                    Count(items, count, owner, start);
                }

                /// <summary>Reports a mapping or a sequence with too few or too many keys or items.</summary>
                private void Count(Shape shape, int count, LEXER.Token? owner, int start)
                {
                    foreach (var limit in shape.Limits)
                    {
                        if (!_unreadable && limit.Keyword switch { "minItems" or "minProperties" => count < limit.Value, "maxItems" or "maxProperties" => count > limit.Value, _ => false })
                        {
                            Semantic(owner?.Span ?? _tokens[start].Span, new OutsideLimit(limit.Keyword, limit.Value, count.ToString(global::System.Globalization.CultureInfo.InvariantCulture)), shape, owner);
                        }
                    }
                }

                /// <summary>The value at <paramref name="at"/>, which it passes, as text that is the same for values that are equal in JSON.</summary>
                private string Canonical(ref int at)
                {
                    var token = _tokens[at++];
                    if (token.Kind == LEXER.TokenKind.Scalar)
                    {
                        return (IsString(token) ? "string" : Scalar.TypeOf(token.Text)) switch
                        {
                            "null" => "null",
                            "boolean" => token.Text.ToLowerInvariant(),
                            "integer" or "number" => "n" + Number.Of(token.Text),
                            _ => Sized(token.Text),
                        };
                    }

                    var mapping = _tokens[at].Kind == LEXER.TokenKind.KEY || EndsEmpty(at, '}');
                    var parts = new global::System.Collections.Generic.List<string>();
                    while (_tokens[at].Kind is not (LEXER.TokenKind.Dedent or LEXER.TokenKind.EndOfFile or LEXER.TokenKind.Error))
                    {
                        if (_tokens[at].Kind == LEXER.TokenKind.Newline)
                        {
                            at++;
                        }
                        else if (_absent.Contains(at))
                        {
                            // KEY, the key, and the value that isn't there.
                            at += 3;
                        }
                        else if (_tokens[at].Kind == LEXER.TokenKind.KEY)
                        {
                            var key = Sized(_tokens[at + 1].Text);
                            at += 2;
                            parts.Add(key + "=" + Canonical(ref at));
                        }
                        else
                        {
                            parts.Add(Canonical(ref at));
                        }
                    }

                    at += _tokens[at].Kind == LEXER.TokenKind.Dedent ? 1 : 0;
                    if (mapping)
                    {
                        parts.Sort(global::System.StringComparer.Ordinal);
                    }

                    return (mapping ? "{" : "[") + string.Join(",", parts) + "]";
                }

                private static string Sized(string text) => text.Length + ":" + text;

                private void Entries(Mapping mapping, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner, global::System.Collections.Generic.IReadOnlyList<Mapping> others)
                {
                    var start = _pos;
                    var count = 0;
                    var known = mapping.Properties.Select(p => p.Key).ToArray();
                    var present = new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);
                    var meant = new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);
                    var conflicts = new global::System.Collections.Generic.List<LEXER.Token>();
                    UnknownKey Unknown(LEXER.Token key)
                    {
                        var texts = KeysFrom(start, 1).Where(k => !IsAbsent(k, new[] { mapping })).Select(k => _tokens[k].Text).Where(mapping.Has).ToList();
                        var facts = Index.Of(_root).UnknownAt(_text, key.Extent.Start, key.Text, known);
                        return new UnknownKey(mapping.Kind, facts, known.Where(k => texts.Contains(k) || mapping.Takes(k, texts)).ToArray());
                    }

                    var keys = new global::System.Collections.Generic.Dictionary<string, LEXER.Token>(global::System.StringComparer.Ordinal);
                    var empty = new global::System.Collections.Generic.Dictionary<string, LEXER.Token>(global::System.StringComparer.Ordinal);
                    Each(into, () =>
                    {
                        var from = _pos;
                        var key = _tokens[_pos + 1];
                        if (IsAbsent(_pos + 1, mapping.Has(key.Text) ? new[] { mapping } : others))
                        {
                            // Its tokens are the mapping's own: with no node of its kind, a view has no value, and nothing failed.
                            _absent.Add(from);
                            empty[key.Text] = key;
                            TakeKey(into, key);
                            Take(into, "Scalar");
                            return;
                        }

                        count++;
                        if (_pos + 1 == _watch)
                        {
                            _expected = known.Where(k => !present.Contains(k) && mapping.Takes(k, present)).Select(Quoted).ToArray();
                        }

                        present.Add(key.Text);
                        keys[key.Text] = key;
                        if (mapping.Properties.FirstOrDefault(p => p.Key == key.Text) is not { } property)
                        {
                            _pos += 2;
                            SkipValue();
                            into.Add(Make(Kind.Error, Leaves(from), from));
                            if (others.Any(m => m.Has(key.Text)))
                            {
                                conflicts.Add(key);
                                return;
                            }

                            var unknown = Unknown(key);
                            Semantic(key.Span, unknown, key: key.Text);
                            if (unknown.Facts.Closest is { } closest)
                            {
                                meant.Add(closest);
                            }

                            return;
                        }

                        var children = new global::System.Collections.Generic.List<Element>();
                        TakeKey(children, key);
                        ReadEntry(property.Kind, property.Value, children, key);
                        into.Add(Make(property.Kind, children, from));
                    });

                    foreach (var key in conflicts)
                    {
                        // The key that rules it out: one no mapping has beside it.
                        var with = known.Where(present.Contains).FirstOrDefault(k => !others.Any(m => m.Has(key.Text) && m.Has(k)));
                        Semantic(key.Span, with is null
                            ? Unknown(key)
                            : new ConflictingKey(mapping.Kind, key.Text, with), key: key.Text);
                    }

                    if (_unreadable)
                    {
                        return;
                    }

                    // A key close to a missing one is that key misspelled, and has its own error. One with no value is missing where it is written.
                    foreach (var missing in mapping.Properties.Where(p => p.Required && !present.Contains(p.Key) && !meant.Contains(p.Key)))
                    {
                        Semantic(empty.TryGetValue(missing.Key, out var written) ? written.Span : owner?.Span ?? _tokens[start].Span, new MissingKey(mapping.Kind, missing.Key, owner?.Text));
                    }

                    foreach (var choice in mapping.Choices)
                    {
                        var there = choice.Sets.Where(set => set.All(present.Contains)).ToList();
                        if (there.Count == 0 && !choice.Sets.Any(set => set.All(k => present.Contains(k) || meant.Contains(k))))
                        {
                            Semantic(owner?.Span ?? _tokens[start].Span, new MissingChoice(mapping.Kind, choice.Sets, owner?.Text));
                        }

                        // Each set after the first written, at the key it has and the first doesn't.
                        there = there.OrderBy(set => set.Max(k => keys[k].Span.Start)).ThenBy(set => set.Length).ToList();
                        foreach (var second in choice.One ? there.Skip(1) : global::System.Linq.Enumerable.Empty<string[]>())
                        {
                            var key = second.Except(there[0]).OrderByDescending(k => keys[k].Span.Start).First();
                            var with = there[0].Except(second).DefaultIfEmpty(there[0][0]).First();
                            Semantic(keys[key].Span, new ConflictingKey(mapping.Kind, key, with), key: key);
                        }
                    }

                    Count(mapping, count, owner, start);
                }

                /// <summary>KEY, and a property's key as a keyword.</summary>
                private void TakeKey(global::System.Collections.Generic.List<Element> into, LEXER.Token key)
                {
                    Take(into, "KEY");
                    into.Add(new Leaf(new LEXER.Token(LEXER.TokenKind.Keyword, key.Text, key.Span, key.Extent), Quoted(key.Text)));
                    _pos++;
                }

                private void Entries(Names names, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner)
                {
                    var start = _pos;
                    var count = 0;
                    Each(into, () =>
                    {
                        count++;
                        Entry(names, into);
                    });
                    Count(names, count, owner, start);
                }

                /// <summary>The value of an entry of <paramref name="kind"/>, whose errors say they are in it.</summary>
                private void ReadEntry(Kind kind, Shape value, global::System.Collections.Generic.List<Element> into, LEXER.Token key)
                {
                    var outer = (_entry, _path);
                    (_entry, _path) = (kind, Under(key.Text));
                    Value(value, into, key);
                    (_entry, _path) = outer;
                }

                private void Entry(Names names, global::System.Collections.Generic.List<Element> into)
                {
                    var from = _pos;
                    var children = new global::System.Collections.Generic.List<Element>();
                    Take(children, "KEY");
                    var key = _tokens[_pos];
                    if (names.Terminal is { } terminal)
                    {
                        ReadSingle(terminal, children);
                    }
                    else
                    {
                        Take(children, "Scalar");
                    }

                    ReadEntry(names.Entry, names.Value, children, key);
                    into.Add(Make(names.Entry, children, from));
                }

                /// <summary>
                /// Reads the scalar as one <paramref name="terminal"/>, or an Error node. One the lexer can read only the start of
                /// keeps that leaf before the Error, so a name with a character that can't be read still names its entry.
                /// </summary>
                private void ReadSingle(string terminal, global::System.Collections.Generic.List<Element> into)
                {
                    var scalar = _tokens[_pos];
                    if (_pos == _watch)
                    {
                        _expected = new[] { terminal };
                    }

                    _pos++;
                    var read = LEXER.LexScalar(_text, scalar, _problems);
                    if (read.Count > 0 && ReadAs(read[0], terminal) is { } token)
                    {
                        if (read.Count == 1)
                        {
                            into.Add(new Leaf(token, terminal));
                            return;
                        }

                        if (read.Any(t => t.Kind == LEXER.TokenKind.Error))
                        {
                            into.Add(new Leaf(token, terminal));
                            into.Add(Make(Kind.Error, read.Skip(1).Select(t => (Element)new Leaf(t, null)).ToList(), _pos - 1));
                            return;
                        }
                    }

                    var error = Make(Kind.Error, read.Select(t => (Element)new Leaf(t, null)).ToList(), _pos - 1);
                    into.Add(error);
                    if (!read.Any(t => t.Kind == LEXER.TokenKind.Error))
                    {
                        Syntax(scalar.Extent.Length > 0 ? scalar.Span : scalar.Extent, error, _pos - 1, TerminalWords(terminal), $"'{scalar.Text}'");
                    }
                }

                /// <summary>
                /// Reads the scalar as <paramref name="shape"/>, or an Error node, so a view's value always fits its schema.
                /// One that is none of an enum's values keeps its leaf, whose Value is null.
                /// </summary>
                private void ReadScalar(Scalar shape, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner)
                {
                    var token = _tokens[_pos];
                    if (_pos == _watch)
                    {
                        _expected = shape.Completions.Select(Quoted).ToArray();
                    }

                    var fits = shape.Fits(token.Text, IsString(token), out var error);
                    if (!fits)
                    {
                        Semantic(token.Extent.Length > 0 ? token.Span : token.Extent, error, shape, owner);
                    }

                    if (fits || error.Value is NotOneOf)
                    {
                        Take(into, shape.Terminal);
                        return;
                    }

                    _pos++;
                    into.Add(Make(Kind.Error, Leaves(_pos - 1), _pos - 1));
                }

                /// <summary>The node the generated Parser reads the scalar as, with its diagnostics.</summary>
                private void ReadGrammar(Grammar shape, global::System.Collections.Generic.List<Element> into)
                {
                    var scalar = _tokens[_pos];
                    var tokens = LEXER.LexScalar(_text, scalar, _problems)
                        .Append(new LEXER.Token(LEXER.TokenKind.EndOfFile, "", new LEXER.Span(scalar.Extent.End, 0)))
                        .ToList();
                    if (_pos == _watch)
                    {
                        var index = 0;
                        while (index < tokens.Count - 1 && tokens[index].Span.Start < _offset)
                        {
                            index++;
                        }

                        _expected = ExpectedInScalar(shape.Start, tokens, index);
                    }

                    var parse = ParseScalar(shape.Start, tokens);
                    into.Add(tokens.Count > 1 ? parse.Root : new Node(parse.Root.Kind, parse.Root.Children, scalar.Extent));
                    // With no token before it, the parser puts an error at the start of the text.
                    _diagnostics.AddRange(tokens.Count > 1 ? parse.Diagnostics : parse.Diagnostics.Select(d => d.With(scalar.Extent, d.Message)));
                    _pos++;
                }

                /// <summary>The value at the current token has another shape: an Error node of it, and a problem.</summary>
                private void Misshapen(Shape shape, global::System.Collections.Generic.List<Element> into, LEXER.Token? owner)
                {
                    var from = _pos;
                    if (_pos == _watch)
                    {
                        // Nothing is there yet, as after "type:".
                        _expected = (shape.Resolved is Choice choice ? choice.Flat : new[] { shape.Resolved }).OfType<Scalar>().SelectMany(s => s.Completions).Distinct().Select(Quoted).ToArray();
                    }

                    var found = At(LEXER.TokenKind.Indent) ? AtMapping ? "a mapping" : "a sequence"
                        : IsEmpty ? "nothing"
                        : $"'{_tokens[_pos].Text}'";
                    SkipValue();
                    var cut = At(LEXER.TokenKind.Error);
                    var error = Make(Kind.Error, Leaves(from), from);
                    into.Add(error);
                    if (cut)
                    {
                        return;
                    }

                    Semantic(_tokens[from].Kind == LEXER.TokenKind.Scalar ? _tokens[from].Extent : error.Span, new WrongShape(Words(shape.Resolved), found), shape, owner);
                }

                /// <summary>Passes the value at the current token: a scalar, or a block to its end or to where the lexer gave up.</summary>
                private void SkipValue()
                {
                    var depth = 0;
                    do
                    {
                        if (At(LEXER.TokenKind.Error) || At(LEXER.TokenKind.EndOfFile))
                        {
                            return;
                        }

                        depth += At(LEXER.TokenKind.Indent) ? 1 : At(LEXER.TokenKind.Dedent) ? -1 : 0;
                        _pos++;
                    }
                    while (depth > 0);
                }

                private global::System.Collections.Generic.List<Element> Leaves(int from) => global::System.Linq.Enumerable.Range(from, _pos - from).Select(i => (Element)new Leaf(_tokens[i], null)).ToList();

                /// <summary>A node of the tokens from <paramref name="from"/> to the current one, spanning them, layout aside, as Parser's nodes do.</summary>
                private Node Make(Kind kind, global::System.Collections.Generic.List<Element> children, int from)
                {
                    var read = global::System.Linq.Enumerable.Range(from, _pos - from).Select(i => _tokens[i]).Where(t => t.Kind == LEXER.TokenKind.Scalar).ToList();
                    var span = read.Count > 0
                        ? LEXER.Span.FromBounds(read[0].Extent.Start, read[read.Count - 1].Extent.End)
                        : new LEXER.Span(_tokens[from].Span.Start, 0);
                    return new Node(kind, children, span);
                }

                /// <summary>What <paramref name="shape"/> is, in an error.</summary>
                private static string Words(Shape shape) => shape switch
                {
                    Choice choice => Or(choice.Flat.Select(Words).Distinct()),
                    Mapping or Names => "a mapping",
                    Items => "a sequence",
                    Grammar grammar => grammar.Words,
                    Single single => TerminalWords(single.Terminal),
                    Scalar { Values: { } values } => Or(values.Select(Quoted)),
                    Scalar scalar when !scalar.Options.Any(o => o.Has("string")) => Or(scalar.Options.SelectMany(o => o.Types).Distinct().Select(TypeWords)),
                    _ => "a value",
                };

                private static string TypeWords(string type) => type switch
                {
                    "integer" => "an integer",
                    "number" => "a number",
                    "boolean" => "true or false",
                    "null" => "empty",
                    _ => "text",
                };

                private static string LimitWords(OutsideLimit error)
                {
                    var limit = error.Limit.ToString(global::System.Globalization.CultureInfo.InvariantCulture);
                    string Counted(string word) => limit + " " + word + (error.Limit == 1 ? "" : "s");
                    return error.Keyword switch
                    {
                        "minimum" => $"'{error.Found}' must be at least {limit}",
                        "maximum" => $"'{error.Found}' must be at most {limit}",
                        "exclusiveMinimum" => $"'{error.Found}' must be more than {limit}",
                        "exclusiveMaximum" => $"'{error.Found}' must be less than {limit}",
                        "multipleOf" => $"'{error.Found}' must be a multiple of {limit}",
                        "minLength" => $"'{error.Found}' must have at least {Counted("character")}",
                        "maxLength" => $"'{error.Found}' must have at most {Counted("character")}",
                        "minItems" => $"Expected at least {Counted("item")}, found {error.Found}",
                        "maxItems" => $"Expected at most {Counted("item")}, found {error.Found}",
                        "minProperties" => $"Expected at least {Counted("key")}, found {error.Found}",
                        _ => $"Expected at most {Counted("key")}, found {error.Found}",
                    };
                }

                private static string Or(global::System.Collections.Generic.IEnumerable<string> words)
                {
                    var all = words.ToList();
                    return all.Count == 1 ? all[0] : string.Join(", ", all.Take(all.Count - 1)) + " or " + all[all.Count - 1];
                }

                private static string Quoted(string text) => $"'{text}'";

                private void Syntax(LEXER.Span span, Node node, int token, string expected, string found) =>
                    _diagnostics.Add(new Diagnostic(span, $"Expected {expected}, found {found}", node, token, null, expected, found));

                /// <param name="shape">For an error of one value, what the value should be.</param>
                /// <param name="key">For an error of a key, the key.</param>
                private void Semantic(LEXER.Span span, SchemaError error, Shape? shape = null, LEXER.Token? owner = null, string? key = null)
                {
                    ((DocumentError)error.Value!).Path = key is null ? _path : Under(key);
                    if (error.Value is ValueError ofValue)
                    {
                        ofValue.Type = shape?.Resolved.Name;
                        ofValue.Entry = _entry;
                        ofValue.Owner = owner?.Text;
                    }

                    var words = ErrorMessage(error) ?? error switch
                    {
                        UnknownKey unknown => $"Unknown key '{unknown.Facts.Name}'" + Suggest(unknown.Facts),
                        MissingKey missing => $"The key '{missing.Key}' is missing",
                        NotOneOf value => $"'{value.Facts.Name}' isn't one of {string.Join(", ", value.Facts.Visible!)}" + Suggest(value.Facts),
                        WrongShape value => $"Expected {value.Expected}, found {value.Found}",
                        WrongType { IsQuoted: true } value => $"'{value.Text}' in quotes is text, so it isn't {Or(value.Types.Select(TypeWords))}",
                        WrongType value => $"'{value.Text}' isn't {Or(value.Types.Select(TypeWords))}",
                        WrongFormat value => $"'{value.Text}' isn't a {value.Format switch { "date" => "date, such as 2026-01-31", "time" => "time with an offset, such as 09:30:00Z", _ => "date and time with an offset, such as 2026-01-31T09:30:00Z" }}",
                        OutsideLimit value => LimitWords(value),
                        RepeatedItem { Text: { } repeated } => $"'{repeated}' is here twice",
                        RepeatedItem => "This item is here twice",
                        NoMatch value => $"'{value.Text}' doesn't match {value.Pattern}",
                        ExcludedValue { Pattern: { } pattern } value => $"'{value.Text}' matches {pattern}, which isn't allowed here",
                        ExcludedValue value => $"'{value.Text}' isn't allowed here",
                        MissingChoice missing => $"Expected {Or(missing.Choices.Select(set => string.Join(" and ", set.Select(Quoted))))}",
                        ConflictingKey pair => $"'{pair.Key}' can't be used with '{pair.With}'",
                        UndecidedKeys { Fits: true } keys => $"{string.Join(", ", keys.Found.Select(Quoted))} needs {Or(keys.Expected.Select(Quoted))}",
                        UndecidedKeys keys => $"Expected {Or(keys.Expected.Select(Quoted))}, found {(keys.Found.Count == 0 ? "an empty mapping" : string.Join(", ", keys.Found.Select(Quoted)))}",
                    };
                    _problems.Report(new LEXER.Problem(LEXER.Stage.Semantic, span, words, true, null, error.Value));
                }

                private static string Suggest(global::MiniDsl.Yaml.UnknownName facts) => facts.Closest is { } closest ? $". Did you mean '{closest}'?" : "";
            }
            """;
    }
}
