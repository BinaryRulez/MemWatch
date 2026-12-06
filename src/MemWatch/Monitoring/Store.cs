using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Persists readings and events as JSON lines (compatible with the original PowerShell MemWatch):
    ///   data\minute\yyyy-MM-dd.jsonl  one reading per minute
    ///   data\agg15.jsonl              15-minute averages (long-term history)
    ///   data\events.jsonl             boots, shutdowns, sessions, sleep...
    /// Keeps the recent part in memory to produce web\data.js for the dashboard. Thread-safe.
    /// </summary>
    internal sealed class Store
    {
        public const int RetentionDays = 90;
        public const int MinuteHours = 48;
        public const int AggMinutes = 15;
        public const int ExportDays = 14;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        public readonly object Sync = new object();

        private readonly List<string> _minLines = new List<string>();
        private List<string> _aggLines = new List<string>();
        private List<string> _evLines = new List<string>();
        private AggregateBucket _bucket;
        private string _lastMaintenance = "";

        public string AggFile => Path.Combine(AppInfo.DataDir, "agg15.jsonl");
        public string EventsFile => Path.Combine(AppInfo.DataDir, "events.jsonl");
        private string StateFile => Path.Combine(AppInfo.DataDir, "state.json");

        public Sample Last { get; private set; }
        public string NamesJson { get; private set; } = "[]";
        public string SysJson { get; set; } = "{}";
        public StoreState State { get; } = new StoreState();

        public sealed class StoreState
        {
            public long MaxRecordId;
            public string LastEventTime = "";
        }

        // ------------------------------------------------------------------ loading
        public void Load()
        {
            lock (Sync)
            {
                AppInfo.EnsureDirectories();
                var cut = Json.Ts(DateTime.Now.AddHours(-MinuteHours));
                var firstDay = DateTime.Now.AddDays(-3).ToString("yyyy-MM-dd", Json.Inv);
                foreach (var f in Directory.GetFiles(AppInfo.MinuteDir, "*.jsonl").OrderBy(f => f, StringComparer.Ordinal))
                {
                    if (string.CompareOrdinal(Path.GetFileNameWithoutExtension(f), firstDay) < 0) continue;
                    foreach (var l in ReadLines(f))
                        if (string.CompareOrdinal(Json.LineTime(l), cut) >= 0) _minLines.Add(l);
                }
                var aggCut = Json.Ts(DateTime.Now.AddDays(-RetentionDays));
                _aggLines = ReadLines(AggFile).Where(l => string.CompareOrdinal(Json.LineTime(l), aggCut) >= 0).ToList();
                _evLines = ReadLines(EventsFile).Where(l => Json.LineTime(l).Length > 0).ToList();
                try
                {
                    if (File.Exists(StateFile))
                    {
                        var d = Json.ParseObject(File.ReadAllText(StateFile, Encoding.UTF8));
                        if (d.TryGetValue("maxRid", out var r) && r != null) State.MaxRecordId = Convert.ToInt64(r, Json.Inv);
                        State.LastEventTime = Json.GetString(d, "lastEvTime") ?? "";
                    }
                }
                catch (Exception ex) { Log.Error("state.json", ex); }
            }
        }

        private static IEnumerable<string> ReadLines(string path)
        {
            if (!File.Exists(path)) return Enumerable.Empty<string>();
            try { return File.ReadAllLines(path, Encoding.UTF8).Where(l => l.Length > 0).ToList(); }
            catch (Exception ex) { Log.Error("Read " + path, ex); return Enumerable.Empty<string>(); }
        }

        public void SaveState()
        {
            lock (Sync)
            {
                try
                {
                    File.WriteAllText(StateFile, "{\"maxRid\":" + State.MaxRecordId + ",\"lastEvTime\":" + Json.Str(State.LastEventTime) + "}", Utf8);
                }
                catch (Exception ex) { Log.Error("Save state", ex); }
            }
        }

        // ------------------------------------------------------------------ writing
        public void AddSample(Sample s)
        {
            lock (Sync)
            {
                var line = s.ToLine();
                File.AppendAllText(Path.Combine(AppInfo.MinuteDir, s.Time.ToString("yyyy-MM-dd", Json.Inv) + ".jsonl"), line + "\n", Utf8);
                _minLines.Add(line);
                var cut = Json.Ts(DateTime.Now.AddHours(-MinuteHours));
                var drop = 0;
                while (drop < _minLines.Count && string.CompareOrdinal(Json.LineTime(_minLines[drop]), cut) < 0) drop++;
                if (drop > 0) _minLines.RemoveRange(0, drop);

                var key = AggregateBucket.KeyFor(s.Time, AggMinutes);
                if (_bucket != null && _bucket.Key != key) FlushBucketLocked();
                if (_bucket == null) _bucket = new AggregateBucket(key);
                _bucket.Add(s);

                Last = s;
                NamesJson = s.NamesJson;
            }
        }

        public void FlushBucket()
        {
            lock (Sync) FlushBucketLocked();
        }

        private void FlushBucketLocked()
        {
            if (_bucket == null || _bucket.IsEmpty) { _bucket = null; return; }
            var line = _bucket.ToLine();
            try { File.AppendAllText(AggFile, line + "\n", Utf8); } catch (Exception ex) { Log.Error("agg15", ex); }
            _aggLines.Add(line);
            _bucket = null;
        }

        public void AddEvent(DateTime time, string kind, string detail, string source, long recordId)
        {
            var line = "{\"t\":\"" + Json.Ts(time) + "\",\"k\":" + Json.Str(kind) + ",\"d\":" + Json.Str(detail ?? "") +
                       ",\"src\":" + Json.Str(source) + ",\"rid\":" + recordId + "}";
            lock (Sync)
            {
                try { File.AppendAllText(EventsFile, line + "\n", Utf8); } catch (Exception ex) { Log.Error("events", ex); }
                _evLines.Add(line);
            }
        }

        public void AddAppEvent(string kind, string detail = "") => AddEvent(DateTime.Now, kind, detail, "app", 0);

        // ------------------------------------------------------------------ dashboard data
        public void WriteDataJs(string path)
        {
            string text;
            lock (Sync)
            {
                var sb = new StringBuilder(4 * 1024 * 1024);
                sb.Append("window.MW={\"ver\":").Append(Json.Str(AppInfo.VersionText))
                  .Append(",\"gen\":").Append(Json.Str(Json.Ts(DateTime.Now)))
                  .Append(",\"lang\":").Append(Json.Str(L.Lang))
                  .Append(",\"host\":").Append(Json.Str(Environment.MachineName))
                  .Append(",\"repo\":").Append(Json.Str(AppInfo.RepoUrl))
                  .Append(",\"sampleSec\":60,\"aggMin\":").Append(AggMinutes)
                  .Append(",\"retention\":").Append(RetentionDays)
                  .Append(",\"minuteHours\":").Append(MinuteHours)
                  .Append(",\"dataDir\":").Append(Json.Str(AppInfo.DataDir))
                  .Append(",\"sys\":").Append(SysJson)
                  .Append(",\"names\":").Append(NamesJson);
                sb.Append(",\n\"min\":[").Append(string.Join(",\n", _minLines)).Append(']');
                sb.Append(",\n\"agg\":[").Append(string.Join(",\n", _aggLines)).Append(']');
                sb.Append(",\n\"ev\":[").Append(string.Join(",\n", _evLines)).Append(']');
                sb.Append("};\n");
                text = sb.ToString();
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, Utf8);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        /// <summary>Lines for the export summary: long-term averages older than the minute window, then minute readings.</summary>
        public List<string> HistoryLines()
        {
            lock (Sync)
            {
                var firstMin = _minLines.Count > 0 ? Json.LineTime(_minLines[0]) : null;
                var list = _aggLines.Where(l => firstMin == null || string.CompareOrdinal(Json.LineTime(l), firstMin) < 0).ToList();
                list.AddRange(_minLines);
                return list;
            }
        }

        // ------------------------------------------------------------------ retention
        public void DailyMaintenance()
        {
            var today = DateTime.Now.ToString("yyyy-MM-dd", Json.Inv);
            if (_lastMaintenance == today) return;
            _lastMaintenance = today;
            lock (Sync)
            {
                try
                {
                    var cutDay = DateTime.Now.AddDays(-RetentionDays).ToString("yyyy-MM-dd", Json.Inv);
                    foreach (var f in Directory.GetFiles(AppInfo.MinuteDir, "*.jsonl"))
                        if (string.CompareOrdinal(Path.GetFileNameWithoutExtension(f), cutDay) < 0) File.Delete(f);

                    var cut = Json.Ts(DateTime.Now.AddDays(-RetentionDays));
                    var aggKeep = _aggLines.Where(l => string.CompareOrdinal(Json.LineTime(l), cut) >= 0).ToList();
                    if (aggKeep.Count != _aggLines.Count) { _aggLines = aggKeep; File.WriteAllText(AggFile, string.Join("\n", aggKeep) + "\n", Utf8); }
                    var evKeep = _evLines.Where(l => string.CompareOrdinal(Json.LineTime(l), cut) >= 0).ToList();
                    if (evKeep.Count != _evLines.Count) { _evLines = evKeep; File.WriteAllText(EventsFile, string.Join("\n", evKeep) + "\n", Utf8); }
                }
                catch (Exception ex) { Log.Error("Maintenance", ex); }
            }
            Log.Trim();
        }
    }
}
