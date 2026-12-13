// Minimal JSON reader/writer (no Unity dependency). Objects -> Dictionary<string, object> (insertion order kept by
// JsonObject), arrays -> List<object>, numbers -> long or double, plus string/bool/null.
// The writer mimics Python's json.dump(indent=1, ensure_ascii=True), the format mvlib.py writes manifests in.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SifasDownload
{
    /// <summary>Dictionary that remembers key insertion order (manifest field order like mvlib).</summary>
    public class JsonObject : Dictionary<string, object>
    {
        public readonly List<string> Order = new List<string>();
        public new object this[string key]
        {
            get { return base[key]; }
            set { if (!ContainsKey(key)) Order.Add(key); base[key] = value; }
        }
        public new void Add(string key, object value) { this[key] = value; }
        public new bool Remove(string key) { Order.Remove(key); return base.Remove(key); }
    }

    public static class Json
    {
        public static object Parse(string s)
        {
            int p = 0;
            var v = Value(s, ref p);
            Ws(s, ref p);
            if (p != s.Length) throw new FormatException("JSON: trailing data at " + p);
            return v;
        }

        // truncated input (a cut-off index or manifest) ends in a FormatException, not an index exception
        static char At(string s, int p) { if (p >= s.Length) throw new FormatException("JSON: unexpected end"); return s[p]; }

        static void Ws(string s, ref int p) { while (p < s.Length && (s[p] == ' ' || s[p] == '\n' || s[p] == '\r' || s[p] == '\t')) p++; }

        static object Value(string s, ref int p)
        {
            Ws(s, ref p);
            if (p >= s.Length) throw new FormatException("JSON: unexpected end");
            char c = s[p];
            if (c == '{')
            {
                var o = new JsonObject(); p++;
                Ws(s, ref p);
                if (At(s, p) == '}') { p++; return o; }
                while (true)
                {
                    Ws(s, ref p);
                    var k = Str(s, ref p);
                    Ws(s, ref p);
                    if (At(s, p++) != ':') throw new FormatException("JSON: ':' expected at " + p);
                    o[k] = Value(s, ref p);
                    Ws(s, ref p);
                    if (At(s, p) == ',') { p++; continue; }
                    if (At(s, p) == '}') { p++; return o; }
                    throw new FormatException("JSON: ',' or '}' expected at " + p);
                }
            }
            if (c == '[')
            {
                var l = new List<object>(); p++;
                Ws(s, ref p);
                if (At(s, p) == ']') { p++; return l; }
                while (true)
                {
                    l.Add(Value(s, ref p));
                    Ws(s, ref p);
                    if (At(s, p) == ',') { p++; continue; }
                    if (At(s, p) == ']') { p++; return l; }
                    throw new FormatException("JSON: ',' or ']' expected at " + p);
                }
            }
            if (c == '"') return Str(s, ref p);
            if (s.Length - p >= 4 && string.CompareOrdinal(s, p, "true", 0, 4) == 0) { p += 4; return true; }
            if (s.Length - p >= 5 && string.CompareOrdinal(s, p, "false", 0, 5) == 0) { p += 5; return false; }
            if (s.Length - p >= 4 && string.CompareOrdinal(s, p, "null", 0, 4) == 0) { p += 4; return null; }
            int st = p; bool flt = false;
            while (p < s.Length && "+-0123456789.eE".IndexOf(s[p]) >= 0) { if (s[p] == '.' || s[p] == 'e' || s[p] == 'E') flt = true; p++; }
            if (p == st) throw new FormatException("JSON: bad value at " + p);
            var num = s.Substring(st, p - st);
            if (!flt) return long.Parse(num, CultureInfo.InvariantCulture);
            return double.Parse(num, CultureInfo.InvariantCulture);
        }

        static string Str(string s, ref int p)
        {
            if (At(s, p) != '"') throw new FormatException("JSON: string expected at " + p);
            p++;
            var sb = new StringBuilder();
            while (true)
            {
                char c = At(s, p++);
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                char e = At(s, p++);
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u': if (p + 4 > s.Length) throw new FormatException("JSON: unexpected end"); sb.Append((char)Convert.ToInt32(s.Substring(p, 4), 16)); p += 4; break;
                    default: throw new FormatException("JSON: bad escape at " + p);
                }
            }
        }

        // ---- writer ----
        public static string Write(object v, int indent = 1)
        {
            var sb = new StringBuilder();
            W(sb, v, indent, 0);
            return sb.ToString();
        }

        static void Nl(StringBuilder sb, int indent, int level)
        {
            if (indent < 0) return;
            sb.Append('\n'); sb.Append(' ', indent * level);
        }

        static void W(StringBuilder sb, object v, int indent, int level)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is string) { Q(sb, (string)v); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is double || v is float) { sb.Append(Convert.ToDouble(v).ToString("R", CultureInfo.InvariantCulture)); return; }
            if (v is int || v is long || v is uint || v is short || v is ulong) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
            var jo = v as JsonObject;
            var d = v as IDictionary<string, object>;
            if (d != null)
            {
                if (d.Count == 0) { sb.Append("{}"); return; }
                sb.Append('{');
                bool first = true;
                IEnumerable<string> keys = jo != null ? (IEnumerable<string>)jo.Order : d.Keys;
                foreach (var k in keys)
                {
                    if (!first) sb.Append(indent < 0 ? "," : ",");
                    first = false;
                    Nl(sb, indent, level + 1);
                    Q(sb, k); sb.Append(indent < 0 ? ":" : ": ");
                    W(sb, d[k], indent, level + 1);
                }
                Nl(sb, indent, level); sb.Append('}');
                return;
            }
            var l = v as System.Collections.IEnumerable;
            if (l != null)
            {
                var items = new List<object>();
                foreach (var x in l) items.Add(x);
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append('[');
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Nl(sb, indent, level + 1);
                    W(sb, items[i], indent, level + 1);
                }
                Nl(sb, indent, level); sb.Append(']');
                return;
            }
            throw new ArgumentException("JSON: cannot write " + v.GetType());
        }

        static void Q(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c > 0x7e) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ---- typed helpers ----
        public static long L(object o) { return Convert.ToInt64(o, CultureInfo.InvariantCulture); }
        public static int I(object o) { return Convert.ToInt32(o, CultureInfo.InvariantCulture); }
        public static List<object> A(object o) { return (List<object>)o; }
        public static Dictionary<string, object> O(object o) { return (Dictionary<string, object>)o; }
    }
}
