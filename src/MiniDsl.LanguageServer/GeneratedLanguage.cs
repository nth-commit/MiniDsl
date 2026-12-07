using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace MiniDsl.LanguageServer
{
    /// <summary>
    /// Reads what a <c>[GeneratedCompiler]</c> class writes, by reflection: each class has types of
    /// its own (Node, Token, Problem, Compilation), which share their shape but no interface. The
    /// server reads them into <see cref="SyntaxNode"/>, <see cref="TextProblem"/> and
    /// <see cref="TextReference"/>.
    /// </summary>
    public static class GeneratedLanguage
    {
        /// <summary>
        /// The language a <c>[GeneratedCompiler]</c> class compiles. <paramref name="compile"/> calls
        /// its <c>Compile&lt;T&gt;(text, …, sweep: true)</c>; the sections and <c>ExpectedAt</c> come
        /// from the class.
        /// </summary>
        public static DslLanguage Create(Type grammar, string id, Func<string, object> compile)
        {
            var expectedAt = grammar.GetMethod("ExpectedAt", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string), typeof(int) })
                ?? throw new ArgumentException($"{grammar.Name} has no ExpectedAt(string, int): it needs [GeneratedCompiler] from this MiniDsl.", nameof(grammar));
            return new DslLanguage
            {
                Id = id,
                Analyze = text => Read(compile(text)),
                ExpectedAt = (text, offset) => (IReadOnlyList<string>)expectedAt.Invoke(null, new object[] { text, offset })!,
                Sections = SectionsOf(grammar),
            };
        }

        /// <summary>The productions <c>[GeneratedCompiler]</c>'s <c>Sections</c> names; the attribute is internal to each assembly, so it is found by name.</summary>
        public static ImmutableHashSet<string> SectionsOf(Type grammar)
        {
            var attribute = grammar.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == "MiniDsl.GeneratedCompilerAttribute");
            var sections = attribute?.NamedArguments.FirstOrDefault(a => a.MemberName == "Sections").TypedValue.Value;
            // CoreCLR gives an array argument as typed arguments; Mono, as on WebAssembly, gives the array itself.
            return sections switch
            {
                IEnumerable<CustomAttributeTypedArgument> names => names.Select(n => (string)n.Value!).ToImmutableHashSet(StringComparer.Ordinal),
                IEnumerable<string> names => names.ToImmutableHashSet(StringComparer.Ordinal),
                _ => ImmutableHashSet<string>.Empty,
            };
        }

        /// <summary>A generated <c>Compilation&lt;T&gt;</c>, read: its tree, problems and references.</summary>
        public static DocumentAnalysis Read(object compilation)
        {
            var nodes = new Dictionary<object, SyntaxNode>(ReferenceEqualityComparer.Instance);
            var view = Get(compilation, "Syntax")!;
            var root = (SyntaxNode)ReadElement(Get(view, "Node")!, nodes);
            var problems = Items(compilation, "Problems").Select(p => new TextProblem(
                Get(p, "Stage")!.ToString()!,
                ReadSpan(Get(p, "Span")!),
                (string)Get(p, "Message")!,
                (bool)Get(p, "IsError")!,
                (string?)Get(p, "Code"))).ToImmutableArray();
            var references = Items(compilation, "References")
                .Select(r => nodes.TryGetValue(Get(r, "Target")!, out var target) ? new TextReference(ReadSpan(Get(r, "Span")!), target) : null)
                .OfType<TextReference>()
                .ToImmutableArray();
            return new DocumentAnalysis(root, problems, references);
        }

        private static SyntaxElement ReadElement(object element, Dictionary<object, SyntaxNode> nodes)
        {
            if (Has(element, "Children"))
            {
                var children = Items(element, "Children").Select(c => ReadElement(c, nodes)).ToImmutableArray();
                var node = new SyntaxNode(Get(element, "Kind")!.ToString()!, ReadSpan(Get(element, "Span")!), children);
                nodes[element] = node;
                return node;
            }

            var token = Get(element, "Token")!;
            return new SyntaxToken(Get(token, "Kind")!.ToString()!, (string?)Get(element, "Terminal"), (string)Get(token, "Text")!, ReadSpan(Get(token, "Span")!));
        }

        private static TextSpan ReadSpan(object span) => new((int)Get(span, "Start")!, (int)Get(span, "Length")!);

        private static IEnumerable<object> Items(object owner, string property) =>
            Has(owner, property) ? ((IEnumerable)Get(owner, property)!).Cast<object>() : Enumerable.Empty<object>();

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, string), PropertyInfo?> Properties = new();

        private static PropertyInfo? Property(object owner, string name) =>
            Properties.GetOrAdd((owner.GetType(), name), key => key.Item1.GetProperty(key.Item2, BindingFlags.Public | BindingFlags.Instance));

        private static bool Has(object owner, string name) => Property(owner, name) != null;

        private static object? Get(object owner, string name) =>
            (Property(owner, name) ?? throw new InvalidOperationException($"{owner.GetType().Name} has no {name}")).GetValue(owner);
    }
}
