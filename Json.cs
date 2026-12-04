using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Hearth
{
    /// <summary>
    /// A small JSON reader with no dependencies, so the client builds against the
    /// .NET 2.0 base library. Objects become Dictionary&lt;string, object&gt;, arrays
    /// become List&lt;object&gt;, numbers become double, and null/true/false map to
    /// null/bool.
    /// </summary>
    internal sealed class JsonReader
    {
        private readonly string text;
        private int pos;

        private JsonReader(string text)
        {
            this.text = text;
            this.pos = 0;
        }

        public static object Parse(string text)
        {
            JsonReader reader = new JsonReader(text);
            object value = reader.ReadValue();
            reader.SkipWhitespace();
            if (reader.pos != text.Length)
            {
                throw new FormatException("trailing characters after JSON value");
            }
            return value;
        }

        private void SkipWhitespace()
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            {
                pos++;
            }
        }

        private char Peek()
        {
            SkipWhitespace();
            if (pos >= text.Length)
            {
                throw new FormatException("unexpected end of JSON");
            }
            return text[pos];
        }

        private object ReadValue()
        {
            char c = Peek();
            switch (c)
            {
                case '{': return ReadObject();
                case '[': return ReadArray();
                case '"': return ReadString();
                case 't': ReadLiteral("true"); return true;
                case 'f': ReadLiteral("false"); return false;
                case 'n': ReadLiteral("null"); return null;
                default: return ReadNumber();
            }
        }

        private void ReadLiteral(string word)
        {
            if (string.CompareOrdinal(text, pos, word, 0, word.Length) != 0)
            {
                throw new FormatException("bad literal at " + pos);
            }
            pos += word.Length;
        }

        private Dictionary<string, object> ReadObject()
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            pos++; // {
            if (Peek() == '}')
            {
                pos++;
                return result;
            }
            while (true)
            {
                if (Peek() != '"')
                {
                    throw new FormatException("expected a property name at " + pos);
                }
                string key = ReadString();
                if (Peek() != ':')
                {
                    throw new FormatException("expected ':' at " + pos);
                }
                pos++;
                result[key] = ReadValue();
                char next = Peek();
                pos++;
                if (next == '}')
                {
                    return result;
                }
                if (next != ',')
                {
                    throw new FormatException("expected ',' or '}' at " + pos);
                }
            }
        }

        private List<object> ReadArray()
        {
            List<object> result = new List<object>();
            pos++; // [
            if (Peek() == ']')
            {
                pos++;
                return result;
            }
            while (true)
            {
                result.Add(ReadValue());
                char next = Peek();
                pos++;
                if (next == ']')
                {
                    return result;
                }
                if (next != ',')
                {
                    throw new FormatException("expected ',' or ']' at " + pos);
                }
            }
        }

        private string ReadString()
        {
            pos++; // opening quote
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                if (pos >= text.Length)
                {
                    throw new FormatException("unterminated string");
                }
                char c = text[pos++];
                if (c == '"')
                {
                    return sb.ToString();
                }
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                char esc = text[pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        sb.Append((char)int.Parse(text.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        pos += 4;
                        break;
                    default:
                        throw new FormatException("bad escape at " + pos);
                }
            }
        }

        private double ReadNumber()
        {
            int start = pos;
            while (pos < text.Length && "+-0123456789.eE".IndexOf(text[pos]) >= 0)
            {
                pos++;
            }
            if (start == pos)
            {
                throw new FormatException("unexpected character at " + pos);
            }
            return double.Parse(text.Substring(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Typed accessors over the parsed tree, so callers never cast blind.</summary>
    internal static class Json
    {
        public static object Parse(string text)
        {
            return JsonReader.Parse(text);
        }

        /// <summary>A JSON string literal, quotes included.</summary>
        public static string Quote(string value)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                        {
                            sb.Append("\\u" + ((int)c).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        public static Dictionary<string, object> Obj(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static List<object> Arr(object value)
        {
            return value as List<object>;
        }

        public static string Str(object value)
        {
            return value as string ?? string.Empty;
        }

        public static string Str(Dictionary<string, object> obj, string key)
        {
            if (obj == null)
            {
                return string.Empty;
            }
            object v;
            return obj.TryGetValue(key, out v) ? Str(v) : string.Empty;
        }

        public static object Get(Dictionary<string, object> obj, string key)
        {
            if (obj == null)
            {
                return null;
            }
            object v;
            return obj.TryGetValue(key, out v) ? v : null;
        }

        public static bool Bool(Dictionary<string, object> obj, string key)
        {
            object v = Get(obj, key);
            return v is bool && (bool)v;
        }

        public static long Long(Dictionary<string, object> obj, string key)
        {
            object v = Get(obj, key);
            return v is double ? (long)(double)v : 0;
        }
    }
}
