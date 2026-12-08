using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace MiniDsl.LanguageServer
{
    /// <summary>
    /// Reads what a <c>[GeneratedCompiler]</c> class writes. Its problems and spans are
    /// MiniDsl.Runtime's <see cref="Problem"/> and <see cref="Span"/>. Its tree and compilation are
    /// types of each language's own (Node, Token, Compilation), which share their shape but no
    /// interface, so the server reads them by reflection. It reads them into
    /// <see cref="SyntaxNode"/>, <see cref="TextProblem"/> and <see cref="TextReference"/>.
    /// </summary>
    public static class GeneratedLanguage
    {
        /// <summary>
        /// The language a <c>[GeneratedCompiler]</c> class compiles. <paramref name="compile"/> calls
        /// its <c>Compile&lt;T&gt;(text, …, sweep: true)</c>; the binding units and <c>ExpectedAt</c> come
        /// from the class.
        /// </summary>
        public static DslLanguage Create(Type compiler, string id, Func<string, object> compile)
        {
            if (compiler.GetCustomAttribute<GeneratedCompilerAttribute>() is not { } attribute)
            {
                throw new ArgumentException($"{compiler.Name} isn't a [GeneratedCompiler] class.", nameof(compiler));
            }

            var expectedAt = compiler.GetMethod("ExpectedAt", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string), typeof(int) })
                ?? throw new ArgumentException($"{compiler.Name} has no ExpectedAt(string, int): it needs [GeneratedCompiler] from this MiniDsl.", nameof(compiler));
            return new DslLanguage
            {
                Id = id,
                Analyze = text => Read(compile(text)),
                ExpectedAt = (text, offset) => (IReadOnlyList<string>)expectedAt.Invoke(null, new object[] { text, offset })!,
                BindingUnits = (attribute.BindingUnits ?? Array.Empty<string>()).ToImmutableHashSet(StringComparer.Ordinal),
            };
        }

        /// <summary>A generated <c>Compilation&lt;T&gt;</c>, read: its tree, problems and references.</summary>
        public static DocumentAnalysis Read(object compilation)
        {
            var nodes = new Dictionary<object, SyntaxNode>(ReferenceEqualityComparer.Instance);
            var view = Get(compilation, "Syntax")!;
            var root = (SyntaxNode)ReadElement(Get(view, "Node")!, nodes);
            var problems = ((IReadOnlyList<Problem>)Get(compilation, "Problems")!)
                .Select(p => new TextProblem(p.Stage.ToString(), ReadSpan(p.Span), p.Message, p.IsError, p.Code))
                .ToImmutableArray();
            var references = Items(compilation, "References")
                .Select(r => nodes.TryGetValue(Get(Get(r, "Target")!, "Node")!, out var target) ? new TextReference(ReadSpan(Get(r, "Span")!), target) : null)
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

        private static TextSpan ReadSpan(object span) => ReadSpan((Span)span);

        private static TextSpan ReadSpan(Span span) => new(span.Start, span.Length);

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
