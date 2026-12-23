using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using MiniDsl.LanguageServer.Features;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace MiniDsl.LanguageServer.Tests
{
    /// <summary>
    /// A host classifies keywords as it classifies named terminals: by the token and the nodes
    /// that hold it. Here 'base' is a word of the verb line and a test, as in Nosfy's rules.
    /// </summary>
    public class KeywordClassTests
    {
        private const string Text = "require base x\nbase y\non a, b";

        private static readonly DslLanguage Roles = GeneratedLanguage.Create(typeof(RolesCompiler), "roles", text => RolesCompiler.Compile<string>(text, sweep: true));

        [Fact]
        public void A_keyword_is_a_keyword_when_the_host_gives_none()
        {
            Assert.Equal(
                new[] { "0:0 keyword", "0:8 keyword", "0:13 variable", "1:0 keyword", "1:5 variable", "2:0 keyword", "2:3 variable", "2:4 operator", "2:6 variable" },
                Show(Roles));
        }

        [Fact]
        public void A_keyword_gets_the_class_the_host_gives_from_its_parent()
        {
            var language = Roles with
            {
                Classify = (token, path) => token.Kind == "Keyword" && path[^1].Kind == "BaseTest" ? (TokenClass)SemanticTokenType.Type : null,
            };

            // The 'base' of the test is a type; the 'base' of the verb line stays a keyword.
            Assert.Equal(
                new[] { "0:0 keyword", "0:8 keyword", "0:13 variable", "1:0 type", "1:5 variable", "2:0 keyword", "2:3 variable", "2:4 operator", "2:6 variable" },
                Show(language));
        }

        [Fact]
        public void Classify_gets_keywords_and_named_terminals_with_their_parents()
        {
            var seen = new List<string>();
            var language = Roles with
            {
                Classify = (token, path) =>
                {
                    seen.Add($"{token.Kind} {token.Text} in {string.Join("/", path.Select(n => n.Kind))}");
                    return null;
                },
            };

            Highlighting.Of(Document.Compile(language, Text));

            // The ',' is punctuation, which doesn't reach it.
            Assert.Equal(
                new[]
                {
                    "Keyword require in Rule/Verb", "Keyword base in Rule/Verb", "Name x in Rule/Verb",
                    "Keyword base in Rule/Test/BaseTest", "Name y in Rule/Test/BaseTest",
                    "Keyword on in Rule/Test/OnTest", "Name a in Rule/Test/OnTest", "Name b in Rule/Test/OnTest",
                },
                seen);
        }

        [Fact]
        public void The_legend_has_every_standard_token_type()
        {
            var standard = new[]
            {
                "namespace", "type", "class", "enum", "interface", "struct", "typeParameter", "parameter", "variable", "property",
                "enumMember", "event", "function", "method", "macro", "keyword", "modifier", "comment", "string", "number", "regexp",
                "operator", "decorator", "label",
            };

            var types = Highlighting.Legend.TokenTypes.Select(t => t.ToString()).ToList();

            Assert.Empty(standard.Except(types));
            Assert.Equal(types.Count, types.Distinct().Count());
        }

        [Fact]
        public void A_keyword_class_is_encoded_by_its_place_in_the_legend()
        {
            var language = Roles with
            {
                Classify = (token, _) => token.Text == "on" ? (TokenClass)new SemanticTokenType("decorator") : null,
            };

            var data = Highlighting.Encode(Highlighting.Of(Document.Compile(language, "require base x\non a")));
            var types = Highlighting.Legend.TokenTypes.Select(t => t.ToString()).ToList();

            // The fourth highlight, 'on', has its type fourth of five numbers.
            Assert.Equal(types.IndexOf("decorator"), data[3 * 5 + 3]);
        }

        private static IEnumerable<string> Show(DslLanguage language) =>
            Highlighting.Of(Document.Compile(language, Text)).Select(h => $"{h.Line}:{h.Character} {h.Class.Type}");
    }

    [GeneratedLexer("roles.ebnf", Terminals = new[] { "Name", "NEWLINE" })]
    public static partial class RolesLexer
    {
    }

    [GeneratedParser(typeof(RolesLexer))]
    public static partial class RolesParser
    {
        private static partial string? ExpectedLabel(Expectation at) => null;

        private static partial string? FoundLabel(RolesLexer.Token token) => null;
    }

    [GeneratedCompiler(typeof(RolesParser), Binds = typeof(string), BindingUnits = new[] { "Rule" })]
    public static partial class RolesCompiler
    {
        private static partial Bound<string> Process(BindingUnit unit, Binding binding) => Bound<string>.Of("");
    }
}
