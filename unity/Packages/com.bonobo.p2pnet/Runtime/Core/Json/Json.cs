using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace P2PNet
{
    /// <summary>JSON 파싱 실패.</summary>
    public sealed class JsonParseException : Exception
    {
        public JsonParseException(string message) : base(message) { }
    }

    /// <summary>
    /// 리플렉션 없는 작은 JSON 파서/직렬화기 (IL2CPP 안전).
    /// 객체는 Dictionary&lt;string, object&gt;, 배열은 List&lt;object&gt;, 숫자는 long 또는 double,
    /// 문자열은 string, 불리언은 bool, null은 null로 표현합니다.
    /// </summary>
    public static class Json
    {
        public const int MaxDepth = 64;

        public static object Parse(string json)
        {
            if (json == null) throw new JsonParseException("input is null");
            var parser = new Parser(json);
            parser.SkipWhitespace();
            object value = parser.ParseValue(0);
            parser.SkipWhitespace();
            if (!parser.AtEnd) throw new JsonParseException($"unexpected trailing characters at {parser.Position}");
            return value;
        }

        public static Dictionary<string, object> ParseObject(string json) =>
            Parse(json) as Dictionary<string, object> ?? throw new JsonParseException("expected JSON object");

        public static string Serialize(object value)
        {
            var builder = new StringBuilder(128);
            Write(builder, value, 0);
            return builder.ToString();
        }

        private static void Write(StringBuilder b, object value, int depth)
        {
            if (depth > MaxDepth) throw new InvalidOperationException("JSON nesting too deep");
            switch (value)
            {
                case null: b.Append("null"); break;
                case string s: WriteString(b, s); break;
                case bool v: b.Append(v ? "true" : "false"); break;
                case int v: b.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case long v: b.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case uint v: b.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case float v: WriteDouble(b, v); break;
                case double v: WriteDouble(b, v); break;
                case IDictionary<string, string> map:
                {
                    b.Append('{');
                    bool first = true;
                    foreach (var pair in map)
                    {
                        if (!first) b.Append(',');
                        first = false;
                        WriteString(b, pair.Key);
                        b.Append(':');
                        WriteString(b, pair.Value);
                    }
                    b.Append('}');
                    break;
                }
                case IDictionary<string, object> map:
                {
                    b.Append('{');
                    bool first = true;
                    foreach (var pair in map)
                    {
                        if (!first) b.Append(',');
                        first = false;
                        WriteString(b, pair.Key);
                        b.Append(':');
                        Write(b, pair.Value, depth + 1);
                    }
                    b.Append('}');
                    break;
                }
                case IEnumerable list:
                {
                    b.Append('[');
                    bool first = true;
                    foreach (var item in list)
                    {
                        if (!first) b.Append(',');
                        first = false;
                        Write(b, item, depth + 1);
                    }
                    b.Append(']');
                    break;
                }
                default: throw new ArgumentException($"Unsupported JSON value type {value.GetType().Name}");
            }
        }

        private static void WriteDouble(StringBuilder b, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("NaN/Infinity cannot be serialized");
            b.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    case '\b': b.Append("\\b"); break;
                    case '\f': b.Append("\\f"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else b.Append(c);
                        break;
                }
            }
            b.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s) => _s = s;

            public int Position => _i;
            public bool AtEnd => _i >= _s.Length;

            public void SkipWhitespace()
            {
                while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\n' || _s[_i] == '\r')) _i++;
            }

            private JsonParseException Error(string message) => new JsonParseException($"{message} at {_i}");

            public object ParseValue(int depth)
            {
                if (depth > MaxDepth) throw Error("nesting too deep");
                if (AtEnd) throw Error("unexpected end");
                char c = _s[_i];
                switch (c)
                {
                    case '{': return ParseObject(depth);
                    case '[': return ParseArray(depth);
                    case '"': return ParseString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                        throw Error($"unexpected character '{c}'");
                }
            }

            private void Expect(string literal)
            {
                if (string.CompareOrdinal(_s, _i, literal, 0, literal.Length) != 0) throw Error($"expected {literal}");
                _i += literal.Length;
            }

            private Dictionary<string, object> ParseObject(int depth)
            {
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++; // {
                SkipWhitespace();
                if (!AtEnd && _s[_i] == '}')
                {
                    _i++;
                    return result;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != '"') throw Error("expected property name");
                    string key = ParseString();
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != ':') throw Error("expected ':'");
                    _i++;
                    SkipWhitespace();
                    result[key] = ParseValue(depth + 1);
                    SkipWhitespace();
                    if (AtEnd) throw Error("unterminated object");
                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }
                    if (_s[_i] == '}')
                    {
                        _i++;
                        return result;
                    }
                    throw Error("expected ',' or '}'");
                }
            }

            private List<object> ParseArray(int depth)
            {
                var result = new List<object>();
                _i++; // [
                SkipWhitespace();
                if (!AtEnd && _s[_i] == ']')
                {
                    _i++;
                    return result;
                }
                while (true)
                {
                    SkipWhitespace();
                    result.Add(ParseValue(depth + 1));
                    SkipWhitespace();
                    if (AtEnd) throw Error("unterminated array");
                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }
                    if (_s[_i] == ']')
                    {
                        _i++;
                        return result;
                    }
                    throw Error("expected ',' or ']'");
                }
            }

            private string ParseString()
            {
                _i++; // "
                var b = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw Error("unterminated string");
                    char c = _s[_i++];
                    if (c == '"') return b.ToString();
                    if (c < 0x20) throw Error("control character in string");
                    if (c != '\\')
                    {
                        b.Append(c);
                        continue;
                    }
                    if (AtEnd) throw Error("unterminated escape");
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': b.Append('"'); break;
                        case '\\': b.Append('\\'); break;
                        case '/': b.Append('/'); break;
                        case 'b': b.Append('\b'); break;
                        case 'f': b.Append('\f'); break;
                        case 'n': b.Append('\n'); break;
                        case 'r': b.Append('\r'); break;
                        case 't': b.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > _s.Length) throw Error("bad unicode escape");
                            if (!int.TryParse(_s.Substring(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                                throw Error("bad unicode escape");
                            b.Append((char)code);
                            _i += 4;
                            break;
                        default: throw Error($"bad escape '\\{e}'");
                    }
                }
            }

            private object ParseNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                bool isFloat = false;
                while (!AtEnd)
                {
                    char c = _s[_i];
                    if (c >= '0' && c <= '9') _i++;
                    else if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                    {
                        isFloat = true;
                        _i++;
                    }
                    else break;
                }
                string text = _s.Substring(start, _i - start);
                if (!isFloat && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) return l;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                throw Error($"invalid number '{text}'");
            }
        }
    }

    /// <summary>파싱된 JSON 객체에서 값을 꺼내는 도우미.</summary>
    public static class JsonObjectExtensions
    {
        public static string GetString(this Dictionary<string, object> obj, string key) =>
            obj != null && obj.TryGetValue(key, out var v) ? v as string : null;

        public static long GetLong(this Dictionary<string, object> obj, string key, long fallback = 0)
        {
            if (obj == null || !obj.TryGetValue(key, out var v)) return fallback;
            switch (v)
            {
                case long l: return l;
                case double d: return (long)d;
                default: return fallback;
            }
        }

        public static int GetInt(this Dictionary<string, object> obj, string key, int fallback = 0)
        {
            long value = GetLong(obj, key, fallback);
            return value > int.MaxValue ? int.MaxValue : value < int.MinValue ? int.MinValue : (int)value;
        }

        public static bool GetBool(this Dictionary<string, object> obj, string key, bool fallback = false) =>
            obj != null && obj.TryGetValue(key, out var v) && v is bool b ? b : fallback;

        public static Dictionary<string, object> GetObject(this Dictionary<string, object> obj, string key) =>
            obj != null && obj.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;

        public static List<object> GetArray(this Dictionary<string, object> obj, string key) =>
            obj != null && obj.TryGetValue(key, out var v) ? v as List<object> : null;

        /// <summary>값이 문자열인 항목만 모아 문자열 사전으로 반환합니다.</summary>
        public static Dictionary<string, string> GetStringMap(this Dictionary<string, object> obj, string key)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var map = GetObject(obj, key);
            if (map == null) return result;
            foreach (var pair in map)
                if (pair.Value is string s) result[pair.Key] = s;
            return result;
        }
    }
}
