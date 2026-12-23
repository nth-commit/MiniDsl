using System;
using System.IO;
using System.Linq;

namespace YamlPlus
{
    public static class Program
    {
        /// <summary>
        /// Prints each query file's result, or with --schema, the JSON Schema of a query, its fields
        /// suggesting the columns of the source after it, such as <c>--schema orders</c>.
        /// </summary>
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--schema")
            {
                Console.WriteLine(QuerySchema.For(args.Length > 1 ? args[1] : null).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                return 0;
            }

            foreach (var path in args)
            {
                Console.WriteLine($"{path}:");
                Console.WriteLine(Run(File.ReadAllText(path)));
            }

            return 0;
        }

        /// <summary>
        /// The bound query, its fields a line each; or its problems, a line each, as line:column.
        /// Every field is checked, used or not.
        /// </summary>
        public static string Run(string text)
        {
            var result = QueryCompiler.Compile<BoundQuery>(text, sweep: true);
            if (result.Value is { } query)
            {
                return string.Join("\n", new[] { $"from {query.Source}{(query.Filters ? ", filtered" : "")}{(query.Limit is { } limit ? $", limit {limit}" : "")}" }
                    .Concat(query.Fields.Select(f => $"  {f.Name}: {f.Type}")));
            }

            return string.Join("\n", result.Problems.Select(p => $"  {Where(text, p.Span.Start)} {p.Stage}: {p.Message}"));
        }

        private static string Where(string text, int offset)
        {
            var before = text.Substring(0, Math.Min(offset, text.Length));
            var line = before.Count(c => c == '\n') + 1;
            return $"{line}:{offset - before.LastIndexOf('\n')}";
        }
    }
}
