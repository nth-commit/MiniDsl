using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MiniDsl
{
    internal enum JsonKind
    {
        Object,
        Array,
        String,
        Number,
        True,
        False,
        Null,
    }

    /// <summary>A JSON value and where it is in its file. The generator can't use System.Text.Json: it carries no dependencies.</summary>
    internal sealed class JsonNode
    {
        public JsonNode(JsonKind kind, int start, int end, string text, ImmutableArray<JsonMember> members, ImmutableArray<JsonNode> items)
        {
            Kind = kind;
            Start = start;
            End = end;
            Text = text;
            Members = members;
            Items = items;
        }

        public JsonKind Kind { get; }

        public int Start { get; }

        public int End { get; }

        /// <summary>A string's value, or the text of a number, true, false or null. Empty for an object or an array.</summary>
        public string Text { get; }

        /// <summary>An object's members, in order; empty for another value.</summary>
        public ImmutableArray<JsonMember> Members { get; }

        /// <summary>An array's items; empty for another value.</summary>
        public ImmutableArray<JsonNode> Items { get; }

        public JsonNode? this[string name] => Members.FirstOrDefault(m => m.Name == name)?.Value;
    }

    /// <summary>A member of a JSON object, with where its name is.</summary>
    internal sealed record JsonMember(string Name, int Start, int End, JsonNode Value);

    /// <summary>A schema file that can't be read, or says something the generator doesn't support, and where.</summary>
    internal sealed class SchemaException : Exception
    {
        public SchemaException(int start, int end, string message)
            : base(message)
        {
            Start = start;
            End = end;
        }

        public SchemaException(JsonNode at, string message)
            : this(at.Start, at.End, message)
        {
        }

        public int Start { get; }

        public int End { get; }
    }

    /// <summary>Reads JSON, with comments and trailing commas allowed, as editors allow them in a schema.</summary>
    internal sealed class Json
    {
        /// <summary>How deep a schema can nest: deeper would overflow the compiler's stack.</summary>
        private const int MaxDepth = 200;

        private readonly string _text;
        private int _at;
        private int _depth;

        private Json(string text) => _text = text;

        public static JsonNode Read(string text)
        {
            var json = new Json(text);
            json.Space();
            var value = json.Value();
            json.Space();
            return json._at == text.Length ? value : throw json.Error("expected the end of the file");
        }

        private char Next => _at < _text.Length ? _text[_at] : '\0';

        private SchemaException Error(string message) => new SchemaException(Math.Min(_at, _text.Length), Math.Min(_at + 1, _text.Length), message);

        private void Space()
        {
            while (_at < _text.Length)
            {
                if (Next is ' ' or '\t' or '\r' or '\n' or '\uFEFF')
                {
                    _at++;
                }
                else if (string.CompareOrdinal(_text, _at, "//", 0, 2) == 0)
                {
                    var end = _text.IndexOf('\n', _at);
                    _at = end < 0 ? _text.Length : end;
                }
                else if (string.CompareOrdinal(_text, _at, "/*", 0, 2) == 0)
                {
                    var end = _text.IndexOf("*/", _at + 2, StringComparison.Ordinal);
                    _at = end < 0 ? throw Error("the comment has no end") : end + 2;
                }
                else
                {
                    return;
                }
            }
        }

        private JsonNode Value()
        {
            var start = _at;
            switch (Next)
            {
                case '{':
                case '[':
                    if (++_depth > MaxDepth)
                    {
                        throw Error($"the JSON nests deeper than {MaxDepth} levels");
                    }

                    var node = Next == '{' ? Object() : Array();
                    _depth--;
                    return node;
                case '"':
                    var text = String();
                    return Scalar(JsonKind.String, start, text);
            }

            while (_at < _text.Length && (char.IsLetterOrDigit(Next) || Next is '-' or '+' or '.'))
            {
                _at++;
            }

            var word = _text.Substring(start, _at - start);
            switch (word)
            {
                case "true":
                    return Scalar(JsonKind.True, start, word);
                case "false":
                    return Scalar(JsonKind.False, start, word);
                case "null":
                    return Scalar(JsonKind.Null, start, word);
            }

            if (word.Length > 0 && (char.IsDigit(word[0]) || word[0] == '-') && double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                return Scalar(JsonKind.Number, start, word);
            }

            _at = start;
            throw Error(word.Length > 0 ? $"'{word}' isn't JSON" : _at == _text.Length ? "the JSON stops before its end" : $"expected a value, found '{Next}'");
        }

        private JsonNode Scalar(JsonKind kind, int start, string text) =>
            new JsonNode(kind, start, _at, text, ImmutableArray<JsonMember>.Empty, ImmutableArray<JsonNode>.Empty);

        private JsonNode Object()
        {
            var start = _at++;
            var members = ImmutableArray.CreateBuilder<JsonMember>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                Space();
                if (Next == '}')
                {
                    _at++;
                    return new JsonNode(JsonKind.Object, start, _at, "", members.ToImmutable(), ImmutableArray<JsonNode>.Empty);
                }

                var from = _at;
                var name = Next == '"' ? String() : throw Error("expected a name in quotes, or '}'");
                var to = _at;
                if (!names.Add(name))
                {
                    throw new SchemaException(from, to, $"\"{name}\" is there twice");
                }

                Space();
                if (Next != ':')
                {
                    throw Error($"expected ':' after \"{name}\"");
                }

                _at++;
                Space();
                members.Add(new JsonMember(name, from, to, Value()));
                Comma('}');
            }
        }

        private JsonNode Array()
        {
            var start = _at++;
            var items = ImmutableArray.CreateBuilder<JsonNode>();
            while (true)
            {
                Space();
                if (Next == ']')
                {
                    _at++;
                    return new JsonNode(JsonKind.Array, start, _at, "", ImmutableArray<JsonMember>.Empty, items.ToImmutable());
                }

                items.Add(Value());
                Comma(']');
            }
        }

        private void Comma(char end)
        {
            Space();
            if (Next == ',')
            {
                _at++;
            }
            else if (Next != end)
            {
                throw Error($"expected ',' or '{end}'");
            }
        }

        private string String()
        {
            var start = _at++;
            var text = new StringBuilder();
            while (true)
            {
                if (_at >= _text.Length || Next == '\n')
                {
                    throw new SchemaException(start, _at, "the string has no end");
                }

                var c = _text[_at++];
                if (c == '"')
                {
                    return text.ToString();
                }

                if (c != '\\')
                {
                    text.Append(c);
                    continue;
                }

                var escape = Next;
                _at++;
                switch (escape)
                {
                    case '"' or '\\' or '/':
                        text.Append(escape);
                        break;
                    case 'b':
                        text.Append('\b');
                        break;
                    case 'f':
                        text.Append('\f');
                        break;
                    case 'n':
                        text.Append('\n');
                        break;
                    case 'r':
                        text.Append('\r');
                        break;
                    case 't':
                        text.Append('\t');
                        break;
                    case 'u' when _at + 4 <= _text.Length && int.TryParse(_text.Substring(_at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                        text.Append((char)code);
                        _at += 4;
                        break;
                    default:
                        _at -= 2;
                        throw Error("the string has an escape JSON doesn't");
                }
            }
        }
    }
}
