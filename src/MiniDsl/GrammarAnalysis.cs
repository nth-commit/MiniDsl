using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;

namespace MiniDsl
{
    /// <summary>
    /// Two options of one choice that can start with the same tokens, so a parser that
    /// looks that far ahead can't tell which to take.
    /// </summary>
    /// <param name="Choice">The production, and the part of it that chooses when the choice is nested.</param>
    /// <param name="First">An option, as the grammar writes it.</param>
    /// <param name="Second">Another option, or "what follows" when the choice is whether to take an optional or repeated part.</param>
    /// <param name="Shared">Token sequences both options can start with.</param>
    public sealed record LookaheadConflict(string Choice, string First, string Second, ImmutableArray<string> Shared)
    {
        /// <summary>The most sequences <see cref="ToString"/> names; it counts the rest.</summary>
        public const int Named = 5;

        public override string ToString() =>
            $"{Choice}: {First} | {Second}: both start {string.Join(", ", Shared.Take(Named))}"
            + (Shared.Length > Named ? $", and {Shared.Length - Named} more" : "");
    }

    /// <summary>
    /// The syntactic productions as plain BNF, with what a parser needs to know about them.
    /// An alternative, an optional part and a repetition each become a rule of its own,
    /// so every choice in the grammar is a rule with two or more options. The analysis is
    /// strong LL(k), and it reads ahead only as far as a choice needs: it reads the next token
    /// of each option, and the token after it only where another option can start with the
    /// same tokens, up to k.
    /// </summary>
    public sealed class GrammarAnalysis
    {
        /// <summary>The token after the last one.</summary>
        public const string EndOfFile = "end of file";

        /// <summary>What precedes the first token.</summary>
        public const string StartOfFile = "start of file";

        // A token sequence is its tokens joined by Separator; the empty string is no tokens.
        private const char Separator = '\u0001';

        private readonly List<KeyValuePair<string, Rule>> _rules;
        private readonly Dictionary<string, Rule> _byName;
        private readonly Dictionary<object, string> _ruleOf = new Dictionary<object, string>(ReferenceComparer.Instance);
        private readonly Dictionary<object, ImmutableArray<string>> _symbolsOf = new Dictionary<object, ImmutableArray<string>>(ReferenceComparer.Instance);
        /// <summary>The productions a whole input can be: end of file follows each.</summary>
        private readonly ImmutableHashSet<string> _starts;
        private readonly Dictionary<string, List<Frame>> _places;
        private readonly Dictionary<string, Decision> _decisions = new Dictionary<string, Decision>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _last = new Dictionary<string, HashSet<string>>();
        private readonly Dictionary<string, bool> _nullable = new Dictionary<string, bool>();
        private readonly Dictionary<string, HashSet<string>> _precede = new Dictionary<string, HashSet<string>>();
        private readonly IReadOnlyDictionary<string, ImmutableArray<string>> _allowed;

        /// <summary>One way through a choice: what it is called, and the symbols it reads.</summary>
        public sealed record Option(string Label, ImmutableArray<string> Symbols);

        /// <summary>A plain BNF rule: one production, or one choice nested in it.</summary>
        public sealed record Rule(string Choice, ImmutableArray<Option> Options);

        private GrammarAnalysis(
            IReadOnlyDictionary<string, GrammarNode> productions,
            IReadOnlyCollection<string> starts,
            IEnumerable<string> syntactic,
            IReadOnlyDictionary<string, string> terminals,
            int k,
            IReadOnlyDictionary<string, ImmutableArray<string>>? allowed)
        {
            K = k;
            _allowed = allowed ?? ImmutableDictionary<string, ImmutableArray<string>>.Empty;
            _rules = Desugar(productions, syntactic.Where(productions.ContainsKey).OrderBy(n => n, StringComparer.Ordinal), terminals);
            _byName = _rules.ToDictionary(r => r.Key, r => r.Value);
            _starts = starts.ToImmutableHashSet(StringComparer.Ordinal);
            _places = Places();
            LastAndNullable();
            Precede(starts);
        }

        /// <summary>The most tokens the analysis reads ahead to tell the options of a choice apart.</summary>
        public int K { get; }

