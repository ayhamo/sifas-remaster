// Minimal JSON reader for the UI export (library/ui/export, library/ui/data): objects -> Dictionary<string, object>,
// arrays -> List<object>, numbers -> double, true/false, null, strings. JsonUtility can't read the nested polymorphic trees.
// Malformed text (empty or truncated file, a missing ':' / ',' / bracket, an unknown token, text after the value) throws
// FormatException with the offset; it used to run off the end (IndexOutOfRangeException) or read an unknown token as 0.
// ParseFile is the catching form for files that may be broken: null and one error line.
using System.Collections.Generic;
using System.Globalization;
using System.Text;

public static class MiniJson
{
    public static object Parse(string s)
    {
        if (s == null) throw new System.FormatException("JSON: no text");
        int i = 0; var v = Value(s, ref i); Ws(s, ref i);
        if (i < s.Length) throw Fail(s, i, "text after the value");
        return v;
    }

    // the parsed file, or null when it is missing, unreadable or not valid JSON (logged with the file name)
    public static object ParseFile(string path)
    {
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;
        try { return Parse(System.IO.File.ReadAllText(path)); }
        catch (System.Exception e) { UnityEngine.Debug.LogError("[UI] " + path + " not read: " + e.Message); return null; }
    }

    static System.FormatException Fail(string s, int i, string what) { return new System.FormatException("JSON: " + what + " at offset " + i + " of " + s.Length); }
    static char At(string s, int i) { if (i >= s.Length) throw Fail(s, i, "unexpected end"); return s[i]; }
    static void Expect(string s, ref int i, char c) { if (At(s, i) != c) throw Fail(s, i, "'" + c + "' expected, '" + s[i] + "' found"); i++; }

    static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

    static object Value(string s, ref int i)
    {
        Ws(s, ref i);
        char c = At(s, i);
        if (c == '{')
        {
            var d = new Dictionary<string, object>(); i++; Ws(s, ref i);
            if (At(s, i) == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i); if (At(s, i) != '"') throw Fail(s, i, "key expected");
                var k = Str(s, ref i); Ws(s, ref i); Expect(s, ref i, ':');
                d[k] = Value(s, ref i); Ws(s, ref i);
                if (At(s, i) == ',') { i++; continue; }
                Expect(s, ref i, '}'); return d;
            }
        }
        if (c == '[')
        {
            var l = new List<object>(); i++; Ws(s, ref i);
            if (At(s, i) == ']') { i++; return l; }
            while (true)
            {
                l.Add(Value(s, ref i)); Ws(s, ref i);
                if (At(s, i) == ',') { i++; continue; }
                Expect(s, ref i, ']'); return l;
            }
        }
        if (c == '"') return Str(s, ref i);
        if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
        if (s.Length - i >= 5 && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
        if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
        if (s.Length - i >= 3 && string.CompareOrdinal(s, i, "NaN", 0, 3) == 0) { i += 3; return double.NaN; }
        int st = i;
        while (i < s.Length && "+-0123456789.eEInfity".IndexOf(s[i]) >= 0) i++;
        double d2;
        if (i == st || !double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out d2)) throw Fail(s, st, "value expected");
        return d2;
    }

    static string Str(string s, ref int i)
    {
        var sb = new StringBuilder(); i++;
        while (At(s, i) != '"')
        {
            char c = s[i++];
            if (c != '\\') { sb.Append(c); continue; }
            char e = At(s, i++);
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u':
                    int u;
                    if (i + 4 > s.Length || !int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out u)) throw Fail(s, i, "bad \\u escape");
                    sb.Append((char)u); i += 4; break;
                default: sb.Append(e); break;
            }
        }
        i++;
        return sb.ToString();
    }

    // Accessors that tolerate missing keys / wrong types.
    public static Dictionary<string, object> O(this object o, string k) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }
    public static List<object> L(this object o, string k) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) ? v as List<object> : null; }
    public static string S(this object o, string k) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) && v != null ? (v is string ? (string)v : System.Convert.ToString(v, CultureInfo.InvariantCulture)) : null; }
    public static double N(this object o, string k, double def = 0) { var d = o as Dictionary<string, object>; object v; if (d == null || !d.TryGetValue(k, out v) || v == null) return def; if (v is double) return (double)v; if (v is bool) return (bool)v ? 1 : 0; double r; return double.TryParse(v as string, NumberStyles.Float, CultureInfo.InvariantCulture, out r) ? r : def; }
    public static bool B(this object o, string k, bool def = false) { var d = o as Dictionary<string, object>; object v; if (d == null || !d.TryGetValue(k, out v) || v == null) return def; if (v is bool) return (bool)v; if (v is double) return (double)v != 0; return def; }
    public static bool Has(this object o, string k) { var d = o as Dictionary<string, object>; return d != null && d.ContainsKey(k) && d[k] != null; }
}
