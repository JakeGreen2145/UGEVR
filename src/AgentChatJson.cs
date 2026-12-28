using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Ugevr
{
    // Unity's legacy runtime has no JSON assembly. Retain raw member values
    // so a state edit never reinterprets fields owned by another process.
    internal sealed class AgentChatJson
    {
        readonly Dictionary<string, string> fields = new Dictionary<string, string>();

        internal string Text(string name, string fallback = null)
        {
            string raw;
            if (!fields.TryGetValue(name, out raw) || raw[0] != '"') return fallback;
            int index = 0;
            return StringValue(raw, ref index);
        }

        internal bool Flag(string name) => fields.TryGetValue(name, out var raw) && raw == "true";

        internal AgentChatJson Child(string name)
        {
            string raw;
            return fields.TryGetValue(name, out raw) && raw[0] == '{' ? Parse(raw) : null;
        }

        internal void Set(string name, string value) { fields[name] = Quote(value); }
        internal void Set(string name, bool value) { fields[name] = value ? "true" : "false"; }
        internal void FillMissing(AgentChatJson defaults)
        {
            foreach (var field in defaults.fields)
                if (!fields.ContainsKey(field.Key)) fields.Add(field.Key, field.Value);
        }
        internal void SetObject(string name, AgentChatJson value)
        {
            fields[name] = value.ToString().Replace("\r", "").Replace("\n", "");
        }

        public override string ToString()
        {
            var result = new StringBuilder("{");
            foreach (var field in fields)
            {
                if (result.Length > 1) result.Append(',');
                result.Append(Quote(field.Key)).Append(':').Append(field.Value);
            }
            return result.Append('}').ToString();
        }

        static string Quote(string text)
        {
            if (text == null) return "null";
            var result = new StringBuilder("\"");
            foreach (char c in text)
            {
                if (c < 32 || char.IsSurrogate(c))
                    result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else
                {
                    if (c == '"' || c == '\\') result.Append('\\');
                    result.Append(c);
                }
            }
            return result.Append('"').ToString();
        }

        static string StringValue(string json, ref int index, bool decode = true)
        {
            if (index >= json.Length || json[index++] != '"') throw new FormatException();
            // Most strings in a context snapshot belong to the scene inventory.
            // Validate them without building managed copies of all the names.
            var value = decode ? new StringBuilder() : null;
            const string escapes = "\"\\/bfnrt";
            const string decoded = "\"\\/\b\f\n\r\t";
            while (index < json.Length)
            {
                char c = json[index++];
                if (c == '"') return value?.ToString();
                if (c < 32) throw new FormatException();
                if (c != '\\') { value?.Append(c); continue; }
                if (index == json.Length) throw new FormatException();
                c = json[index++];
                if (c == 'u' && index + 4 <= json.Length)
                {
                    ushort code;
                    if (!ushort.TryParse(json.Substring(index, 4), NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out code)) throw new FormatException();
                    value?.Append((char)code);
                    index += 4;
                }
                else
                {
                    int escape = escapes.IndexOf(c);
                    if (escape < 0) throw new FormatException();
                    value?.Append(decoded[escape]);
                }
            }
            throw new FormatException();
        }

        static char Next(string json, ref int index)
        {
            while (index < json.Length && char.IsWhiteSpace(json[index])) ++index;
            return index < json.Length ? json[index] : '\0';
        }

        static void Value(string json, ref int index, int depth, AgentChatJson root)
        {
            if (depth > 32) throw new FormatException();
            char first = Next(json, ref index);
            if (first == '"') { StringValue(json, ref index, false); return; }
            if (first != '{' && first != '[')
            {
                string literal = first == 't' ? "true" : first == 'n' ? "null" : first == 'f' ? "false" : null;
                if (literal != null)
                {
                    if (string.CompareOrdinal(json, index, literal, 0, literal.Length) != 0) throw new FormatException();
                    index += literal.Length;
                    return;
                }
                if (first == '-') ++index;
                if (index < json.Length && json[index] == '0') ++index;
                else Digits(json, ref index);
                if (index < json.Length && json[index] == '.') { ++index; Digits(json, ref index); }
                if (index < json.Length && (json[index] == 'e' || json[index] == 'E'))
                {
                    ++index;
                    if (index < json.Length && (json[index] == '-' || json[index] == '+')) ++index;
                    Digits(json, ref index);
                }
                return;
            }
            char end = first == '{' ? '}' : ']';
            ++index;
            if (Next(json, ref index) == end) { ++index; return; }
            for (;;)
            {
                string key = null;
                if (first == '{')
                {
                    Next(json, ref index);
                    key = StringValue(json, ref index, root != null);
                    if (Next(json, ref index) != ':') throw new FormatException();
                    ++index;
                }
                Next(json, ref index);
                int start = index;
                Value(json, ref index, depth + 1, null);
                if (root != null) root.fields[key] = json.Substring(start, index - start);
                char separator = Next(json, ref index);
                ++index;
                if (separator == end) return;
                if (separator != ',') throw new FormatException();
            }
        }

        static void Digits(string json, ref int index)
        {
            int start = index;
            while (index < json.Length && json[index] >= '0' && json[index] <= '9') ++index;
            if (start == index) throw new FormatException();
        }

        internal static AgentChatJson Parse(string json)
        {
            var result = new AgentChatJson();
            int index = 0;
            if (Next(json, ref index) != '{') throw new FormatException();
            Value(json, ref index, 0, result);
            Next(json, ref index);
            if (index != json.Length) throw new FormatException();
            return result;
        }
    }
}
