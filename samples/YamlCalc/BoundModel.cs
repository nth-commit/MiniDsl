using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace YamlCalc
{
    /// <summary>The type of a value: a number, which is a double, or text, which is a string.</summary>
    public enum ValueType
    {
        Number,
        Text,
    }

    /// <summary>The type a param declares. An integer is a number with no fraction.</summary>
    public enum ParamType
    {
        Number,
        Integer,
        Text,
    }

    /// <summary>The values a calculation has computed so far, by name.</summary>
    public sealed class Values : Dictionary<string, object>
    {
        public Values()
            : base(StringComparer.Ordinal)
        {
        }
    }

    /// <summary>What a node that binds on its own binds to: the calculation, a param, or a let.</summary>
    public union BoundNode(BoundCalc, BoundParam, BoundLet);

    /// <summary>A calculation, bound: its params, its lets in order, and what it prints.</summary>
    public sealed record BoundCalc(ImmutableArray<BoundParam> Params, ImmutableArray<BoundLet> Lets, ImmutableArray<BoundPrint> Prints)
    {
        /// <summary>
        /// The lines it prints, given values for some of its params: each print's expression, then its
        /// value. A param without a given value has its default.
        /// </summary>
        public IEnumerable<string> Run(string text, IReadOnlyDictionary<string, object> given)
        {
            var values = new Values();
            foreach (var param in Params)
            {
                values[param.Name] = given.TryGetValue(param.Name, out var value) ? value
                    : param.Default ?? throw new InvalidOperationException($"'{param.Name}' has no default, so it needs a value");
            }

            foreach (var let in Lets)
            {
                values[let.Name] = let.Value.Evaluate(values);
            }

            foreach (var print in Prints)
            {
                yield return $"{text.Substring(print.Start, print.Length)}: {Show(print.Value.Evaluate(values))}";
            }
        }

        /// <summary>A value as YamlCalc writes it: a number with up to ten decimals, or text as it is.</summary>
        public static string Show(object value) =>
            value is double number ? number.ToString("0.##########", System.Globalization.CultureInfo.InvariantCulture) : (string)value;
    }

    /// <summary>A param: its name, its type, and its default, if it has one.</summary>
    public sealed record BoundParam(string Name, ParamType Type, object? Default)
    {
        public ValueType ValueType => Type == ParamType.Text ? ValueType.Text : ValueType.Number;
    }

    /// <summary>A let: its name, and the expression that computes its value.</summary>
    public sealed record BoundLet(string Name, BoundExpression Value);

    /// <summary>A print: where its expression is in the text, and the expression.</summary>
    public sealed record BoundPrint(int Start, int Length, BoundExpression Value);

    /// <summary>An expression, bound: its type, and how to compute its value from the values above it.</summary>
    public sealed record BoundExpression(ValueType Type, Func<Values, object> Evaluate);
}
