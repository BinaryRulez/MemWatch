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
        private Dictionary<string, DateTime> _firstSeen;
        private readonly HashSet<string> _announced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex SystemProcesses = new Regex(@"^(svchost|TiWorker|TrustedInstaller|MemWatch|MsMpEng|MpDefenderCoreService|SearchHost|SearchIndexer|dwm|csrss|services|lsass|WmiPrvSE|explorer|RuntimeBroker|ShellExperienceHost|StartMenuExperienceHost|sihost|ctfmon|audiodg|spoolsv|wuauclt|MoUsoCoreWorker|CompatTelRunner)$", RegexOptions.IgnoreCase);

        /// <summary>Raised on the worker thread after each successful reading.</summary>
        public event Action<Sample> SampleTaken;

        /// <summary>When the dashboard was last opened: data.js is rewritten after every reading for 10 minutes, then as long as its window is open.</summary>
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
            // While the dashboard is open, data.js is rewritten after every reading: the page reloads itself when it changes.
            var dashOpen = (DateTime.Now - DashboardOpenedAt).TotalMinutes < 10 || Dashboard.IsOpen();
            if (dashOpen || _tick % 15 == 0)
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
        /// <summary>
        /// A program counts as "started" when it reaches the threshold within 15 minutes of appearing. Programs that were
        /// already running (svchost growing, an update worker…) and Windows / MemWatch processes are left out.
        /// </summary>
        private void DetectBigPrograms(Sample s)
        {
            var now = s.Time;
            if (_firstSeen != null)
            {
                foreach (var kv in s.PrivByName)
                {
                    var n = kv.Key;
                    if (!_firstSeen.ContainsKey(n)) _firstSeen[n] = now;
                    if (kv.Value < BigProcessMB || NotPrograms.IsMatch(n) || SystemProcesses.IsMatch(n) || _announced.Contains(n)) continue;
                    if ((now - _firstSeen[n]).TotalMinutes > 15) continue;
                    _announced.Add(n);
                    _store.AddAppEvent("proc_big", n + " (" + Math.Round(kv.Value).ToString(Json.Inv) + " MB)");
                }
                // Forget programs that closed, so their next start is seen again.
                foreach (var gone in _firstSeen.Keys.Where(n => !s.PrivByName.ContainsKey(n)).ToList())
                {
                    _firstSeen.Remove(gone);
                    _announced.Remove(gone);
                }
            }
            else
            {
                // First reading: everything already running counts as "seen long ago".
                _firstSeen = s.PrivByName.Keys.ToDictionary(n => n, n => DateTime.MinValue, StringComparer.OrdinalIgnoreCase);
            }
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