        /// <param name="productions">Every production of the grammar.</param>
        /// <param name="starts">The productions a whole input can be.</param>
        /// <param name="syntactic">The productions to analyse: those reachable from <paramref name="starts"/>.</param>
        /// <param name="terminals">Lexical productions the syntactic ones refer to, and the token each stands for.</param>
        /// <param name="k">How many tokens a parser may look ahead.</param>
        /// <param name="allowed">
        /// The keywords a terminal stands for too, by KeywordsAllowedAs, as the grammar quotes them:
        /// where the terminal can be read, so can each of them, which a choice tells apart.
        /// </param>
        public static GrammarAnalysis Analyze(
            IReadOnlyDictionary<string, GrammarNode> productions,
            IReadOnlyCollection<string> starts,
            IEnumerable<string> syntactic,
            IReadOnlyDictionary<string, string> terminals,
            int k,
            IReadOnlyDictionary<string, ImmutableArray<string>>? allowed = null) =>
            new GrammarAnalysis(productions, starts, syntactic, terminals, k, allowed);

        /// <summary>The choices whose options the next k tokens can't tell apart.</summary>
        public ImmutableArray<LookaheadConflict> Conflicts() =>
            _rules.Where(r => r.Value.Options.Length > 1).SelectMany(r => Decide(r.Key).Conflicts).ToImmutableArray();

        // ------------------------------------------------------------ queries

        public Rule RuleNamed(string name) => _byName[name];

        /// <summary>Whether the symbol is a token, as opposed to a rule.</summary>
        public bool IsTerminal(string symbol) => !_byName.ContainsKey(symbol);

        /// <summary>The rule an alternative, optional part or repetition became.</summary>
        public string RuleOf(GrammarNode choice) => _ruleOf[choice.Value!];

        /// <summary>The BNF symbols a node of a production reads.</summary>
        public ImmutableArray<string> SymbolsOf(GrammarNode node) => _symbolsOf[node.Value!];

        /// <summary>
        /// How a parser tells option <paramref name="option"/> of <paramref name="rule"/> from the
        /// rule's other options: by the next token, and where another option can start with it
        /// too, by the token after it, up to <see cref="K"/> tokens.
        /// </summary>
        public ImmutableArray<Test> Predict(string rule, int option) => Decide(rule).Tests[option];

        /// <summary>The tokens that can start <paramref name="symbols"/>, with the empty string when they can read no token.</summary>
        public HashSet<string> FirstOf(IEnumerable<string> symbols) =>
            Sequences(Close(new[] { new Frame(symbols.ToImmutableArray(), 0, null, null) }), 1);

        /// <summary>
        /// The sequences of up to <paramref name="depth"/> tokens that can come next when
        /// <paramref name="symbols"/> are left to read in <paramref name="rule"/>, what follows the rule included.
        /// </summary>
        public HashSet<string> FollowOf(IEnumerable<string> symbols, string rule, int depth = 1) =>
            Sequences(Close(new[] { new Frame(symbols.ToImmutableArray(), 0, rule, null) }), depth);

        /// <summary>The tokens that can come right before the rule: a token, or <see cref="StartOfFile"/>.</summary>
        public IReadOnlyCollection<string> PrecedeOf(string rule) => _precede[rule];

        /// <summary>The tokens that can end <paramref name="symbols"/>, and whether they can be empty.</summary>
        public (HashSet<string> Last, bool Nullable) LastOf(IEnumerable<string> symbols)
        {
            var last = new HashSet<string>(StringComparer.Ordinal);
            foreach (var symbol in symbols.Reverse())
            {
                if (IsTerminal(symbol))
                {
                    last.Add(symbol);
                    return (last, false);
                }

                last.UnionWith(_last[symbol]);
                if (!_nullable[symbol])
                {
                    return (last, false);
                }
            }

            return (last, true);
        }

        /// <summary>The tokens of a sequence, as the analysis joined them.</summary>
        public static ImmutableArray<string> Split(string sequence) =>
            sequence.Length == 0 ? ImmutableArray<string>.Empty : sequence.Split(Separator).ToImmutableArray();

        // ------------------------------------------------------------ EBNF to BNF

