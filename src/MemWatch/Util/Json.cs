using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace MemWatch.Util
{
    /// <summary>Minimal JSON helpers. Data lines are written by hand for speed and a stable key order.</summary>
    internal static class Json
    {
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Str(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append(' ');
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string Num(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
            return v.ToString("0.#", Inv);
        }

        /// <summary>Local timestamp used everywhere in data files: yyyy-MM-ddTHH:mm:ss.</summary>
        public static string Ts(DateTime d) => d.ToString("yyyy-MM-dd'T'HH:mm:ss", Inv);

        public static bool TryParseTs(string s, out DateTime d) =>
            DateTime.TryParseExact(s, "yyyy-MM-dd'T'HH:mm:ss", Inv, DateTimeStyles.AssumeLocal, out d);

        /// <summary>Data lines all start with {"t":"yyyy-MM-ddTHH:mm:ss" so the time can be read without parsing.</summary>
        public static string LineTime(string line)
        {
            if (line != null && line.Length >= 25 && line.StartsWith("{\"t\":\"", StringComparison.Ordinal)) return line.Substring(6, 19);
            return string.Empty;
        }

        private static JavaScriptSerializer NewSerializer() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };

        public static string Serialize(object o) => NewSerializer().Serialize(o);

        public static Dictionary<string, object> ParseObject(string json) => NewSerializer().Deserialize<Dictionary<string, object>>(json);

        public static string GetString(IDictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, Inv) : null;

        public static IEnumerable<Dictionary<string, object>> GetObjects(IDictionary<string, object> d, string key)
        {
            if (d == null || !d.TryGetValue(key, out var v) || !(v is IEnumerable list)) yield break;
            foreach (var item in list)
                if (item is Dictionary<string, object> o) yield return o;
        }
    }
}
