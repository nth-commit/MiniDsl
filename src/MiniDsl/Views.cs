using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace MiniDsl
{
    /// <summary>
    /// The typed tree a grammar gets: what each production's view holds, and the names of the
    /// types the generator writes for it. The shape of a production decides it:
    /// <list type="bullet">
    /// <item>A choice of quoted literals (<c>Severity ::= 'error' | 'warning'</c>, <c>Sign ::= '+' | '-'</c>) is a <see cref="KeywordShape"/>: an enum.</item>
    /// <item>
    /// A choice whose options can each be named is a <see cref="CaseShape"/>: a union with a case
    /// per option. An option that is one production or terminal is that view, enum or token.
    /// Another option is named by its leading keywords, or by a <c>/*= Name */</c> comment after it,
    /// and gets a view of its own.
    /// </item>
    /// <item>
    /// Anything else is a <see cref="FieldShape"/>: a property per production and terminal it reads.
    /// A choice whose options differ only in their leading keywords
    /// (<c>Locate ::= 'in' OrExpr | 'at' OrExpr</c>) is one too, with an enum Kind for the keyword.
    /// A production whose productions stand on lines of their own
    /// (<c>Block ::= INDENT Line ( NEWLINE Line )* DEDENT</c>) also gets its <see cref="LineList"/>.
    /// </item>
    /// <item>
    /// The levels of precedence under a production Operators names are <see cref="OperatorLevels"/>:
    /// the production is a <see cref="TopShape"/>, and its levels of operators a <see cref="LevelShape"/>.
    /// </item>
    /// </list>
    /// </summary>
    internal sealed class Views
    {
        private const string Newline = "NEWLINE";
        private const string Indent = "INDENT";
        private const string Dedent = "DEDENT";

        /// <summary>The property of a view that lists its node's lines.</summary>
        public const string LinesProperty = "Lines";

        /// <summary>Member names every view has, which a field can't take.</summary>
        private static readonly HashSet<string> ViewMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "Node", "From", "Choice", "Value", "Read", "Equals", "GetHashCode", "GetType", "ToString",
        };

        /// <summary>Types the generator always writes into the parser class.</summary>
        public static readonly ImmutableArray<string> FixedTypes = ImmutableArray.Create(
            "Kind", "Element", "Leaf", "Node", "Diagnostic", "Result",
            "ErrorSyntax", "MisplacedSyntax", "Syntax", "Failure", "Parser");

        private readonly GrammarFile _file;
        private readonly ImmutableHashSet<string> _terminals;
        private readonly List<string> _problems = new List<string>();
        private readonly List<string> _sharedNames = new List<string>();
        private readonly Dictionary<string, OperatorLevels> _levels = new Dictionary<string, OperatorLevels>(StringComparer.Ordinal);
        private readonly Dictionary<string, ImmutableArray<Keyword>?> _keywords = new Dictionary<string, ImmutableArray<Keyword>?>(StringComparer.Ordinal);

        /// <summary>The productions that stand on lines of their own in each production.</summary>
        private readonly IReadOnlyDictionary<string, LineTargets> _lines;

        private Views(GrammarFile file, ImmutableArray<string> productions, ImmutableHashSet<string> terminals, string className, IReadOnlyDictionary<string, LineTargets> lines, IReadOnlyList<string> operators, IEnumerable<string> taken)
        {
            _file = file;
            _terminals = terminals;
            _lines = lines;
            Productions = productions;
            Tokens = terminals.Where(t => t is not (Newline or Indent or Dedent)).OrderBy(t => t, StringComparer.Ordinal).ToImmutableArray();

            Levels = OperatorLevels.Find(operators, file, productions, name => terminals.Contains(name) ? null : KeywordsOf(name), _problems);
            foreach (var levels in Levels)
            {
                foreach (var level in levels.Levels)
                {
                    _levels[level] = levels;
                }
            }

            // Recovery puts what is wrong with a line in the line's node, which a level may not have.
            foreach (var (production, level) in lines.OrderBy(l => l.Key, StringComparer.Ordinal).SelectMany(l => l.Value.Targets.Select(t => (l.Key, t))))
            {
                if (LevelOf(level) is { } levels)
                {
                    _problems.Add($"{production} reads {level} on a line of its own, and {level} is a level under {levels.Top}; read {levels.Top} there");
                }
            }

            if (file.First is { } root && LevelOf(root) is { } above)
            {
                _problems.Add($"{file.First} is the root, and a level under {above.Top}; put another production first");
            }

            var reserved = new HashSet<string>(FixedTypes.Concat(taken), StringComparer.Ordinal) { className };
            var shapes = ImmutableDictionary.CreateBuilder<string, Shape>(StringComparer.Ordinal);
            foreach (var production in productions)
            {
                shapes[production] = ShapeOf(production, reserved);
            }

            Shapes = shapes.ToImmutable();
            Clashes = FindClashes(reserved);
            Problems = _problems.ToImmutableArray();
            SharedNames = _sharedNames.ToImmutableArray();
        }

        /// <summary>The levels under each production Operators names.</summary>
        public ImmutableArray<OperatorLevels> Levels { get; }

        /// <summary>The levels a production is one of, below the top; null when it isn't one.</summary>
        public OperatorLevels? LevelOf(string production) => _levels.TryGetValue(production, out var levels) ? levels : null;

        /// <summary>What is wrong with the productions Operators names; the generator writes nothing then.</summary>
        public ImmutableArray<string> Problems { get; }

        /// <summary>The options that share a name with another of their choice; the generator writes nothing then.</summary>
        public ImmutableArray<string> SharedNames { get; }

        /// <summary>The class of a view of a node of <paramref name="production"/>; null for a level that never makes a node.</summary>
        public string? ViewType(string production) =>
            Shapes[production] is LevelShape level
                ? level.Levels.Aliases.Contains(production) ? null : level.Levels.Operation
                : production + "Syntax";

        /// <summary>The syntactic productions, in ordinal order.</summary>
        public ImmutableArray<string> Productions { get; }

        /// <summary>The terminals that get a typed token: every one but the layout tokens.</summary>
        public ImmutableArray<string> Tokens { get; }

        /// <summary>Each production's shape.</summary>
        public ImmutableDictionary<string, Shape> Shapes { get; }

        /// <summary>Every type the views add to the parser class.</summary>
        public ImmutableArray<string> TypeNames { get; private set; }

        /// <summary>Names that more than one generated type would take; the generator writes nothing then.</summary>
        public ImmutableArray<string> Clashes { get; }

        /// <param name="lines">The productions that stand on lines of their own in each production, as the parser reads them.</param>
        /// <param name="operators">The productions Operators names.</param>
        /// <param name="taken">The names only some parser classes have, beside <see cref="FixedTypes"/>.</param>
        public static Views Build(GrammarFile file, ImmutableArray<string> productions, ImmutableHashSet<string> terminals, string className, IReadOnlyDictionary<string, LineTargets> lines, IReadOnlyList<string> operators, IEnumerable<string> taken) =>
            new Views(file, productions, terminals, className, lines, operators, taken);

        /// <summary>The class a terminal's tokens get: <c>Identifier</c> gives <c>IdentifierToken</c>.</summary>
        public static string TokenType(string terminal) => Emitter.KindName(terminal) + "Token";

        /// <summary>The C# name of a keyword or of keywords one after another: <c>'upper_snake'</c> gives UpperSnake, <c>'site' 'type'</c> SiteType.</summary>
        public static string Pascal(IEnumerable<string> words)
        {
            var result = new StringBuilder();
            foreach (var word in words)
            {
                foreach (var part in word.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    result.Append(char.ToUpperInvariant(part[0])).Append(part.Substring(1));
                }
            }

            return result.ToString();
        }

        /// <summary>The type a field of <paramref name="name"/> holds: a token, an enum, a view, or for a level the union of what can stand there.</summary>
        public string FieldType(string name) =>
            _terminals.Contains(name) ? TokenType(name)
            : LevelOf(name) is { } levels ? levels.Union
            : Shapes[name] is KeywordShape keywords ? keywords.Enum
            : name + "Syntax";

        // ------------------------------------------------------------ shapes

        private Shape ShapeOf(string production, HashSet<string> reserved)
        {
            if (Levels.FirstOrDefault(l => l.Top == production) is { } top)
            {
                return new TopShape(top);
            }

            var level = LevelOf(production);
            if (level != null && !level.Others.Contains(production))
            {
                return new LevelShape(level);
            }

            var body = level != null ? OperatorLevels.Body(_file, production) : _file.Productions[production];
            if (KeywordsOf(production) is { } keywords)
            {
                return new KeywordShape(reserved.Contains(production) ? production + "Keyword" : production, keywords);
            }

            if (body.Value is Alternatives alternatives)
            {
                if (SharedRemainder(production, alternatives, punctuation: false) is { } shape)
                {
                    return shape;
                }

                if (Cases(production, alternatives) is { } cases)
                {
                    return new CaseShape(production + "Choice", cases);
                }

                if (SharedRemainder(production, alternatives, punctuation: true) is { } punctuated)
                {
                    return punctuated;
                }
            }

            return Fields(production, body, production, _lines.TryGetValue(production, out var lines) ? lines : null);
        }

        /// <summary>
        /// The literals a production is a choice of, with those of the choices of literals it names
        /// as options: <c>Modifier ::= Accessibility | 'static'</c> holds Accessibility's keywords
        /// and 'static'. Null for a production that isn't a choice of literals.
        /// </summary>
        private ImmutableArray<Keyword>? KeywordsOf(string production)
        {
            if (_keywords.TryGetValue(production, out var known))
            {
                return known;
            }

            // A production that refers to itself is no choice of literals.
            _keywords[production] = null;
            if (_file.Productions[production].Value is not Alternatives alternatives)
            {
                return null;
            }

            var result = new List<Keyword>();
            var own = new string?[alternatives.Options.Length];
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var option = alternatives.Options[i];
                if (Literals(option) is { } words)
                {
                    own[i] = NameOf(alternatives, i) ?? Positions.MemberName(words);
                    result.Add(new Keyword(own[i]!, words));
                }
                else if (option.Value is Reference reference
                    && !_terminals.Contains(reference.Name)
                    && _file.Productions.ContainsKey(reference.Name)
                    && KeywordsOf(reference.Name) is { } nested)
                {
                    result.AddRange(nested);
                }
                else
                {
                    return null;
                }
            }

            // Options of another choice can have the names of these: the two are a union then.
            ReportSharedNames(production, alternatives, own);
            if (result.Select(k => k.Name).Distinct(StringComparer.Ordinal).Count() != result.Count
                || result.Select(k => string.Join(" ", k.Words)).Distinct(StringComparer.Ordinal).Count() != result.Count)
            {
                return null;
            }

            var keywords = result.ToImmutableArray();
            _keywords[production] = keywords;
            return keywords;
        }

        /// <summary>
        /// Reports a name written on an option of a choice in <paramref name="production"/> that
        /// another option of it has too, as the choice can have no enum or union then. Names the
        /// grammar doesn't write, as both <c>'up'</c> and <c>'Up'</c> would get, aren't reported,
        /// nor is the same option twice, which is a conflict of the grammar.
        /// </summary>
        /// <param name="names">The name each option would have; null for one that needs none.</param>
        private void ReportSharedNames(string production, Alternatives alternatives, IReadOnlyList<string?> names)
        {
            var options = names
                .Select((name, i) => (Name: name, Written: NameOf(alternatives, i) != null, Text: GrammarAnalysis.Render(alternatives.Options[i])))
                .Where(o => o.Name != null);
            foreach (var group in options.GroupBy(o => o.Name, StringComparer.Ordinal).Where(g => g.Any(o => o.Written)))
            {
                var texts = group.Select(o => o.Text).Distinct(StringComparer.Ordinal).ToList();
                var problem = $"{string.Join(" and ", texts)} in {production} would both be named {group.Key}";
                if (texts.Count > 1 && !_sharedNames.Contains(problem))
                {
                    _sharedNames.Add(problem);
                }
            }
        }

        /// <summary>
        /// A choice whose options are the same after their leading keywords:
        /// <c>Locate ::= 'in' OrExpr Locate? | 'at' OrExpr Locate?</c>. Its view holds the
        /// keywords as a Kind and the rest as fields. With <paramref name="punctuation"/>, any
        /// literal can lead: <c>Unary ::= '-' Path | '!' Path</c>. A leading literal that stands in
        /// the rest too has no Kind, which looks for it among the node's tokens.
        /// </summary>
        private Shape? SharedRemainder(string production, Alternatives alternatives, bool punctuation)
        {
            string? rest = null;
            var keywords = new List<Keyword>();
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var items = Items(alternatives.Options[i]);
                var leading = items.TakeWhile(item => item.Value is Literal literal && (punctuation || Emitter.IsKeyword(literal.Text))).Count();
                if (leading == 0 || leading == items.Length)
                {
                    return null;
                }

                var remainder = GrammarAnalysis.Render(new Sequence(items.Skip(leading).ToImmutableArray()));
                if (rest != null && rest != remainder)
                {
                    return null;
                }

                rest = remainder;
                var words = items.Take(leading).Select(item => ((Literal)item.Value!).Text).ToImmutableArray();
                keywords.Add(new Keyword(NameOf(alternatives, i) ?? Positions.MemberName(words), words));
            }

            if (keywords.Select(k => k.Name).Distinct(StringComparer.Ordinal).Count() != keywords.Count)
            {
                // Options that keywords start can be cases still, which then report it.
                if (punctuation)
                {
                    ReportSharedNames(production, alternatives, keywords.Select(k => k.Name).ToList());
                }

                return null;
            }

            var first = new Sequence(Items(alternatives.Options[0]).Skip(keywords[0].Words.Length).ToImmutableArray());
            if (punctuation && Quoted(first).Any(q => keywords.Any(k => k.Words.Contains(q))))
            {
                return null;
            }

            var fields = Fields(production, first, production);
            return fields with { Kind = new KindGroup(production + "Kind", keywords.ToImmutableArray()), Node = alternatives };
        }

        /// <summary>
        /// A case per option, or null when an option can't be named or two options are alike.
        /// An option without a <c>/*= Name */</c> comment is named by its first keyword; options
        /// that share it are named by more of their leading keywords and productions:
        /// <c>'add' 'attribute' ... | 'add' Modifier</c> gives AddAttribute and AddModifier.
        /// </summary>
        private ImmutableArray<Case>? Cases(string production, Alternatives alternatives)
        {
            var named = new List<(int Option, List<string> Parts, int Used)>();
            var names = new string?[alternatives.Options.Length];
            var direct = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var option = alternatives.Options[i];
                if (option.Value is Reference reference)
                {
                    if (!direct.Add(reference.Name))
                    {
                        return null;
                    }

                    continue;
                }

                if (NameOf(alternatives, i) is { } name)
                {
                    names[i] = name;
                    continue;
                }

                var items = Items(option);
                if (items[0].Value is not Literal { Text: var first } || !Emitter.IsKeyword(first))
                {
                    return null;
                }

                var parts = new List<string>();
                foreach (var item in items)
                {
                    if (item.Value is Literal literal && Emitter.IsKeyword(literal.Text))
                    {
                        parts.Add(Pascal(new[] { literal.Text }));
                    }
                    else if (item.Value is Reference r)
                    {
                        parts.Add(r.Name);
                    }
                    else
                    {
                        break;
                    }
                }

                named.Add((i, parts, 1));
            }

            // Options that would share a name take one more part of their start, until no two do.
            while (true)
            {
                var clashing = named
                    .GroupBy(n => string.Concat(n.Parts.Take(n.Used)), StringComparer.Ordinal)
                    .Where(g => g.Count() > 1)
                    .SelectMany(g => g)
                    .ToList();
                if (clashing.Count == 0)
                {
                    break;
                }

                foreach (var option in clashing)
                {
                    if (option.Used == option.Parts.Count)
                    {
                        return null;
                    }

                    named[named.IndexOf(option)] = (option.Option, option.Parts, option.Used + 1);
                }
            }

            foreach (var (option, parts, used) in named)
            {
                names[option] = string.Concat(parts.Take(used));
            }

            if (names.Where(n => n != null).Distinct(StringComparer.Ordinal).Count() != names.Count(n => n != null))
            {
                ReportSharedNames(production, alternatives, names);
                return null;
            }

            var starts = alternatives.Options.Select(Start).ToList();
            var cases = ImmutableArray.CreateBuilder<Case>();
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var option = alternatives.Options[i];
                var test = Test(starts, i);
                if (option.Value is Reference reference)
                {
                    cases.Add(new Case(reference.Name, null, test, GrammarAnalysis.Render(option)));
                }
                else
                {
                    var type = names[i] + production + "Syntax";
                    cases.Add(new Case(null, Fields(production, option, names[i] + production) with { Type = type }, test, GrammarAnalysis.Render(option)));
                }
            }

            return cases.ToImmutable();
        }

        /// <summary>What a node of the option starts with: its leading literals and references.</summary>
        private static ImmutableArray<string> Start(GrammarNode option) =>
            Items(option)
                .TakeWhile(item => item.Value is Literal or Reference)
                .Select(item => item.Value is Literal literal ? $"'{literal.Text}'" : ((Reference)item.Value!).Name)
                .ToImmutableArray();

        /// <summary>The shortest part of option <paramref name="i"/>'s start that no other option starts with.</summary>
        private static ImmutableArray<string> Test(List<ImmutableArray<string>> starts, int i)
        {
            var start = starts[i];
            for (var length = 1; length < start.Length; length++)
            {
                var prefix = start.Take(length);
                if (!starts.Where((other, j) => j != i && other.Length >= length && other.Take(length).SequenceEqual(prefix)).Any())
                {
                    return start.Take(length).ToImmutableArray();
                }
            }

            return start;
        }

        /// <summary>
        /// A view's properties: one for each production and terminal the expression reads, a Kind
        /// for a choice of literals in it, and a bool for each optional keyword. With
        /// <paramref name="lines"/>, a Lines list of the node's lines, which takes the place of
        /// a field named Lines for a production that stands on them.
        /// </summary>
        private FieldShape Fields(string production, GrammarNode node, string owner, LineTargets? lines = null)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            Count(node, counts, order);

            var taken = new HashSet<string>(ViewMembers, StringComparer.Ordinal);
            LineList? lineList = null;
            if (lines != null)
            {
                taken.Add(LinesProperty);
                lineList = new LineList(production + "Line", lines.Targets, lines.AtStart);
            }

            var places = Places(production, node, order);
            var fields = ImmutableArray.CreateBuilder<Field>();
            foreach (var name in order)
            {
                if (name is Newline or Indent or Dedent)
                {
                    continue;
                }

                var many = counts[name] > 1;
                var field = many ? Plural(name) : name;
                if (lineList != null && field == LinesProperty && lineList.Targets.Contains(name))
                {
                    // The lines list holds them.
                    continue;
                }

                fields.Add(new Field(Free(field, taken), name, many, places != null && places.TryGetValue(name, out var place) ? place : null));
            }

            KindGroup? kind = null;
            if (KindOf(production, node) is { } group && taken.Add("Kind"))
            {
                kind = new KindGroup(owner + "Kind", group);
            }

            var flags = ImmutableArray.CreateBuilder<Flag>();
            foreach (var keyword in OptionalKeywords(node))
            {
                var name = Pascal(new[] { keyword });
                if (taken.Add(name))
                {
                    flags.Add(new Flag(name, $"'{keyword}'"));
                }
            }

            return new FieldShape(production + "Syntax", fields.ToImmutable(), kind, flags.ToImmutable()) { Lines = lineList, Node = node };
        }

        /// <summary>
        /// Where each level and operand <paramref name="node"/> reads stands among the operands of
        /// the view's node; null when it reads no level, and each field finds its nodes by kind.
        /// </summary>
        private Dictionary<string, OperandPlace>? Places(string production, GrammarNode node, List<string> names)
        {
            var read = names.Select(LevelOf).Where(l => l != null).Distinct().ToList();
            if (read.Count == 0)
            {
                return null;
            }

            if (read.Count > 1)
            {
                _problems.Add($"{production} reads levels under both {read[0]!.Top} and {read[1]!.Top}; read one of those in place of its level");
                return null;
            }

            var levels = read[0]!;
            var places = OperatorLevels.Places(node, name => LevelOf(name) == levels || name == levels.Operand);
            foreach (var pair in places)
            {
                foreach (var other in places.Where(o => string.CompareOrdinal(pair.Key, o.Key) < 0 && pair.Value.Low <= o.Value.High && o.Value.Low <= pair.Value.High))
                {
                    _problems.Add($"{production} reads {pair.Key} and {other.Key} where either can stand, and the tree doesn't tell them apart; read {levels.Top} for one, or name the options they are in with /*= Name */");
                }
            }

            return places.ToDictionary(p => p.Key, p => new OperandPlace(levels, p.Value.Low, p.Value.High), StringComparer.Ordinal);
        }

        /// <summary>A property name not yet taken: <paramref name="name"/>, or it with "Part" after it.</summary>
        private static string Free(string name, HashSet<string> taken)
        {
            var result = name;
            while (!taken.Add(result))
            {
                result += "Part";
            }

            return result;
        }

        /// <summary>
        /// The choice of literals a view's Kind tells: the only choice of keywords in the
        /// expression, or with none, the only choice that has punctuation. Kind looks for the
        /// literal among the node's tokens, so punctuation that stands elsewhere in the
        /// expression too, as the comma does in <c>( ',' | ';' )? Name ',' Name</c>, gets none.
        /// </summary>
        private ImmutableArray<Keyword>? KindOf(string production, GrammarNode node)
        {
            var groups = Groups(production, node).ToLookup(group => group.All(keyword => keyword.Words.All(Emitter.IsKeyword)));
            if (groups[true].Any())
            {
                return groups[true].Count() == 1 ? groups[true].First() : null;
            }

            if (groups[false].Count() != 1)
            {
                return null;
            }

            var only = groups[false].First();
            var quoted = Quoted(node).ToList();
            return only.SelectMany(keyword => keyword.Words).GroupBy(word => word, StringComparer.Ordinal).All(word => quoted.Count(q => q == word.Key) == word.Count())
                ? only
                : null;
        }

        private static IEnumerable<string> Quoted(GrammarNode node) =>
            node.Value is Literal literal ? new[] { literal.Text } : node.Children.SelectMany(Quoted);

        /// <summary>The choices of literals in an expression, outside its repeats: <c>( 'forbid' | 'require' )</c>.</summary>
        private IEnumerable<ImmutableArray<Keyword>> Groups(string production, GrammarNode node)
        {
            switch (node)
            {
                case Alternatives alternatives:
                    var keywords = new List<Keyword>();
                    for (var i = 0; i < alternatives.Options.Length; i++)
                    {
                        if (Literals(alternatives.Options[i]) is not { } words)
                        {
                            keywords = null;
                            break;
                        }

                        keywords.Add(new Keyword(NameOf(alternatives, i) ?? Positions.MemberName(words), words));
                    }

                    if (keywords != null)
                    {
                        ReportSharedNames(production, alternatives, keywords.Select(k => k.Name).ToList());
                    }

                    if (keywords != null && keywords.Select(k => k.Name).Distinct(StringComparer.Ordinal).Count() == keywords.Count)
                    {
                        yield return keywords.ToImmutableArray();
                    }
                    else
                    {
                        foreach (var option in alternatives.Options)
                        {
                            foreach (var group in Groups(production, option))
                            {
                                yield return group;
                            }
                        }
                    }

                    break;
                case Sequence sequence:
                    foreach (var item in sequence.Items)
                    {
                        foreach (var group in Groups(production, item))
                        {
                            yield return group;
                        }
                    }

                    break;
                case Optional optional:
                    foreach (var group in Groups(production, optional.Item))
                    {
                        yield return group;
                    }

                    break;
            }
        }

        /// <summary>The keywords an expression reads or not: <c>'contains'?</c>.</summary>
        private static IEnumerable<string> OptionalKeywords(GrammarNode node) => Items(node)
            .Select(item => item.Value is Optional { Item.Value: Literal literal } && Emitter.IsKeyword(literal.Text) ? literal.Text : null)
            .Where(k => k != null)
            .Select(k => k!);

        /// <summary>The literals an option is, one after another; null when it holds anything else.</summary>
        private static ImmutableArray<string>? Literals(GrammarNode option)
        {
            var words = ImmutableArray.CreateBuilder<string>();
            foreach (var item in Items(option))
            {
                if (item.Value is not Literal literal)
                {
                    return null;
                }

                words.Add(literal.Text);
            }

            return words.ToImmutable();
        }

        private static ImmutableArray<GrammarNode> Items(GrammarNode node) =>
            node.Value is Sequence sequence ? sequence.Items : ImmutableArray.Create(node);

        private static string? NameOf(Alternatives alternatives, int option) =>
            alternatives.Names.IsDefault ? null : alternatives.Names[option];

        // ------------------------------------------------------------ names

        /// <summary>Every type name the views take, and the ones more than one would take.</summary>
        private ImmutableArray<string> FindClashes(HashSet<string> reserved)
        {
            var names = new List<string>();
            var generated = new List<(string Top, string Type)>();
            names.AddRange(Tokens.Select(TokenType));
            foreach (var production in Productions)
            {
                if (Shapes[production] is not LevelShape)
                {
                    names.Add(production + "Syntax");
                }

                switch (Shapes[production])
                {
                    case TopShape { Levels: var levels }:
                        generated.AddRange(levels.Types.Select(type => (levels.Top, type)));
                        break;
                    case KeywordShape keywords:
                        names.Add(keywords.Enum);
                        break;
                    case CaseShape cases:
                        names.Add(cases.Union);
                        names.AddRange(cases.Cases.Where(c => c.View != null).Select(c => c.View!.Type));
                        names.AddRange(cases.Cases.Where(c => c.View?.Kind != null).Select(c => c.View!.Kind!.Enum));
                        break;
                    case FieldShape fields:
                        if (fields.Kind != null)
                        {
                            names.Add(fields.Kind.Enum);
                        }

                        if (fields.Lines != null)
                        {
                            names.Add(fields.Lines.Union);
                        }

                        break;
                }
            }

            // A type Operators adds has a name the grammar doesn't show, so its clash says where it comes from.
            foreach (var (top, type) in generated)
            {
                if (names.Contains(type) || reserved.Contains(type) || generated.Any(g => g.Top != top && g.Type == type))
                {
                    _problems.Add($"the operators of {top} get a type named {type}, and the parser class has another of that name; rename {(Productions.Contains(type) ? "the production " + type : "a production")}");
                }
            }

            TypeNames = names.Concat(generated.Select(g => g.Type)).ToImmutableArray();
            return names
                .GroupBy(n => n, StringComparer.Ordinal)
                .Where(g => g.Count() > 1 || reserved.Contains(g.Key))
                .Select(g => g.Key)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToImmutableArray();
        }

        /// <summary>How many times each name can occur in one match of the node, 2 standing for more than one, and the names in order.</summary>
        private static void Count(GrammarNode node, Dictionary<string, int> into, List<string> order)
        {
            foreach (var pair in Counts(node))
            {
                into[pair.Key] = Math.Min(2, pair.Value);
            }

            foreach (var name in Names(node))
            {
                if (!order.Contains(name))
                {
                    order.Add(name);
                }
            }
        }

        private static Dictionary<string, int> Counts(GrammarNode node)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            switch (node)
            {
                case Reference r:
                    result[r.Name] = 1;
                    break;
                case Sequence s:
                    foreach (var item in s.Items)
                    {
                        foreach (var pair in Counts(item))
                        {
                            result[pair.Key] = (result.TryGetValue(pair.Key, out var n) ? n : 0) + pair.Value;
                        }
                    }

                    break;
                case Alternatives a:
                    foreach (var option in a.Options)
                    {
                        foreach (var pair in Counts(option))
                        {
                            result[pair.Key] = Math.Max(result.TryGetValue(pair.Key, out var n) ? n : 0, pair.Value);
                        }
                    }

                    break;
                case Optional o:
                    return Counts(o.Item);
                case Repeat r:
                    foreach (var pair in Counts(r.Item))
                    {
                        result[pair.Key] = 2;
                    }

                    break;
            }

            return result;
        }

        private static IEnumerable<string> Names(GrammarNode node) => node switch
        {
            Reference r => new[] { r.Name },
            _ => node.Children.SelectMany(Names),
        };

        private static string Plural(string name) =>
            name.EndsWith("s", StringComparison.Ordinal) || name.EndsWith("x", StringComparison.Ordinal) ? name + "es"
            : name.EndsWith("y", StringComparison.Ordinal) && name.Length > 1 && "aeiou".IndexOf(name[name.Length - 2]) < 0 ? name.Substring(0, name.Length - 1) + "ies"
            : name + "s";
    }

    /// <summary>What a production's view holds.</summary>
    internal union Shape(KeywordShape, CaseShape, FieldShape, TopShape, LevelShape);

    /// <summary>A production Operators names: a Choice on the view, of what its levels read.</summary>
    internal sealed record TopShape(OperatorLevels Levels);

    /// <summary>A level of operators, which shares a view with the others, or one that never makes a node.</summary>
    internal sealed record LevelShape(OperatorLevels Levels);

    /// <summary>A choice of literals: an enum named <paramref name="Enum"/>, and a Value on the view.</summary>
    internal sealed record KeywordShape(string Enum, ImmutableArray<Keyword> Keywords);

    /// <summary>A choice of named options: a union named <paramref name="Union"/>, and a Choice on the view.</summary>
    internal sealed record CaseShape(string Union, ImmutableArray<Case> Cases);

    /// <summary>
    /// An option of a <see cref="CaseShape"/>: a production or terminal (<paramref name="Target"/>)
    /// whose view, enum or token is the case, or a <paramref name="View"/> of its own.
    /// </summary>
    /// <param name="Test">What the option's node starts with, a literal (<c>'add'</c>) or a name per child.</param>
    /// <param name="Text">The option, as the grammar has it.</param>
    internal sealed record Case(string? Target, FieldShape? View, ImmutableArray<string> Test, string Text);

    /// <summary>A view of type <paramref name="Type"/> with a property per field, a Kind, and a bool per flag.</summary>
    internal sealed record FieldShape(string Type, ImmutableArray<Field> Fields, KindGroup? Kind, ImmutableArray<Flag> Flags)
    {
        /// <summary>The list of the node's lines, for a production whose productions stand on lines of their own.</summary>
        public LineList? Lines { get; init; }

        /// <summary>The expression the view reads: the production's, or its option's.</summary>
        public GrammarNode Node { get; init; }
    }

    /// <summary>
    /// The productions that stand on lines of their own in a production, as the parser reads
    /// them, in the order they first occur. The parser puts an Error or Misplaced node where
    /// such a line fails.
    /// </summary>
    /// <param name="AtStart">Whether the production starts with one, as File starts with its header.</param>
    internal sealed record LineTargets(ImmutableArray<string> Targets, bool AtStart);

    /// <summary>
    /// A view's Lines: its node's lines in order, each a case of a union named
    /// <paramref name="Union"/> of the views of <paramref name="Targets"/>, ErrorSyntax and MisplacedSyntax.
    /// </summary>
    internal sealed record LineList(string Union, ImmutableArray<string> Targets, bool AtStart);

    /// <summary>A property named <paramref name="Name"/> for the production or terminal <paramref name="Target"/>; a list when <paramref name="Many"/>.</summary>
    /// <param name="Place">Where it stands among the node's operands, in a view that reads a level of operators.</param>
    internal sealed record Field(string Name, string Target, bool Many, OperandPlace? Place = null);

    /// <summary>The operands of a node from index <paramref name="Low"/> to <paramref name="High"/>, which is int.MaxValue for all that follow.</summary>
    internal sealed record OperandPlace(OperatorLevels Levels, int Low, int High);

    /// <summary>A Kind property, of an enum named <paramref name="Enum"/>, for a choice of literals inside an expression.</summary>
    internal sealed record KindGroup(string Enum, ImmutableArray<Keyword> Keywords);

    /// <summary>A bool property: whether the node holds the keyword <paramref name="Terminal"/>.</summary>
    internal sealed record Flag(string Name, string Terminal);

    /// <summary>An enum member named <paramref name="Name"/> for a keyword or other literal, or literals one after another.</summary>
    internal sealed record Keyword(string Name, ImmutableArray<string> Words);
}
