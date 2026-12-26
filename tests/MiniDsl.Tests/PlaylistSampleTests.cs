using System.Linq;
using Playlists;
using static Playlists.PlaylistParser;

namespace MiniDsl.Tests
{
    /// <summary>The Playlist sample, whose structure is a JSON Schema and whose expressions are a grammar.</summary>
    public class PlaylistSampleTests
    {
        private const string Show = "show: {title: name}\n";

        /// <summary>Each branch, chosen by the value's shape, and a mapping's by its keys, in any order.</summary>
        [Theory]
        [InlineData("{current: week}", "Units { Count = 0, Unit = Week }")]
        [InlineData("{past: 3, unit: month}", "Units { Count = -3, Unit = Month }")]
        [InlineData("{unit: month, coming: 3}", "Units { Count = 3, Unit = Month }")]
        [InlineData("{end: 2026-02-01, start: 2026-01-01}", "Between { Start = 2026-01-01, End = 2026-02-01 }")]
        [InlineData("$since", "Variable { Name = $since }")]
        [InlineData("{within: {current: day}, field: played}", "Units { Count = 0, Unit = Day }", "played")]
        [InlineData("{field: played, within: $since}", "Variable { Name = $since }", "played")]
        public void Chooses_a_branch(string added, string range, string? field = null)
        {
            var compilation = PlaylistCompiler.Compile<BoundPlaylist>($"{Show}added: {added}\n", sweep: true);
            Assert.Empty(compilation.Problems);
            var period = compilation.Value!.Added!;
            Assert.Equal((field, range), (period.Field, period.Range.Value!.ToString()));
        }

        /// <summary>One error for each mistake, worded by the branch the value was meant as.</summary>
        [Theory]
        // One branch is closest.
        [InlineData("{past: 3}", "2:1 Semantic: The key 'unit' is missing")]
        [InlineData("{past: 3, unti: month}", "2:18 Semantic: Unknown key 'unti'. Did you mean 'unit'?")]
        [InlineData("{pst: 3, unit: month}", "2:9 Semantic: Unknown key 'pst'. Did you mean 'past'?")]
        [InlineData("{comming: 3, unit: month}", "2:9 Semantic: Unknown key 'comming'. Did you mean 'coming'?")]
        [InlineData("{curent: month}", "2:9 Semantic: Unknown key 'curent'. Did you mean 'current'?")]
        [InlineData("{past: 3, unit: fortnight}", "2:24 Semantic: 'fortnight' isn't one of day, week, month")]
        [InlineData("{past: three, unit: month}", "2:15 Semantic: 'three' isn't an integer")]
        [InlineData("{past: 0, unit: month}", "2:15 Semantic: '0' must be at least 1")]
        [InlineData("{past: 3000000000, unit: month}", "2:15 Semantic: '3000000000' is too many")]
        [InlineData("{field: played, within: {past: 1}}", "2:24 Semantic: The key 'unit' is missing")]
        [InlineData("{field: played, within: {field: x, within: $since}}", "2:33 Semantic: Expected 'current', 'past', 'coming' or 'start', found 'field', 'within'")]
        // Keys of two branches.
        [InlineData("{past: 3, unit: month, start: 2026-01-01}", "2:31 Semantic: 'start' can't be used with 'past'")]
        [InlineData("{current: month, past: 3}", "2:25 Semantic: 'past' can't be used with 'current'")]
        [InlineData("{past: 3, coming: 3, unit: month}", "2:18 Semantic: 'coming' can't be used with 'past'")]
        // No branch is closest.
        [InlineData("{unit: month}", "2:9 Semantic: 'unit' needs 'past' or 'coming'")]
        [InlineData("{}", "2:1 Semantic: Expected 'current', 'past', 'coming', 'start' or 'field', found an empty mapping")]
        [InlineData("{foo: 1}", "2:9 Semantic: Expected 'current', 'past', 'coming', 'start' or 'field', found 'foo'")]
        // Another shape, or the one scalar branch.
        [InlineData("last month", "2:8 Semantic: 'last month' isn't a range: write $ and a name, or a mapping such as { past: 3, unit: month }")]
        [InlineData("[1, 2]", "2:9 Semantic: Expected a mapping or a value, found a sequence")]
        // A key with no value is as if it weren't there.
        [InlineData("", "")]
        [InlineData("{past: 3, unit: month, start: }", "")]
        [InlineData("{past: 3, unit: }", "2:18 Semantic: The key 'unit' is missing")]
        [InlineData("{past: , unit: month}", "2:17 Semantic: 'unit' needs 'past' or 'coming'")]
        public void Reports_a_mistake_once(string added, string expected) => Assert.Equal(expected, Problems($"{Show}added: {added}\n"));