        /// <summary>
        /// Turns each production into BNF rules. A nested alternative, an optional part and a
        /// repetition each become a rule named after the production with a '#' and a number.
        /// </summary>
        private List<KeyValuePair<string, Rule>> Desugar(
            IReadOnlyDictionary<string, GrammarNode> productions,
            IEnumerable<string> names,
            IReadOnlyDictionary<string, string> terminals)
        {
            var rules = new List<KeyValuePair<string, Rule>>();
            foreach (var production in names)
            {
                var fresh = 0;

                ImmutableArray<string> Symbols(GrammarNode node)
                {
                    var symbols = Read(node);
                    _symbolsOf[node.Value!] = symbols;
                    return symbols;
                }

                ImmutableArray<string> Read(GrammarNode node)
                {
                    switch (node)
                    {
                        case Sequence s:
                            return s.Items.SelectMany(i => Symbols(i)).ToImmutableArray();
                        case Literal l:
                            return ImmutableArray.Create(Render(l));
                        case Reference r:
                            return ImmutableArray.Create(terminals.TryGetValue(r.Name, out var token) ? token : r.Name);
                        case Alternatives a:
                            return ImmutableArray.Create(Add(
                                a,
                                $"{production}, in {Render(a)}",
                                a.Options.Select(o => new Option(Render(o), Symbols(o)))));
                        case Optional o:
                            return ImmutableArray.Create(Add(
                                o,
                                $"{production}, at {Render(o)}",
                                new[] { new Option(Render(o.Item), Symbols(o.Item)), new Option("what follows", ImmutableArray<string>.Empty) }));
                        case Repeat r:
                        {
                            var item = Symbols(r.Item);
                            var name = $"{production}#{++fresh}";
                            _ruleOf[r] = name;
                            rules.Add(new KeyValuePair<string, Rule>(name, new Rule(
                                $"{production}, at {Render(r)}",
                                ImmutableArray.Create(new Option(Render(r.Item), item.Add(name)), new Option("what follows", ImmutableArray<string>.Empty)))));
                            return r.AtLeastOnce ? item.Add(name) : ImmutableArray.Create(name);
                        }

                        case CharacterClass c:
                            throw new GrammarException($"character class {c.Text} in a syntactic production");

                        case Except e:
                            throw new GrammarException($"'-' in the syntactic production {production}, at {Render(e)}; only a lexical production can exclude");
                    }

                    throw new InvalidOperationException();
                }

                string Add(object node, string choice, IEnumerable<Option> options)
                {
                    var name = $"{production}#{++fresh}";
                    _ruleOf[node] = name;
                    rules.Add(new KeyValuePair<string, Rule>(name, new Rule(choice, options.ToImmutableArray())));
                    return name;
                }

                var body = productions[production];
                ImmutableArray<Option> top;
                if (body.Value is Alternatives alternatives)
                {
                    top = alternatives.Options.Select(o => new Option(Render(o), Symbols(o))).ToImmutableArray();
                    _ruleOf[alternatives] = production;
                }
                else
                {
                    top = ImmutableArray.Create(new Option(Render(body), Symbols(body)));
                }

                rules.Add(new KeyValuePair<string, Rule>(production, new Rule(production, top)));
            }

            return rules;
        }

        // ------------------------------------------------------------ reading ahead

        // The analysis reads ahead as a parser does, a token at a time, from places in the
        // grammar. A place is a frame: the symbols of an option left to read, and the frame to go
        // back to once they are read. When the outermost frame of a rule is read, reading goes on
        // after every place the rule stands in the grammar, which is what strong LL means.

        /// <summary>
        /// A test of the token at one depth. When it is <see cref="Token"/>, the option is taken
        /// if <see cref="Then"/> is empty, or else if one of <see cref="Then"/> passes at the next depth.
        /// </summary>
        public sealed record Test(string Token, ImmutableArray<Test> Then);

        /// <summary>The tests of each option of a choice, and the options its tests can't tell apart.</summary>
        private sealed record Decision(ImmutableArray<ImmutableArray<Test>> Tests, ImmutableArray<LookaheadConflict> Conflicts);

        /// <summary>The most places the analysis reads from to decide one choice; past it, what still starts alike is a conflict.</summary>
        private const int Budget = 10000;

