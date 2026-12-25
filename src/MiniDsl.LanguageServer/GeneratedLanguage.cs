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
        /// from the class. A compiler whose parser has more than one root reads its first here.
        /// </summary>
        public static DslLanguage Create(Type compiler, string id, Func<string, object> compile) =>
            Base(compiler, id, compile);

        /// <summary>
        /// The language a <c>[GeneratedCompiler]</c> class with one <c>[GeneratedCompilerRoot]</c>
        /// compiles: every document is that root. <paramref name="input"/> goes to the compile when the
        /// compiler has an Input.
        /// </summary>
        public static DslLanguage Create(Type compiler, string id, object? input = null)
        {
            var roots = RootsOf(compiler);
            if (roots.Length != 1)
            {
                throw new ArgumentException(
                    $"{compiler.FullName} has {roots.Length} roots: give Create the file-name ending of each, by its AnyRoot.",
                    nameof(compiler));
            }

            var root = roots[0];
            var compile = CompileOf(compiler, root, input);
            var expectedAt = ExpectedAtOf(compiler, root);
            return Base(compiler, id, compile) with { ExpectedAt = expectedAt };
        }

        /// <summary>
        /// The language a <c>[GeneratedCompiler]</c> class with <c>[GeneratedCompilerRoot]</c>s
        /// compiles: each document is the root whose ending, as <paramref name="extensionOf"/> gives it
        /// for each of the compiler's <c>AnyRoot</c>s, its file name has, case aside, the longest where
        /// more than one does. A file name with none is one problem, at the start of the text.
        /// <paramref name="input"/> goes to the compile when the compiler has an Input.
        /// </summary>
        public static DslLanguage Create<TAnyRoot>(Type compiler, string id, Func<TAnyRoot, string> extensionOf, object? input = null)
        {
            var roots = RootsOf(compiler);
            var files = roots
                .Select(root => (Root: root, Ending: extensionOf(AnyRootOf<TAnyRoot>(root))))
                .ToList();
            foreach (var (root, ending) in files)
            {
                if (string.IsNullOrEmpty(ending))
                {
                    throw new ArgumentException($"The ending of {root.GetType().Name} is empty: give each root one.", nameof(extensionOf));
                }

                if (files.First(f => string.Equals(f.Ending, ending, StringComparison.OrdinalIgnoreCase)).Root != root)
                {
                    throw new ArgumentException($"Two roots have the ending {ending}: give each its own.", nameof(extensionOf));
                }
            }

            var compiles = files.Select(f => (f.Ending, Compile: CompileOf(compiler, f.Root, input), ExpectedAt: ExpectedAtOf(compiler, f.Root))).ToList();
            var listed = compiles.Count == 1
                ? compiles[0].Ending
                : string.Join(", ", compiles.Take(compiles.Count - 1).Select(c => c.Ending)) + " or " + compiles[^1].Ending;

            (string Ending, Func<string, object> Compile, Func<string, int, IReadOnlyList<string>> ExpectedAt)? Of(string fileName) =>
                compiles.Where(c => fileName.EndsWith(c.Ending, StringComparison.OrdinalIgnoreCase)).OrderByDescending(c => c.Ending.Length).Cast<(string, Func<string, object>, Func<string, int, IReadOnlyList<string>>)?>().FirstOrDefault();

            DocumentAnalysis AnalyzeFile(string text, string fileName)
            {
                if (Of(fileName) is { } found)
                {
                    return Read(found.Compile(text));
                }

                // A name with no root's ending: the tree of nothing, and the problem that says so.
                var empty = Read(compiles[0].Compile(string.Empty));
                var name = System.IO.Path.GetFileName(fileName);
                var problem = new TextProblem("File", new TextSpan(0, 0), $"{name} isn't a file this server reads: its name must end in {listed}", true, null);
                return empty with { Problems = ImmutableArray.Create(problem), References = ImmutableArray<TextReference>.Empty };
            }

            return Base(compiler, id, text => throw new InvalidOperationException("A document of more than one root is read by its file name")) with
            {
                Analyze = text => AnalyzeFile(text, ""),
                AnalyzeFile = AnalyzeFile,
                ExpectedAtFile = (text, offset, fileName) => Of(fileName) is { } found ? found.ExpectedAt(text, offset) : Array.Empty<string>(),
            };
        }

        /// <summary>The values of the compiler's generated Roots class, in the order of its [GeneratedCompilerRoot]s.</summary>
        private static object[] RootsOf(Type compiler) =>
            compiler.GetNestedType("Roots", BindingFlags.Public)?.GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => f.GetValue(null)!).ToArray()
            ?? throw new ArgumentException(
                $"{compiler.FullName} has no [GeneratedCompilerRoot]: give it one for each of its parser's roots, or give Create the compile to call.",
                nameof(compiler));

        /// <summary>A root as the compiler's AnyRoot, by the union's conversion from it.</summary>
        private static TAnyRoot AnyRootOf<TAnyRoot>(object root)
        {
            var type = typeof(TAnyRoot);
            if (type.GetMethod("op_Implicit", BindingFlags.Public | BindingFlags.Static, new[] { root.GetType() }) is { } conversion)
            {
                return (TAnyRoot)conversion.Invoke(null, new[] { root })!;
            }

            if (type.GetConstructor(new[] { root.GetType() }) is { } constructor)
            {
                return (TAnyRoot)constructor.Invoke(new[] { root });
            }

            throw new ArgumentException($"{type.Name} isn't the AnyRoot of {root.GetType().DeclaringType?.Name}: give Create its AnyRoot.", nameof(root));
        }

        /// <summary>The generated Compile&lt;T&gt;(text, root[, input], sweep) for <paramref name="root"/>, with sweep.</summary>
        private static Func<string, object> CompileOf(Type compiler, object root, object? input)
        {
            var result = ResultOf(root);
            var count = input == null ? 3 : 4;
            var method = compiler.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .SingleOrDefault(m => m.Name == "Compile" && m.IsGenericMethod && m.GetParameters() is var p && p.Length == count && IsRoot(p[1].ParameterType))
                ?.MakeGenericMethod(result)
                ?? throw new ArgumentException(
                    input == null ? $"{compiler.Name} takes an input: give Create one." : $"{compiler.Name} takes no input: give Create none.",
                    nameof(input));
            return text => method.Invoke(null, input == null ? new object?[] { text, root, true } : new object?[] { text, root, input, true })!;
        }

        /// <summary>The generated ExpectedAt&lt;T&gt;(text, offset, root) for <paramref name="root"/>.</summary>
        private static Func<string, int, IReadOnlyList<string>> ExpectedAtOf(Type compiler, object root)
        {
            var method = compiler.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.Name == "ExpectedAt" && m.IsGenericMethod && m.GetParameters().Length == 3)
                .MakeGenericMethod(ResultOf(root));
            return (text, offset) => (IReadOnlyList<string>)method.Invoke(null, new object[] { text, offset, root })!;
        }

        private static Type ResultOf(object root) => root.GetType().BaseType!.GetGenericArguments()[0];

        private static bool IsRoot(Type type) => type.IsGenericType && type.GetGenericTypeDefinition().Name == "Root`1";

        private static DslLanguage Base(Type compiler, string id, Func<string, object> compile)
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
            return new DslLanguage
            {
                Id = id,
                Analyze = text => Read(compile(text)),
                ExpectedAt = (text, offset) => (IReadOnlyList<string>)expectedAt.Invoke(null, new object[] { text, offset })!,
                BindingUnits = bindingUnits.ToImmutableHashSet(StringComparer.Ordinal),
                LineStartCompletionWord = IsYaml(attribute) ? "x:" : null,
            };
        }

        /// <summary>Whether the compiler's parser reads a lexer marked [GeneratedYamlLexer], found by name, as MiniDsl.Yaml is another package.</summary>
        private static bool IsYaml(object compilerAttribute) =>
            Get(compilerAttribute, "Parser") is Type parser
            && parser.GetCustomAttributes(inherit: false).FirstOrDefault(a => a.GetType().FullName == "MiniDsl.GeneratedParserAttribute") is { } parsed
            && Get(parsed, "Lexer") is Type lexer
            && lexer.GetCustomAttributes(inherit: false).Any(a => a.GetType().FullName == "MiniDsl.Yaml.GeneratedYamlLexerAttribute");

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