        [Theory]
        [InlineData("minutes: seconds / 60", "BoundField { Name = minutes, Value = seconds / 60, By =  }")]
        [InlineData("month: {field: added, by: month}", "BoundField { Name = month, Value = added, By = Month }")]
        public void Chooses_between_a_grammar_and_a_mapping(string entry, string expected) =>
            Assert.Equal(expected, Assert.Single(PlaylistCompiler.Compile<BoundPlaylist>($"show:\n  {entry}\n", sweep: true).Value!.Show).ToString());

        [Theory]
        [InlineData("minutes: seconds /", "2:21 Syntax: Expected '-', Number, Text, Name or '(', found the end of the value")]
        [InlineData("month: {field: added}", "2:3 Semantic: The key 'by' is missing")]
        [InlineData("month: [added]", "2:11 Semantic: Expected an expression or a mapping, found a sequence")]
        public void Reports_the_branchs_own_error(string entry, string expected) => Assert.Equal(expected, Problems($"show:\n  {entry}\n"));

        [Fact]
        public void Chooses_for_each_item()
        {
            var playlist = PlaylistCompiler.Compile<BoundPlaylist>("show: {a: x, b: y}\nsort:\n  - a\n  - {field: b, direction: desc}\n  - field: a\n", sweep: true).Value!;
            Assert.Equal(new[] { new BoundSort("a", false), new BoundSort("b", true), new BoundSort("a", false) }, playlist.Sort);
            Assert.Equal("3:5 Semantic: There is no field 'c' to sort by\n4:16 Semantic: Unknown key 'dir'",
                Problems("show: {a: x}\nsort:\n  - c\n  - {field: a, dir: desc}\n"));
        }

        /// <summary>A branch that is the schema itself, with its own anyOfs, binds as a unit of its own.</summary>
        [Fact]
        public void Reads_a_playlist_in_a_playlist()
        {
            var playlist = PlaylistCompiler.Compile<BoundPlaylist>("from:\n  from: Favourites\n  added: {current: month}\n  show: {t: name}\nshow: {t: t}\n", sweep: true).Value!;
            var inner = Assert.IsType<BoundPlaylist>(playlist.From!.Value.Value);
            Assert.Equal("Favourites", Assert.IsType<SavedPlaylist>(inner.From!.Value.Value).Name);
            Assert.NotNull(inner.Added);

            Assert.Equal("2:3 Semantic: Unknown key 'shw'. Did you mean 'show'?\n3:11 Semantic: 'unit' needs 'past' or 'coming'",
                Problems("from:\n  shw: {t: name}\n  added: {unit: month}\nshow: {t: t}\n"));
        }

        /// <summary>The union holds the branch's view, and an anyOf in an anyOf is a union in a union.</summary>
        [Fact]
        public void Gives_a_union_of_the_branches()
        {
            var syntax = PlaylistCompiler.Compile($"{Show}added: {{past: 3, unit: month}}\n").Syntax;
            var range = Assert.IsType<DateRange>(syntax.Added!.Value.Value);
            var past = Assert.IsType<PastUnitsSyntax>(range.Value);
            Assert.Equal(Unit.Month, past.Unit!.Value);
            Assert.Null(PlaylistCompiler.Compile($"{Show}added: {{unit: month}}\n").Syntax.Added);
        }

        /// <summary>A mapping cut short where the YAML can't be read has that error alone.</summary>
        [Theory]
        [InlineData("added: {unit: month")]
        [InlineData("added:\n  unit: month\n bad: [")]
        public void An_unreadable_mapping_has_no_other_error(string yaml) =>
            Assert.All(PlaylistCompiler.Compile<BoundPlaylist>(Show + yaml, sweep: true).Problems, p => Assert.Equal(PlaylistLexer.Stage.Lexical, p.Stage));