        /// <summary>
        /// The symbols of an option left to read, from <see cref="Index"/>, and the frame to go
        /// back to after them, <see cref="Below"/>. After the outermost frame comes what follows
        /// <see cref="Rule"/>, or nothing when it is null. Two frames are equal when they read
        /// the same from here on, whichever option they come from.
        /// </summary>
        private sealed class Frame : IEquatable<Frame>
        {
            private readonly int _hash;

            public Frame(ImmutableArray<string> symbols, int index, string? rule, Frame? below)
            {
                Symbols = symbols;
                Index = index;
                Rule = rule;
                Below = below;
                var hash = rule == null ? 0 : StringComparer.Ordinal.GetHashCode(rule);
                for (var i = index; i < symbols.Length; i++)
                {
                    hash = unchecked((hash * 31) + StringComparer.Ordinal.GetHashCode(symbols[i]));
                }

                _hash = unchecked((hash * 31) + (below?._hash ?? 0));
            }

            public ImmutableArray<string> Symbols { get; }

            public int Index { get; }

            /// <summary>The rule whose option this is.</summary>
            public string? Rule { get; }

            public Frame? Below { get; }

            public bool IsRead => Index == Symbols.Length;

            /// <summary>The symbol to read next.</summary>
            public string Next => Symbols[Index];

            /// <summary>The frame after reading <see cref="Next"/>.</summary>
            public Frame Advance() => new Frame(Symbols, Index + 1, Rule, Below);

