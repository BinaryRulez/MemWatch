using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Finds which loaded driver files contain a pool tag, the way <c>findstr /m /l TAG drivers\*.sys</c> does.
    /// Results are cached in data\tagmap.json: { "Tag ": [["nvlddmkm.sys", "NVIDIA Corporation", "NVIDIA Windows Kernel Mode Driver…", "32.0.15.6094"], …] }.
    /// </summary>
    internal static class TagResolver
    {
        private static readonly object Sync = new object();
        private static Dictionary<string, List<string[]>> _map;
        private static DateTime _loaded;

        public static string MapFile => Path.Combine(AppInfo.DataDir, "tagmap.json");

        /// <summary>The cached map as JSON for data.js.</summary>
        public static string MapJson()
        {
            lock (Sync)
            {
                EnsureLoaded();
                return Util.Json.Serialize(_map);
            }
        }

        /// <summary>Scans the loaded drivers for the tags that are not in the cache yet (slow: run in the background).</summary>
        public static void Resolve(IEnumerable<string> tags)
        {
            List<string> pending;
            lock (Sync)
            {
                EnsureLoaded();
                pending = tags.Where(t => t != null && t.Length == 4 && t.Trim().Length >= 2 && !_map.ContainsKey(t)).Distinct().ToList();
            }
            if (pending.Count == 0) return;
            var found = pending.ToDictionary(t => t, t => new List<string[]>());
            var needles = pending.Select(t => (Tag: t, Bytes: Encoding.ASCII.GetBytes(t))).ToList();
            foreach (var file in DriverFiles())
            {
                byte[] data;
                try { data = File.ReadAllBytes(file); } catch { continue; }
                string[] info = null;
                foreach (var n in needles)
                {
                    if (IndexOf(data, n.Bytes) < 0) continue;
                    info = info ?? Describe(file);
                    found[n.Tag].Add(info);
                }
            }
            lock (Sync)
            {
                foreach (var kv in found)
                {
                    var files = kv.Value.GroupBy(x => x[0]).Select(g => g.First()).OrderBy(x => x[0]).ToList();
                    // A tag found in many files is a common string, not a useful lead.
                    _map[kv.Key] = files.Count > 8 ? new List<string[]> { new[] { "*", files.Count.ToString(Util.Json.Inv) } } : files;
                }
                try { File.WriteAllText(MapFile, Util.Json.Serialize(_map), new UTF8Encoding(false)); } catch (Exception ex) { Log.Error("tagmap", ex); }
            }
        }

        private static void EnsureLoaded()
        {
            if (_map != null && (DateTime.Now - _loaded).TotalDays < 7) return;
            _map = new Dictionary<string, List<string[]>>();
            _loaded = DateTime.Now;
            try
            {
                if (!File.Exists(MapFile)) return;
                // Forget the cache after a week: drivers get updated.
                if ((DateTime.Now - File.GetLastWriteTime(MapFile)).TotalDays > 7) return;
                foreach (var kv in Util.Json.ParseObject(File.ReadAllText(MapFile, Encoding.UTF8)))
                    if (kv.Value is System.Collections.IEnumerable list && !(kv.Value is string))
                        _map[kv.Key] = list.Cast<object>().OfType<System.Collections.IEnumerable>()
                            .Select(e => e.Cast<object>().Select(o => Convert.ToString(o, Util.Json.Inv)).ToArray())
                            .Where(a => a.Length >= 1).ToList();
            }
            catch (Exception ex) { Log.Error("tagmap load", ex); }
        }

        /// <summary>Files of the running kernel drivers (Win32_SystemDriver), plus the drivers folder as a fallback.</summary>
        private static IEnumerable<string> DriverFiles()
        {
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var d in Collector.Query("SELECT PathName FROM Win32_SystemDriver WHERE State='Running'"))
                {
                    var p = NormalizePath(d["PathName"] as string);
                    if (p != null && File.Exists(p)) files.Add(p);
                }
            }
            catch (Exception ex) { Log.Error("Driver list", ex); }
            if (files.Count == 0)
            {
                try { foreach (var f in Directory.GetFiles(Path.Combine(Environment.SystemDirectory, "drivers"), "*.sys")) files.Add(f); }
                catch (Exception ex) { Log.Error("Driver folder", ex); }
            }
            return files;
        }

        private static string[] Describe(string file)
        {
            var name = Path.GetFileName(file).ToLowerInvariant();
            try
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(file);
                return new[] { name, (v.CompanyName ?? "").Trim(), (v.FileDescription ?? "").Trim(), (v.FileVersion ?? "").Trim() };
            }
            catch { return new[] { name, "", "", "" }; }
        }

        public static string NormalizePath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            p = p.Trim().Trim('"');
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p.Substring(4);
            if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(win, p.Substring(12));
            else if (p.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(win, p);
            else if (p.StartsWith(@"\Windows\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(Path.GetPathRoot(win), p.Substring(1));
            return p;
        }

        private static int IndexOf(byte[] hay, byte[] needle)
        {
            var first = needle[0];
            var last = hay.Length - needle.Length;
            for (var i = 0; i <= last; i++)
            {
                if (hay[i] != first) continue;
                var j = 1;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }
    }
}
