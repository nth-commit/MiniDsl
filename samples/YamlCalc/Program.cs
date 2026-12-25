using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using static YamlCalc.CalcParser;

namespace YamlCalc
{
    public static class Program
    {
        /// <summary>
        /// Runs a calculation: a file, then a name and a value for each param to set, such as
        /// <c>loan.yaml rate 0.06</c>. With --schema, prints the JSON Schema of a calculation; given a file after it, its expressions suggest that file's names.
        /// </summary>
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--schema")
            {
                Console.WriteLine(CalcSchema.For(args.Length > 1 ? File.ReadAllText(args[1]) : null).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                return 0;
            }

            if (args.Length == 0 || args.Length % 2 == 0)
            {
                Console.Error.WriteLine("Usage: YamlCalc <file.yaml> [<param> <value>]...  or  YamlCalc --schema [<file.yaml>]");
                return 2;
            }

            var given = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 1; i < args.Length; i += 2)
            {
                given[args[i]] = args[i + 1];
            }

            Console.WriteLine(Run(File.ReadAllText(args[0]), given));
            return 0;
        }

        /// <summary>
        /// What the calculation prints, a line each; or its problems, a line each, as line:column.
        /// A given value is a number for a number or integer param, and text for a text param.
        /// </summary>
        public static string Run(string text, IReadOnlyDictionary<string, string>? given = null)
        {
            var result = CalcCompiler.Compile<BoundCalc>(text, sweep: true);
            if (result.Value is not { } calc)
            {
                return string.Join("\n", result.Problems.Select(p => $"{Where(text, p.Span.Start)} {p.Stage}: {p.Message}"));
            }

            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            var problems = new List<string>();
            foreach (var (name, value) in given ?? new Dictionary<string, string>())
            {
                var param = calc.Params.FirstOrDefault(p => p.Name == name);
                if (param is null)
                {
                    problems.Add($"There is no param '{name}'");
                }
                else if (param.Type == ParamType.Text)
                {
                    values[name] = value;
                }
                else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && (param.Type == ParamType.Number || number == Math.Floor(number)))
                {
                    values[name] = number;
                }
                else
                {
                    problems.Add($"'{value}' isn't {(param.Type == ParamType.Integer ? "an integer" : "a number")}, so it can't be {name}");
                }
            }

            problems.AddRange(calc.Params.Where(p => p.Default is null && !values.ContainsKey(p.Name)).Select(p => $"'{p.Name}' has no default, so it needs a value"));
            return problems.Count > 0 ? string.Join("\n", problems) : string.Join("\n", calc.Run(text, values));
        }

        private static string Where(string text, int offset)
        {
            var before = text.Substring(0, Math.Min(offset, text.Length));
            var line = before.Count(c => c == '\n') + 1;
            return $"{line}:{offset - before.LastIndexOf('\n')}";
        }
    }
}
