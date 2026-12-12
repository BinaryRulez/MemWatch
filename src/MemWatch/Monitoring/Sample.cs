using System;
using System.Collections.Generic;
using System.Text;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>One memory reading. Values are in MB unless noted. See docs/DATA-FORMAT.md.</summary>
    internal sealed class Sample
    {
        /// <summary>Numeric keys, in the order they are written to the data files.</summary>
        public static readonly string[] Keys =
            { "tot", "used", "avail", "com", "lim", "pp", "ppv", "np", "drv", "code", "fc", "mod", "sb", "free", "priv", "pcom", "na", "h", "n", "mc", "vbs", "hv", "gsh", "gde", "ac" };

        public DateTime Time;
        public DateTime BootTime;
        public readonly Dictionary<string, double> V = new Dictionary<string, double>();

        /// <summary>JSON array: [name, private RAM, commit, instance count, handles] aggregated by process name.</summary>
        public string ProcessesJson = "[]";
        /// <summary>JSON array: [name, pid, private RAM, commit, handles] for the biggest individual processes.</summary>
        public string TopPidsJson = "[]";
        /// <summary>JSON array of every process name seen (used to spot known driver suites).</summary>
        public string NamesJson = "[]";
        /// <summary>JSON arrays from <see cref="Gpu"/>: per adapter and per process graphics memory.</summary>
        public string GpuJson = "[]", GpuProcessesJson = "[]";
        /// <summary>Private RAM per process name (not saved; used to spot programs that just started).</summary>
        public readonly Dictionary<string, double> PrivByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        public double this[string key] => V.TryGetValue(key, out var v) ? v : 0;

        public string ToLine()
        {
            var sb = new StringBuilder(1024);
            sb.Append("{\"t\":\"").Append(Json.Ts(Time)).Append("\",\"bt\":\"").Append(Json.Ts(BootTime)).Append('"');
            foreach (var k in Keys) sb.Append(",\"").Append(k).Append("\":").Append(Json.Num(this[k]));
            sb.Append(",\"p\":").Append(ProcessesJson);
            sb.Append(",\"tp\":").Append(TopPidsJson);
            sb.Append(",\"gpu\":").Append(GpuJson);
            sb.Append(",\"gp\":").Append(GpuProcessesJson);
            sb.Append('}');
            return sb.ToString();
        }
    }

    /// <summary>Accumulates readings into 15-minute averages for the long-term history (agg15.jsonl).</summary>
    internal sealed class AggregateBucket
    {
        public readonly string Key;
        private readonly Dictionary<string, double> _sum = new Dictionary<string, double>();
        private int _count;
        private double _max;
        private string _bootTime = "";
        private string _processes = "[]";

        public AggregateBucket(string key)
        {
            Key = key;
            foreach (var k in Sample.Keys) _sum[k] = 0;
        }

        public static string KeyFor(DateTime t, int minutes)
        {
            var m = t.Minute / minutes * minutes;
            return Json.Ts(new DateTime(t.Year, t.Month, t.Day, t.Hour, m, 0));
        }

        public void Add(Sample s)
        {
            foreach (var k in Sample.Keys) _sum[k] += s[k];
            _count++;
            if (s["used"] > _max) _max = s["used"];
            _bootTime = Json.Ts(s.BootTime);
            _processes = s.ProcessesJson;
        }

        public bool IsEmpty => _count == 0;

        public string ToLine()
        {
            var sb = new StringBuilder(1024);
            sb.Append("{\"t\":\"").Append(Key).Append("\",\"bt\":\"").Append(_bootTime).Append('"');
            foreach (var k in Sample.Keys) sb.Append(",\"").Append(k).Append("\":").Append(Json.Num(_sum[k] / _count));
            sb.Append(",\"mx\":").Append(Json.Num(_max));
            sb.Append(",\"c\":").Append(_count);
            sb.Append(",\"p\":").Append(_processes);
            sb.Append('}');
            return sb.ToString();
        }
    }
}