            public bool Equals(Frame? other)
            {
                if (ReferenceEquals(this, other))
                {
                    return true;
                }

                var left = Symbols.Length - Index;
                if (other is null || _hash != other._hash || Rule != other.Rule || left != other.Symbols.Length - other.Index)
                {
                    return false;
                }

                for (var i = 0; i < left; i++)
                {
                    if (!string.Equals(Symbols[Index + i], other.Symbols[other.Index + i], StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                return Below is null ? other.Below is null : Below.Equals(other.Below);
            }

            public override bool Equals(object? obj) => Equals(obj as Frame);

            public override int GetHashCode() => _hash;
        }

        /// <summary>
        /// Where reading can be before it reads another token: at a token in one of
        /// <see cref="AtToken"/>, at the end of what it was asked to read (<see cref="Ends"/>),
        /// or at the end of the file.
        /// </summary>
        private sealed class Reach
        {
            public Reach(HashSet<Frame> atToken, bool ends, bool endOfFile)
            {
                AtToken = atToken;
                Ends = ends;
                EndOfFile = endOfFile;
            }

            public HashSet<Frame> AtToken { get; }

            public bool Ends { get; }

            public bool EndOfFile { get; }

            /// <summary>Whether reading from here reads the same as from <paramref name="other"/>, however far it goes.</summary>
            public bool SameAs(Reach other) => Ends == other.Ends && EndOfFile == other.EndOfFile && AtToken.SetEquals(other.AtToken);
        }

        /// <summary>The frames that read what comes after each place a rule stands in an option.</summary>
        private Dictionary<string, List<Frame>> Places()
        {
            var places = _rules.ToDictionary(r => r.Key, _ => new List<Frame>(), StringComparer.Ordinal);
            foreach (var pair in _rules)
            {
                foreach (var option in pair.Value.Options)
                {
                    for (var i = 0; i < option.Symbols.Length; i++)
                    {
                        if (places.TryGetValue(option.Symbols[i], out var after))
                        {
                            after.Add(new Frame(option.Symbols, i + 1, pair.Key, null));
                        }
                    }
                }
            }

            return places;
        }

        /// <summary>
        /// Where reading can be from <paramref name="frames"/> before it reads another token. A
        /// rule entered again before a token is read is left recursion, which can start with no
        /// token the first entry can't, so reading doesn't enter it again.
        /// </summary>
        private Reach Close(IEnumerable<Frame> frames)
        {
            var atToken = new HashSet<Frame>();
            var ends = false;
            var endOfFile = false;
            var seen = new HashSet<(Frame, int)>();

            // Entered: how many frames on top of the stack were entered since the last token.
            var todo = new Stack<(Frame Frame, int Entered)>();
            foreach (var frame in frames)
            {
                todo.Push((frame, 0));
            }

            while (todo.Count > 0)
            {
                var (frame, entered) = todo.Pop();
                if (!seen.Add((frame, entered)))
                {
                    continue;
                }

                if (frame.IsRead)
                {
                    if (frame.Below is { } below)
                    {
                        todo.Push((below, Math.Max(entered - 1, 0)));
                    }
                    else if (frame.Rule is not { } rule)
                    {
                        ends = true;
                    }
                    else
                    {
                        endOfFile |= _starts.Contains(rule);
                        foreach (var place in _places[rule])
                        {
                            todo.Push((place, 0));
                        }
                    }

                    continue;
                }

                var symbol = frame.Next;
                if (IsTerminal(symbol))
                {
                    atToken.Add(frame);
                    continue;
                }

                if (Entered(frame, entered, symbol))
                {
                    continue;
                }

                var after = frame.Advance();
                foreach (var option in _byName[symbol].Options)
                {
                    todo.Push((new Frame(option.Symbols, 0, symbol, after), entered + 1));
                }
            }

            return new Reach(atToken, ends, endOfFile);
        }

        /// <summary>Whether <paramref name="rule"/> is the rule of one of the top <paramref name="entered"/> frames from <paramref name="frame"/> down.</summary>
        private static bool Entered(Frame frame, int entered, string rule)
        {
            for (Frame? f = frame; entered > 0 && f != null; f = f.Below, entered--)
            {
                if (f.Rule == rule)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The tokens reading can read next from <paramref name="reach"/>, in order, each with the
        /// frames after it. With <paramref name="keywords"/>, a terminal a keyword stands for reads
        /// that keyword too, as a choice must tell it from the keyword's own place. The tokens a
        /// frame reads as themselves, not as a terminal they stand for, go in <paramref name="direct"/>.
        /// </summary>
        private SortedDictionary<string, List<Frame>> Step(Reach reach, bool keywords = false, HashSet<string>? direct = null)
        {
            var next = new SortedDictionary<string, List<Frame>>(StringComparer.Ordinal);
            void Add(string token, Frame after)
            {
                if (!next.TryGetValue(token, out var frames))
                {
                    next[token] = frames = new List<Frame>();
                }

                if (!frames.Contains(after))
                {
                    frames.Add(after);
                }
            }

            foreach (var frame in reach.AtToken)
            {
                var after = frame.Advance();
                Add(frame.Next, after);
                direct?.Add(frame.Next);
                // A KeywordsAllowedAs terminal everywhere, or inside the production the frame reads.
                if (keywords
                    && (_allowed.TryGetValue(frame.Next, out var stands)
                        || (frame.Rule != null && _allowed.TryGetValue(ScopedKey(frame.Rule.Split('#')[0], frame.Next), out stands))))
                {
                    foreach (var keyword in stands)
                    {
                        Add(keyword, after);
                    }
                }
            }

            return next;
        }

        /// <summary>The key of the keywords <paramref name="terminal"/> stands for inside <paramref name="production"/> only, by a KeywordsAllowedAs production.</summary>
        public static string ScopedKey(string production, string terminal) => production + ">" + terminal;

        /// <summary>The token sequences reading can start with from <paramref name="reach"/>, cut to <paramref name="depth"/> tokens.</summary>
        private HashSet<string> Sequences(Reach reach, int depth)
        {
            var sequences = new HashSet<string>(StringComparer.Ordinal);
            Collect(reach, "", depth, sequences);
            return sequences;
        }

        private void Collect(Reach reach, string prefix, int depth, HashSet<string> into)
        {
            if (depth == 0)
            {
                into.Add(prefix);
                return;
            }

            if (reach.Ends)
            {
                into.Add(prefix);
            }

            if (reach.EndOfFile)
            {
                into.Add(Join(prefix, EndOfFile));
            }

            foreach (var pair in Step(reach))
            {
                Collect(Close(pair.Value), Join(prefix, pair.Key), depth - 1, into);
            }
        }

        private static string Join(string prefix, string token) => prefix.Length == 0 ? token : prefix + Separator + token;

        /// <summary>How the parser chooses an option of <paramref name="rule"/>, worked out once.</summary>
        private Decision Decide(string rule)
        {
            if (_decisions.TryGetValue(rule, out var decision))
            {
                return decision;
            }

            var options = _byName[rule].Options;
            var reaches = new Dictionary<int, Reach>();
            var members = new Dictionary<int, ImmutableArray<int>>();
            for (var i = 0; i < options.Length; i++)
            {
                reaches[i] = Close(new[] { new Frame(options[i].Symbols, 0, rule, null) });
                members[i] = ImmutableArray.Create(i);
            }

            var shared = new Dictionary<(int, int), HashSet<string>>();
            var budget = Budget;
            var tests = Explore(reaches, members, 0, "", shared, ref budget, prefer: false);
            if (shared.Count > 0 && _allowed.Count > 0)
            {
                // Undecided: where a keyword stands for a terminal too, the options that read it
                // as itself take it, which decides a catch-all beside keyed options. A choice that
                // is decided without it is left as it is, and what this leaves undecided is reported.
                shared = new Dictionary<(int, int), HashSet<string>>();
                budget = Budget;
                tests = Explore(reaches, members, 0, "", shared, ref budget, prefer: true);
            }

            var conflicts = shared
                .OrderBy(p => p.Key.Item1)
                .ThenBy(p => p.Key.Item2)
                .Select(p => new LookaheadConflict(
                    _byName[rule].Choice,
                    options[p.Key.Item1].Label,
                    options[p.Key.Item2].Label,
                    p.Value.OrderBy(s => s, StringComparer.Ordinal).Select(s => string.Join(" ", Split(s))).ToImmutableArray()))
                .ToImmutableArray();
            decision = new Decision(Enumerable.Range(0, options.Length).Select(i => tests[i]).ToImmutableArray(), conflicts);
            _decisions[rule] = decision;
            return decision;
        }

        /// <summary>
        /// The tests at <paramref name="depth"/>, after <paramref name="prefix"/>, of each option
        /// <paramref name="reaches"/> has a place for. Such an option stands for the options
        /// <paramref name="members"/> gives it, which read the same from here on. Where options
        /// start alike for K tokens, or read the same from some token on, the sequences go in
        /// <paramref name="shared"/> under each pair of them.
        /// </summary>
        private Dictionary<int, ImmutableArray<Test>> Explore(
            Dictionary<int, Reach> reaches,
            Dictionary<int, ImmutableArray<int>> members,
            int depth,
            string prefix,
            Dictionary<(int, int), HashSet<string>> shared,
            ref int budget,
            bool prefer)
        {
            budget--;
            var direct = new Dictionary<int, HashSet<string>>();
            var steps = reaches.ToDictionary(p => p.Key, p => Step(p.Value, keywords: true, direct: direct[p.Key] = new HashSet<string>(StringComparer.Ordinal)));
            var tokens = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var pair in reaches)
            {
                tokens.UnionWith(steps[pair.Key].Keys);
                if (pair.Value.EndOfFile)
                {
                    tokens.Add(EndOfFile);
                }
            }

            var tests = reaches.Keys.ToDictionary(i => i, _ => ImmutableArray.CreateBuilder<Test>());
            foreach (var token in tokens)
            {
                var sequence = Join(prefix, token);
                var alive = reaches.Keys
                    .Where(i => token == EndOfFile ? reaches[i].EndOfFile : steps[i].ContainsKey(token))
                    .OrderBy(i => i)
                    .ToList();
                if (prefer && alive.Any(i => direct[i].Contains(token)))
                {
                    // An option that reads the keyword as itself takes it from those that read it only as a terminal.
                    alive = alive.Where(i => direct[i].Contains(token)).ToList();
                }

                if (alive.Count > 1 && token != EndOfFile && depth + 1 < K && budget > 0)
                {
                    // Options that read the same after this token can't be told apart however
                    // far the parser looks, so one goes on for them all.
                    var after = new Dictionary<int, Reach>();
                    var stands = new Dictionary<int, ImmutableArray<int>>();
                    var standsFor = new Dictionary<int, int>();
                    foreach (var i in alive)
                    {
                        var reach = Close(steps[i][token]);
                        var same = after.Keys.Where(j => after[j].SameAs(reach)).Select(j => (int?)j).FirstOrDefault();
                        if (same is { } j)
                        {
                            Share(stands[j], members[i], sequence, shared);
                            stands[j] = stands[j].AddRange(members[i]);
                            standsFor[i] = j;
                        }
                        else
                        {
                            after[i] = reach;
                            stands[i] = members[i];
                            standsFor[i] = i;
                        }
                    }

                    if (after.Count > 1)
                    {
                        var deeper = Explore(after, stands, depth + 1, sequence, shared, ref budget, prefer);
                        foreach (var i in alive)
                        {
                            tests[i].Add(new Test(token, deeper[standsFor[i]]));
                        }

                        continue;
                    }
                }
                else
                {
                    // The token decides, or the options start alike for as far as the parser looks.
                    for (var a = 0; a < alive.Count; a++)
                    {
                        for (var b = a + 1; b < alive.Count; b++)
                        {
                            Share(members[alive[a]], members[alive[b]], sequence, shared);
                        }
                    }
                }

                foreach (var i in alive)
                {
                    tests[i].Add(new Test(token, ImmutableArray<Test>.Empty));
                }
            }

            return tests.ToDictionary(p => p.Key, p => p.Value.ToImmutable());
        }

        /// <summary>Notes that each option of <paramref name="first"/> and each of <paramref name="second"/> can start with <paramref name="sequence"/>.</summary>
        private static void Share(ImmutableArray<int> first, ImmutableArray<int> second, string sequence, Dictionary<(int, int), HashSet<string>> shared)
        {
            foreach (var x in first)
            {
                foreach (var y in second)
                {
                    var pair = (Math.Min(x, y), Math.Max(x, y));
                    if (!shared.TryGetValue(pair, out var sequences))
                    {
                        shared[pair] = sequences = new HashSet<string>(StringComparer.Ordinal);
                    }

                    sequences.Add(sequence);
                }
            }
        }

        // ------------------------------------------------------------ LAST and PRECEDE

        private void LastAndNullable()
        {
            foreach (var pair in _rules)
            {
                _last[pair.Key] = new HashSet<string>(StringComparer.Ordinal);
                _nullable[pair.Key] = false;
            }

            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var pair in _rules)
                {
                    foreach (var option in pair.Value.Options)
                    {
                        var (last, nullable) = LastOf(option.Symbols);
                        foreach (var token in last)
                        {
                            changed |= _last[pair.Key].Add(token);
                        }

                        if (nullable && !_nullable[pair.Key])
                        {
                            _nullable[pair.Key] = true;
                            changed = true;
                        }
                    }
                }
            }
        }

        private void Precede(IEnumerable<string> starts)
        {
            foreach (var pair in _rules)
            {
                _precede[pair.Key] = new HashSet<string>(StringComparer.Ordinal);
            }

            foreach (var start in starts)
            {
                _precede[start].Add(StartOfFile);
            }

            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var pair in _rules)
                {
                    foreach (var option in pair.Value.Options)
                    {
                        for (var i = 0; i < option.Symbols.Length; i++)
                        {
                            if (IsTerminal(option.Symbols[i]))
                            {
                                continue;
                            }

                            var (before, nullable) = LastOf(option.Symbols.Take(i));
                            if (nullable)
                            {
                                before.UnionWith(_precede[pair.Key]);
                            }

                            foreach (var token in before)
                            {
                                changed |= _precede[option.Symbols[i]].Add(token);
                            }
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------ rendering

        /// <summary>The node as the grammar writes it, with parentheses only where they are needed.</summary>
        public static string Render(GrammarNode node) => Render(node, 0);

        private static string Render(GrammarNode node, int context)
        {
            // Binding strength: alternatives 0, an exception 1, sequence 2, a postfix 3, everything else 4.
            var (text, strength) = node switch
            {
                Alternatives a => (string.Join(" | ", a.Options.Select(o => Render(o, 1))), 0),
                Except e => (Render(e.Item, 2) + " - " + Render(e.Excluded, 2), 1),
                Sequence { Items.Length: 1 } s => (Render(s.Items[0], context), 4),
                Sequence s => (string.Join(" ", s.Items.Select(i => Render(i, 3))), 2),
                Optional o => (Render(o.Item, 4) + "?", 3),
                Repeat r => (Render(r.Item, 4) + (r.AtLeastOnce ? "+" : "*"), 3),
                Literal l => ($"'{l.Text}'", 4),
                Reference r => (r.Name, 4),
                CharacterClass c => (c.Text, 4),
            };
            return strength < context ? $"( {text} )" : text;
        }

        internal sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();

            public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
