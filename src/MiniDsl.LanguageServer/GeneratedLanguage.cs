using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace MiniDsl.LanguageServer
{
    /// <summary>
    /// Reads what a <c>[GeneratedCompiler]</c> class writes. Its tree, compilation, problems and
    /// spans are types of each language's own (Node, Token, Compilation, Problem, Span), which
    /// share their shape but no interface, so the server reads them by reflection. It reads them
    /// into <see cref="SyntaxNode"/>, <see cref="TextProblem"/> and <see cref="TextReference"/>.
    /// </summary>
    public static class GeneratedLanguage
    {
        private const string CompilerAttribute = "MiniDsl.GeneratedCompilerAttribute";

        /// <summary>
        /// The language a <c>[GeneratedCompiler]</c> class compiles. <paramref name="compile"/> calls
        /// its <c>Compile&lt;T&gt;(text, …, sweep: true)</c>; the binding units and <c>ExpectedAt</c> come
        /// from the class.
        /// </summary>
        public static DslLanguage Create(Type compiler, string id, Func<string, object> compile) =>
            Create(compiler, id, compile, null);

        /// <summary>
        /// The language a <c>[GeneratedCompiler]</c> class compiles, when its parser has more than one
        /// start: <paramref name="compile"/> calls its <c>Compile&lt;T&gt;(text, fileName, …, sweep: true)</c>
        /// with the document's file name, which picks the start. Without a file name, the name is empty,
        /// which the compile rejects.
        /// </summary>
        public static DslLanguage Create(Type compiler, string id, Func<string, string, object> compile) =>
            Create(compiler, id, text => compile(text, ""), compile);

        /// <summary>
        /// The language a <c>[GeneratedCompiler]</c> class with <c>[GeneratedCompilerRoot]</c>s compiles:
        /// the server calls its generated compile with each document's file name, which picks the root
        /// by its Extension, and with <paramref name="input"/> when the compiler has an Input. With one
        /// root, every document is that root.
        /// </summary>
        public static DslLanguage Create(Type compiler, string id, object? input = null)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
            var arguments = input == null ? 0 : 1;
            var roots = compiler.GetNestedType("Roots", BindingFlags.Public | BindingFlags.NonPublic)?.GetFields(flags)
                ?? throw new ArgumentException(
                    $"{compiler.FullName} has no [GeneratedCompilerRoot]: give it one for each start, or pass Create the compile to call.",
                    nameof(compiler));

            // Compile(text, fileName[, input], sweep), which more than one root has.
            var byFile = compiler.GetMethods(flags).FirstOrDefault(m =>
                m.Name == "Compile" && !m.IsGenericMethod && m.GetParameters() is var p && p.Length == 3 + arguments
                && p[0].ParameterType == typeof(string) && p[1].ParameterType == typeof(string) && p[^1].ParameterType == typeof(bool));
            if (byFile != null)
            {
                return Create(compiler, id, (text, fileName) => byFile.Invoke(null, Arguments(text, fileName, input))!);
            }

            // Compile<T>(text, root[, input], sweep), for the one root.
            var root = roots.Single().GetValue(null)!;
            var result = root.GetType().BaseType!.GetGenericArguments()[0];
            var byRoot = compiler.GetMethods(flags).Single(m =>
                    m.Name == "Compile" && m.IsGenericMethod && m.GetParameters() is var p && p.Length == 3 + arguments
                    && p[1].ParameterType.IsGenericType && p[1].ParameterType.GetGenericTypeDefinition().Name.StartsWith("Root", StringComparison.Ordinal))
                .MakeGenericMethod(result);
            return Create(compiler, id, text => byRoot.Invoke(null, Arguments(text, root, input))!);
        }

        private static object?[] Arguments(string text, object second, object? input) =>
            input == null ? new object?[] { text, second, true } : new object?[] { text, second, input, true };

        private static DslLanguage Create(Type compiler, string id, Func<string, object> compile, Func<string, string, object>? compileFile)
        {
            // Each assembly has its own [GeneratedCompiler], so the server finds it by name.
            if (compiler.GetCustomAttributes(inherit: false).FirstOrDefault(a => a.GetType().FullName == CompilerAttribute) is not { } attribute)
            {
                throw new ArgumentException(
                    $"{compiler.FullName} has no [GeneratedCompiler]: Create takes the compiler class, the one whose Compile<T> the call gives.",
                    nameof(compiler));
            }

            // Read from the attribute itself: CustomAttributeData gives an array in one form on CoreCLR
            // and in another on Mono, which runs .NET in a browser and which the tests don't run on.
            var bindingUnits = (string[]?)Get(attribute, "BindingUnits") ?? Array.Empty<string>();
            var expectedAt = compiler.GetMethod("ExpectedAt", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string), typeof(int) })
                ?? throw new ArgumentException($"{compiler.Name} has no ExpectedAt(string, int): it needs [GeneratedCompiler] from this MiniDsl.", nameof(compiler));
            var expectedAtFile = compiler.GetMethod("ExpectedAt", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string), typeof(int), typeof(string) });
            return new DslLanguage
            {
                Id = id,
                Analyze = text => Read(compile(text)),
                ExpectedAt = (text, offset) => (IReadOnlyList<string>)expectedAt.Invoke(null, new object[] { text, offset })!,
                AnalyzeFile = compileFile == null ? null : (text, fileName) => Read(compileFile(text, fileName)),
                ExpectedAtFile = compileFile == null || expectedAtFile == null
                    ? null
                    : (text, offset, fileName) => (IReadOnlyList<string>)expectedAtFile.Invoke(null, new object[] { text, offset, fileName })!,
                BindingUnits = bindingUnits.ToImmutableHashSet(StringComparer.Ordinal),
            };
        }

        /// <summary>A generated <c>Compilation&lt;T&gt;</c>, read: its tree, problems and references.</summary>
        public static DocumentAnalysis Read(object compilation)
        {
            var nodes = new Dictionary<object, SyntaxNode>(ReferenceEqualityComparer.Instance);
            var view = Get(compilation, "Syntax")!;
            var root = (SyntaxNode)ReadElement(Get(view, "Node")!, nodes);
            var problems = Items(compilation, "Problems")
                .Select(p => new TextProblem(Get(p, "Stage")!.ToString()!, ReadSpan(Get(p, "Span")!), (string)Get(p, "Message")!, (bool)Get(p, "IsError")!, (string?)Get(p, "Code")))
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