        /// <summary>Every mapping of up to three of the branches' keys binds or has an error, and names each error's place.</summary>
        [Fact]
        public void Every_set_of_keys_binds_or_has_an_error()
        {
            var values = new[] { "current: day", "past: 1", "coming: 1", "unit: day", "start: a", "end: b", "field: f", "within: $w", "pst: 1", "foo: 1" };
            var sets = Enumerable.Range(0, 1 << values.Length).Select(bits => values.Where((_, i) => (bits >> i & 1) == 1).ToArray()).Where(s => s.Length <= 3).ToList();
            var valid = 0;
            foreach (var set in sets)
            {
                var yaml = $"{Show}added: {{{string.Join(", ", set)}}}\n";
                var compilation = PlaylistCompiler.Compile<BoundPlaylist>(yaml, sweep: true);
                Assert.Equal(compilation.HasErrors, compilation.Value is null);
                Assert.All(compilation.Problems, p => Assert.InRange(p.Span.End, Show.Length, yaml.Length));
                valid += compilation.HasErrors ? 0 : 1;
                if (!compilation.HasErrors)
                {
                    Assert.NotNull(compilation.Value!.Added);
                }

                for (var offset = Show.Length; offset < yaml.Length; offset++)
                {
                    PlaylistCompiler.ExpectedAt(yaml, offset);
                }
            }

            // current; past and unit; coming and unit; start and end; field and within.
            Assert.Equal(5, valid);
        }

        /// <summary>The keys of every branch the mapping's other keys allow.</summary>
        [Theory]
        [InlineData("added: {|: 1}", "'coming'", "'current'", "'end'", "'field'", "'past'", "'start'", "'unit'", "'within'")]
        [InlineData("added: {unit: month, |: 1}", "'coming'", "'past'")]
        [InlineData("added: {past: 1, |: 1}", "'unit'")]
        [InlineData("added: {past: 1, unit: |x}", "'day'", "'month'", "'week'")]
        [InlineData("from: {|: 1}", "'added'", "'from'", "'show'", "'sort'")]
        public void Gives_the_keys_that_can_come_next(string marked, params string[] expected)
        {
            var offset = marked.IndexOf('|');
            var text = marked.Remove(offset, 1).Insert(offset, marked[offset + 1] == ':' ? "z" : "");
            Assert.Equal(expected, PlaylistCompiler.ExpectedAt(text, offset).OrderBy(e => e, System.StringComparer.Ordinal));
        }

        [Theory]
        [InlineData("my-key: x", "2:3 Syntax: Expected Name, found 'my-key'")]
        [InlineData("a]: x", "2:4 Lexical: Can't read ']'")]
        public void Reports_a_key_that_isnt_a_name(string entry, string expected) => Assert.Equal(expected, Problems($"show:\n  {entry}\n"));

        [Fact]
        public void One_tree_holds_the_schemas_nodes_and_the_grammars()
        {
            var entry = Assert.Single(PlaylistCompiler.Compile("show: {minutes: seconds / 60}\n").Syntax.Show);
            Assert.Equal("minutes", entry.Name!.Text);
            Assert.IsType<ExpressionOperationSyntax>(Assert.IsType<ExpressionSyntax>(entry.Value!.Value.Value).Choice!.Value.Value);
        }

        [Fact]
        public void Gives_what_can_come_next_in_an_expression()
        {
            var expected = PlaylistCompiler.ExpectedAt("show: {a: 1 + x}\n", "show: {a: 1 + ".Length);
            Assert.Equal(new[] { "'('", "'-'", "Name", "Number", "Text" }, expected.OrderBy(e => e, System.StringComparer.Ordinal));
        }

        private static string Problems(string yaml) =>
            string.Join("\n", PlaylistCompiler.Compile<BoundPlaylist>(yaml, sweep: true).Problems.Select(p =>
            {
                var before = yaml.Substring(0, p.Span.Start);
                return $"{before.Count(c => c == '\n') + 1}:{p.Span.Start - before.LastIndexOf('\n')} {p.Stage}: {p.Message}";
            }));
    }
}
