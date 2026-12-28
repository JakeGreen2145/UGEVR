using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Ugevr
{
    // Only JSON primitives, arrays and maps cross the session boundary. No type
    // binding, property getters, Unity objects or request-supplied file names.
    internal sealed class AgentJson : Dictionary<string, object>
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        const int RequestLimit = 16384;

        internal static string Timestamp()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", Invariant);
        }

        internal void Publish(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, ToString(), Utf8);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static AgentJson Read(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length > RequestLimit) throw new FormatException("Oversize agent request.");
                var data = new BinaryReader(file).ReadBytes(RequestLimit + 1);
                if (data.Length > RequestLimit) throw new FormatException("Oversize agent request.");
                return Parse(Utf8.GetString(data).TrimStart('\ufeff'));
            }
        }

        internal T Get<T>(string key, T fallback)
        {
            object value;
            if (!TryGetValue(key, out value) || value == null) return fallback;
            if (!(value is T)) throw new FormatException("Invalid " + key);
            return (T)value;
        }

        internal int Integer(string key, int fallback, int low, int high)
        {
            double value = Get<double>(key, fallback);
            if (Math.Truncate(value) != value) throw new FormatException("Expected integer " + key);
            return (int)Math.Max(low, Math.Min(high, value));
        }

        public override string ToString()
        {
            var result = new StringBuilder();
            Write(result, this);
            return result.ToString();
        }

        static void Write(StringBuilder output, object value)
        {
            if (value == null) output.Append("null");
            else if (value is bool) output.Append((bool)value ? "true" : "false");
            else if (value is string)
            {
                output.Append('"');
                foreach (char c in (string)value)
                {
                    if (c == '"' || c == '\\') output.Append('\\').Append(c);
                    else if (c < 32 || Char.IsSurrogate(c)) output.Append("\\u").Append(((int)c).ToString("x4", Invariant));
                    else output.Append(c);
                }
                output.Append('"');
            }
            else if (value is AgentJson)
            {
                output.Append('{');
                bool first = true;
                foreach (var field in (AgentJson)value)
                {
                    if (!first) output.Append(',');
                    Write(output, field.Key);
                    Write(output.Append(':'), field.Value);
                    first = false;
                }
                output.Append('}');
            }
            else if (value is IEnumerable)
            {
                output.Append('[');
                bool first = true;
                foreach (var item in (IEnumerable)value)
                {
                    if (!first) output.Append(',');
                    Write(output, item);
                    first = false;
                }
                output.Append(']');
            }
            else if (value is float || value is double)
            {
                double number = Convert.ToDouble(value, Invariant);
                output.Append(Double.IsNaN(number) || Double.IsInfinity(number) ? "null" :
                    ((IFormattable)value).ToString("R", Invariant));
            }
            else if (value is int || value is long || value is uint || value is ulong)
                output.Append(Convert.ToString(value, Invariant));
            else throw new ArgumentException("Unsupported JSON value.");
        }

        internal static AgentJson Parse(string text)
        {
            if (text.Length > RequestLimit) throw new FormatException("Oversize agent request.");
            var parser = new Reader(text);
            var result = parser.Value(0) as AgentJson;
            if (result == null || parser.Peek() != -1) throw new FormatException("Expected one JSON object.");
            return result;
        }

        sealed class Reader
        {
            readonly string text;
            int offset, tokens;
            internal Reader(string source) { text = source; }

            internal int Peek()
            {
                while (offset < text.Length && " \t\n\r".IndexOf(text[offset]) >= 0) ++offset;
                return offset == text.Length ? -1 : text[offset];
            }

            bool Take(char c)
            {
                if (Peek() != c) return false;
                ++offset;
                return true;
            }

            string StringValue()
            {
                if (!Take('"')) throw new FormatException("Missing string.");
                var value = new StringBuilder();
                while (offset < text.Length && value.Length <= 1024)
                {
                    char c = text[offset++];
                    if (c == '"') return value.ToString();
                    if (c < 32) break;
                    if (c == '\\')
                    {
                        if (offset == text.Length) break;
                        c = text[offset++];
                        int code = "\"\\/bfnrt".IndexOf(c);
                        if (code >= 0) c = "\"\\/\b\f\n\r\t"[code];
                        else if (c == 'u' && offset + 4 <= text.Length)
                        {
                            c = (char)UInt16.Parse(text.Substring(offset, 4), NumberStyles.AllowHexSpecifier, Invariant);
                            offset += 4;
                        }
                        else break;
                    }
                    value.Append(c);
                }
                throw new FormatException("Invalid or oversized string.");
            }

            internal object Value(int depth)
            {
                if (depth > 4 || ++tokens > 256) throw new FormatException("Agent request too complex.");
                if (Take('{'))
                {
                    var map = new AgentJson();
                    if (Take('}')) return map;
                    do
                    {
                        string key = StringValue();
                        if (map.ContainsKey(key) || !Take(':')) throw new FormatException("Invalid or duplicate key.");
                        map.Add(key, Value(depth + 1));
                    } while (Take(','));
                    if (!Take('}')) throw new FormatException("Missing }.");
                    return map;
                }
                if (Take('['))
                {
                    var array = new List<object>();
                    if (Take(']')) return array;
                    do { array.Add(Value(depth + 1)); } while (Take(','));
                    if (!Take(']')) throw new FormatException("Missing ].");
                    return array;
                }
                if (Peek() == '"') return StringValue();
                int start = offset;
                while (offset < text.Length && " \t\r\n,]}".IndexOf(text[offset]) < 0) ++offset;
                string token = text.Substring(start, offset - start);
                if (token == "null") return null;
                if (token == "true") return true;
                if (token == "false") return false;
                double number;
                if (token.Length > 64 || !System.Text.RegularExpressions.Regex.IsMatch(token,
                    @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?$") ||
                    !Double.TryParse(token, NumberStyles.Float, Invariant, out number) || Double.IsInfinity(number))
                    throw new FormatException("Invalid JSON number.");
                return number;
            }
        }
    }

    internal sealed class AgentPins<T> where T : class
    {
        internal readonly List<T> Items = new List<T>(16);
        internal bool Pin(T item)
        {
            if (item == null) return false;
            if (Items.Contains(item)) return true;
            if (Items.Count == 16) return false;
            Items.Add(item);
            return true;
        }
    }

    internal sealed class AgentSceneQuery
    {
        internal const int MaxNodes = 4096, MaxNearby = 48;
        internal readonly string Id, Component;
        readonly string name, tag;
        readonly bool inactive;
        readonly int layer;
        internal readonly double Radius;
        internal readonly int Limit;
        internal readonly AgentJson Inspect;
        internal int Scanned;
        internal bool Truncated;

        internal AgentSceneQuery(AgentJson request)
        {
            Id = request.Get("request_id", "");
            name = request.Get("name_contains", "");
            Component = request.Get("component_contains", "");
            tag = request.Get("tag", "");
            inactive = request.Get("include_inactive", false);
            layer = request.Integer("layer", -1, -2, 32);
            Radius = request.Get("radius_meters", Double.PositiveInfinity);
            if ((layer < 0 && request.ContainsKey("layer") && request["layer"] != null) || layer > 31 || Radius < 0)
                throw new FormatException("Invalid layer or radius.");
            Limit = request.Integer("max_results", 100, 1, 100);
            Inspect = request.Get<AgentJson>("inspect_selector", null);
            if (Inspect != null)
            {
                var path = Inspect.Get<List<object>>("path", null);
                var indices = Inspect.Get<List<object>>("sibling_indices", null);
                if (Inspect.Get<string>("scene", null) == null || path == null || indices == null ||
                    path.Count == 0 || path.Count > 32 || path.Count != indices.Count ||
                    path.Exists(p => !(p is string)) || indices.Exists(i => !(i is double) ||
                        (double)i < 0 || (double)i > Int32.MaxValue || Math.Truncate((double)i) != (double)i))
                    throw new FormatException("Invalid inspect_selector.");
            }
        }

        internal bool Visit()
        {
            if (Scanned == MaxNodes) { Truncated = true; return false; }
            ++Scanned;
            return true;
        }

        internal bool Matches(string objectName, bool active, int objectLayer, string objectTag, double distance)
        {
            if (Inspect != null)
            {
                var path = (List<object>)Inspect["path"];
                if (objectName != (string)path[path.Count - 1]) return false;
            }
            return (active || inactive || Inspect != null) && (layer < 0 || layer == objectLayer) &&
                (tag.Length == 0 || tag == objectTag) && distance <= Radius &&
                objectName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal bool MatchesComponent(string type)
        {
            return type.IndexOf(Component, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal bool MatchesSelector(string scene, string[] path, int[] indices)
        {
            var expected = (List<object>)Inspect["path"];
            var siblings = (List<object>)Inspect["sibling_indices"];
            if (scene != (string)Inspect["scene"] || expected.Count != path.Length) return false;
            for (int i = 0; i < path.Length; ++i)
                if ((string)expected[i] != path[i] || (double)siblings[i] != indices[i]) return false;
            return true;
        }
    }
}
