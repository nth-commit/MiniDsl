using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace MiniDsl
{
    /// <summary>What the parser class gets for each production Operators names: <see cref="OperatorLevels"/>.</summary>
    internal sealed partial class Emitter
    {
        private const string ReadOnlyList = "global::System.Collections.Generic.IReadOnlyList";
        private const string Linq = "global::System.Linq.Enumerable";

        /// <summary>A view of the production: its Choice, the union of what its levels read, and the view of an operation, with its operators.</summary>
        private void OperatorViews(OperatorLevels levels, string text)
        {
            var union = Q + levels.Union;
            ViewHeader(levels.Top + "Syntax", levels.Top, $"A {levels.Top} node: <c>{text}</c>", levels.Top, CommentOf(levels.Top));
            Line();
            Lines($$"""
                /// <summary>
                /// What the node holds, past the levels that read no operator. Null when the parser put
                /// an Error or Misplaced node in its place.
                /// </summary>
                public {{union}}? Choice => {{union}}.From(Node);
                """);
            Close();
            Line();
            OperandUnion(levels);
            if (levels.Operations.Length > 0)
            {
                Operation(levels);
                OperationPart(levels);
                OperatorEnum(levels);
            }
        }

        private string Kinds(ImmutableArray<string> productions) => string.Join(" or ", productions.Select(p => $"{Q}Kind.{Id(p)}"));

        /// <summary>The union of what can stand where the production or one of its levels is read, and how to find it in the tree.</summary>
        private void OperandUnion(OperatorLevels levels)
        {
            var union = Q + levels.Union;
            var node = Q + "Node";
            var views = levels.Others.Add(levels.Operand);
            var cases = views.Select(v => v + "Syntax").ToList();
            if (levels.Operations.Length > 0)
            {
                cases.Insert(0, levels.Operation);
            }

            Line($"/// <summary>What {levels.Top}, or an operand in one, holds: {(levels.Operations.Length > 0 ? "an operation, or " : "")}{string.Join(", ", views)}.</summary>");
            Line($"public union {levels.Union}({string.Join(", ", cases.Select(c => Q + c))})");
            Open();
            Line("/// <summary>The node of the view.</summary>");
            Line($"public {node} Node => Value switch");
            Open();
            foreach (var view in cases)
            {
                Line($"{Q}{view} view => view.Node,");
            }

            Line("_ => throw new global::System.InvalidOperationException(\"The union has no value\"),");
            _indent--;
            Line("};");
            Line();
            Lines($$"""
                /// <summary>
                /// What <paramref name="node"/> holds, when it is a node of {{levels.Top}}, one of its levels or
                /// {{levels.Operand}}; otherwise null. A level that stopped before an operator holds what it had read.
                /// </summary>
                public static {{union}}? From({{node}} node)
                {
                    while (node is { Kind: {{Kinds(levels.Levels.Insert(0, levels.Top))}} } && IsOperand(node, 0)
                        && (node.Children.Count == 1 || node.Children[1] is {{node}} { Kind: {{Q}}Kind.Error or {{Q}}Kind.Misplaced }))
                    {
                        node = ({{node}})node.Children[0];
                    }

                    switch (node.Kind)
                    {
                """);
            _indent += 2;
            if (levels.Operations.Length > 0)
            {
                foreach (var operation in levels.Operations)
                {
                    Line($"case {Q}Kind.{Id(operation)}:");
                }

                // Returning either from a conditional doesn't compile: null has no conversion to the union.
                _indent++;
                Line("if (!IsOperand(node, 0))");
                Open();
                Line("return null;");
                Close();
                Line();
                Line($"return new {union}(new {Q}{levels.Operation}(node));");
                _indent--;
            }

            foreach (var view in views)
            {
                Line($"case {Q}Kind.{Id(view)}: return new {union}(new {Q}{view}Syntax(node));");
            }

            Line("default: return null;");
            Close();
            Close();
            Line();
            Lines($$"""
                /// <summary>Whether child <paramref name="index"/> of <paramref name="node"/> is an operand.</summary>
                internal static bool IsOperand({{node}} node, int index) =>
                    index < node.Children.Count && node.Children[index] is {{node}} { Kind: {{Kinds(levels.Kinds.Insert(0, levels.Top))}} };

                /// <summary>The operands among the children of <paramref name="node"/> from index <paramref name="low"/> to <paramref name="high"/>, {{levels.Top}} nodes aside.</summary>
                internal static global::System.Collections.Generic.IEnumerable<{{node}}> Operands({{node}} node, int low, int high)
                {
                    var index = 0;
                    foreach (var child in node.Children)
                    {
                        if (child is {{node}} { Kind: {{Kinds(levels.Kinds)}} } operand)
                        {
                            if (index >= low && index <= high)
                            {
                                yield return operand;
                            }

                            index++;
                        }
                    }
                }
                """);
            Close();
            Line();
        }

        private void Operation(OperatorLevels levels)
        {
            var union = Q + levels.Union;
            var node = Q + "Node";
            var part = Q + levels.Part;
            Lines($$"""
                /// <summary>
                /// Operands with an operator between each two, all of one level: <c>a + b - c</c> is one
                /// operation. Its node's Kind is the level: {{string.Join(", ", levels.Operations)}}.
                /// </summary>
                public sealed partial class {{levels.Operation}}
                {
                    /// <summary>A view of <paramref name="node"/>, a node of one of the levels.</summary>
                    public {{levels.Operation}}({{node}} node) => Node = node;

                    /// <summary>The node the view reads.</summary>
                    public {{node}} Node { get; }

                    /// <summary>The view of <paramref name="element"/> when it is a node of one of the levels, with an operator; otherwise null.</summary>
                    public static {{Q}}{{levels.Operation}}? From({{Q}}Element? element) =>
                        element is {{node}} { Kind: {{Kinds(levels.Operations)}} } node && {{union}}.From(node) is {{Q}}{{levels.Operation}} operation && operation.Node == node ? operation : null;

                    /// <summary>The operand before the first operator.</summary>
                    public {{union}} First => {{union}}.From(({{node}})Node.Children[0])!.Value;

                    /// <summary>The operators in order, each with the operand after it.</summary>
                    public {{ReadOnlyList}}<{{part}}> Rest
                    {
                        get
                        {
                            var rest = new global::System.Collections.Generic.List<{{part}}>();
                            var start = 1;
                            for (var i = 1; i <= Node.Children.Count; i++)
                            {
                                // An operand ends an operator, and so does where the parser stopped.
                                var operand = {{union}}.IsOperand(Node, i) ? ({{node}})Node.Children[i] : null;
                                var stopped = i == Node.Children.Count || Node.Children[i] is {{node}} { Kind: {{Q}}Kind.Error or {{Q}}Kind.Misplaced };
                                if (operand == null && !stopped)
                                {
                                    continue;
                                }

                                if (i > start && {{part}}.Read(Node, start, i) is { } read)
                                {
                                    var span = {{Shared}}.Span.FromBounds(Node.Children[start].Span.Start, Node.Children[i - 1].Span.End);
                                    rest.Add(new {{part}}(read, span, operand == null ? null : {{union}}.From(operand)));
                                }

                                if (stopped)
                                {
                                    break;
                                }

                                start = i + 1;
                            }

                            return rest;
                        }
                    }
                }

                """);
        }

        private void OperationPart(OperatorLevels levels)
        {
            var union = Q + levels.Union;
            var node = Q + "Node";
            var type = Q + levels.Enum;
            Lines($$"""
                /// <summary>An operator in an operation, and the operand after it.</summary>
                public sealed class {{levels.Part}}
                {
                    internal {{levels.Part}}({{type}} kind, {{Shared}}.Span span, {{union}}? operand)
                    {
                        Operator = kind;
                        OperatorSpan = span;
                        Operand = operand;
                    }

                    public {{type}} Operator { get; }

                    /// <summary>Where the operator is in the input.</summary>
                    public {{Shared}}.Span OperatorSpan { get; }

                    /// <summary>The operand after the operator. Null when the parser stopped before it.</summary>
                    public {{union}}? Operand { get; }

                    /// <summary>The operator that children <paramref name="start"/> up to <paramref name="end"/> of <paramref name="node"/> are; null when they are no whole one.</summary>
                    internal static {{type}}? Read({{node}} node, int start, int end)
                    {
                        var words = new global::System.Collections.Generic.List<string>();
                        for (var i = start; i < end; i++)
                        {
                            words.Add(node.Children[i] is {{node}} child ? child.Words() : (({{Q}}Leaf)node.Children[i]).Token.Text);
                        }

                        switch (string.Join(" ", words))
                        {
                """);
            _indent += 3;
            foreach (var keyword in levels.Operators)
            {
                Line($"case {Quote(string.Join(" ", keyword.Words))}: return {type}.{keyword.Name};");
            }

            Line("default: return null;");
            Close();
            Close();
            Close();
            Line();
        }

        private void OperatorEnum(OperatorLevels levels)
        {
            Line($"/// <summary>The operators between operands of {levels.Top}, those of the lowest precedence first.</summary>");
            Line($"public enum {levels.Enum}");
            Open();
            foreach (var keyword in levels.Operators)
            {
                Line($"/// <summary><c>{Escape(Words(keyword))}</c></summary>");
                Line($"{keyword.Name},");
            }

            Close();
            Line();
        }

        /// <summary>
        /// The property for a level or an operand in a view that reads a level. Any level below can
        /// stand there in its place, so the property finds its node by its place among the operands.
        /// </summary>
        private void OperandProperty(Field field, OperandPlace place)
        {
            var type = Q + _views.FieldType(field.Target);
            var high = place.High == int.MaxValue ? "int.MaxValue" : place.High.ToString(CultureInfo.InvariantCulture);
            var operands = $"{Q}{place.Levels.Union}.Operands(Node, {place.Low}, {high})";
            var (one, each) = _views.LevelOf(field.Target) != null
                ? ($"{type}.From(n)", $"{type}.From(n)!.Value")
                : ($"new {Q}{field.Target}Syntax(n)", $"new {Q}{field.Target}Syntax(n)");
            if (_views.Shapes.TryGetValue(field.Target, out var shape) && shape is KeywordShape)
            {
                one = each = $"{Q}{field.Target}Syntax.Read(n)";
            }

            Line(field.Many
                ? $"public {ReadOnlyList}<{type}> {Id(field.Name)} => {Linq}.ToList({Linq}.Select({operands}, n => {each}));"
                : $"public {type}? {Id(field.Name)} => {Linq}.FirstOrDefault({operands}) is {{ }} n ? {one} : null;");
        }
    }
}
