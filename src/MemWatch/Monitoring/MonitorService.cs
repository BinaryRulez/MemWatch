using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using MemWatch.Native;
using MemWatch.UI;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Background loop: one reading per minute, pool tags every 15 minutes, event log import every 5 minutes,
    /// driver lookup for pool tags every hour, daily retention.
    /// </summary>
    internal sealed class MonitorService : IDisposable
    {
        public const int SampleSeconds = 60;
        private const int EventEveryTicks = 5;
        private const int PoolTagMinutes = 15;
        /// <summary>A program crossing this private RAM is recorded as a "large program started" event.</summary>
        private const double BigProcessMB = 300;
        private static readonly Regex NotPrograms = new Regex(@"^(Memory Compression|MemCompression|Secure System|System|Registry|LsaIso)$", RegexOptions.IgnoreCase);

        private readonly Store _store;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private Thread _thread;
        private int _tick;
        private DateTime _lastPoolTags = DateTime.MinValue;
        private DateTime _lastResolve = DateTime.MinValue;
        private int _resolving;
        private readonly HashSet<string> _trackedTags = new HashSet<string>(StringComparer.Ordinal);
        private DateTime _trackedBoot;
        private List<PoolTags.Tag> _baselineTags;
        private readonly Dictionary<string, DateTime> _lastBig = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _bigNow;

        /// <summary>Raised on the worker thread after each successful reading.</summary>
        public event Action<Sample> SampleTaken;

        /// <summary>Set while the dashboard is likely open: data.js is then refreshed every 2 minutes.</summary>
        public DateTime DashboardOpenedAt { get; set; } = DateTime.MinValue;

        /// <summary>False in --once mode: no "large program" events, no driver scan.</summary>
        public bool Interactive { get; set; } = true;

        public MonitorService(Store store) { _store = store; }

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "MemWatch monitor" };
            _thread.Start();
        }

        /// <summary>Takes one reading synchronously (used by --once and by the first tick).</summary>
        public Sample Tick()
        {
            Sample s = null;
            try
            {
                s = Collector.Take();
                _store.AddSample(s);
                if (Interactive) DetectBigPrograms(s);
                SampleTaken?.Invoke(s);
            }
            catch (Exception ex) { Log.Error("Reading", ex); }

            _tick++;
            if ((DateTime.Now - _lastPoolTags).TotalMinutes >= PoolTagMinutes - 0.5 || _tick == 1) ReadPoolTags(s);
            if (_tick % EventEveryTicks == 1) EventCollector.Update(_store);
            if (Interactive && (DateTime.Now - _lastResolve).TotalMinutes >= 60 && _trackedTags.Count > 0) ResolveTagsInBackground();
            var dashRecent = (DateTime.Now - DashboardOpenedAt).TotalHours < 3;
            if ((dashRecent && _tick % 2 == 0) || _tick % 15 == 0)
            {
                try { _store.WriteDataJs(Dashboard.DataJsPath); } catch (Exception ex) { Log.Error("data.js", ex); }
            }
            if (_tick % 60 == 1) RefreshSystemInfo();
            _store.DailyMaintenance();
            return s;
        }

        public void RefreshSystemInfo()
        {
            try { _store.SysJson = Json.Serialize(SystemInfo.Build(false)); } catch (Exception ex) { Log.Error("System info", ex); }
            try
            {
                _store.AdvancedEnabled = Advanced.TaskExists();
                // Restarts the helper if it stopped (after an update, for instance). The task ignores a second instance.
                if (_store.AdvancedEnabled && Interactive && _tick > 1) Advanced.StartTask();
            }
            catch (Exception ex) { Log.Error("Advanced status", ex); }
        }

        // ------------------------------------------------------------------ pool tags
        private void ReadPoolTags(Sample s)
        {
            _lastPoolTags = DateTime.Now;
            var boot = s?.BootTime ?? Advanced.BootTime();
            try
            {
                var tags = PoolTags.Query();
                if (boot != _trackedBoot)
                {
                    _trackedBoot = boot;
                    _trackedTags.Clear();
                    _baselineTags = tags;
                }
                // Follow the biggest tags and the fastest growing ones since MemWatch started in this kernel session.
                foreach (var t in tags.OrderByDescending(t => t.Total).Take(50)) _trackedTags.Add(t.Name);
                if (_baselineTags != null)
                {
                    var before = _baselineTags.ToDictionary(t => t.Name, t => t.Total);
                    foreach (var t in tags.OrderByDescending(t => t.Total - (before.TryGetValue(t.Name, out var b) ? b : 0)).Take(20))
                        _trackedTags.Add(t.Name);
                }
                if (_trackedTags.Count > 200)
                {
                    var keep = new HashSet<string>(tags.OrderByDescending(t => t.Total).Take(150).Select(t => t.Name));
                    _trackedTags.RemoveWhere(n => !keep.Contains(n));
                }
                _store.AddPoolTags(PoolTags.ToLine(DateTime.Now, boot, tags, _trackedTags));
                _store.PoolTagStatus = "ok";
                TryDelete(Advanced.PoolTagsDeniedMarker);
            }
            catch (NativeQueryException ex) when (ex.IsAccessProblem)
            {
                if (_store.PoolTagStatus != "denied") Log.Write("Pool tags: " + ex.Message + " (the advanced-measurements helper will read them if enabled)");
                _store.PoolTagStatus = "denied";
                try { File.WriteAllText(Advanced.PoolTagsDeniedMarker, Json.Ts(DateTime.Now)); } catch { }
            }
            catch (Exception ex)
            {
                if (_store.PoolTagStatus == "ok" || _store.PoolTagStatus == "") Log.Error("Pool tags", ex);
                _store.PoolTagStatus = ex.Message;
            }
        }

        private void ResolveTagsInBackground()
        {
            if (Interlocked.Exchange(ref _resolving, 1) == 1) return;
            _lastResolve = DateTime.Now;
            var tags = _trackedTags.ToList();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { TagResolver.Resolve(tags); }
                catch (Exception ex) { Log.Error("Tag lookup", ex); }
                finally { Interlocked.Exchange(ref _resolving, 0); }
            });
        }

        // ------------------------------------------------------------------ large programs starting (games, VMs…)
        private void DetectBigPrograms(Sample s)
        {
            var now = new HashSet<string>(s.PrivByName.Where(kv => kv.Value >= BigProcessMB && !NotPrograms.IsMatch(kv.Key)).Select(kv => kv.Key),
                StringComparer.OrdinalIgnoreCase);
            if (_bigNow != null)
            {
                foreach (var n in now)
                {
                    if (_bigNow.Contains(n)) continue;
                    // Once per program per 30 minutes, so a program hovering around the threshold does not flood the list.
                    if (_lastBig.TryGetValue(n, out var last) && (s.Time - last).TotalMinutes < 30) continue;
                    _store.AddAppEvent("proc_big", n + " (" + Math.Round(s.PrivByName[n]).ToString(Json.Inv) + " MB)");
                }
            }
            foreach (var n in now) _lastBig[n] = s.Time;
            _bigNow = now;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private void Loop()
        {
            while (true)
            {
                Tick();
                // Align on the next minute boundary.
                var now = DateTime.Now;
                var wait = TimeSpan.FromSeconds(SampleSeconds - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond);
                if (wait < TimeSpan.FromSeconds(5)) wait += TimeSpan.FromSeconds(SampleSeconds);
                if (_stop.WaitOne(wait)) return;
            }
        }

        public void Dispose()
        {
            _stop.Set();
            try { _thread?.Join(3000); } catch { }
            _store.FlushBucket();
        }
    }
}
