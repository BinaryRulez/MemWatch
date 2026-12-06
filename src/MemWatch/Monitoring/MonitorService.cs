using System;
using System.Threading;
using MemWatch.UI;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>Background loop: one reading per minute, event log import every 5 minutes, daily retention.</summary>
    internal sealed class MonitorService : IDisposable
    {
        public const int SampleSeconds = 60;
        private const int EventEveryTicks = 5;

        private readonly Store _store;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private Thread _thread;
        private int _tick;

        /// <summary>Raised on the worker thread after each successful reading.</summary>
        public event Action<Sample> SampleTaken;

        /// <summary>Set while the dashboard is likely open: data.js is then refreshed every 2 minutes.</summary>
        public DateTime DashboardOpenedAt { get; set; } = DateTime.MinValue;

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
                SampleTaken?.Invoke(s);
            }
            catch (Exception ex) { Log.Error("Reading", ex); }

            _tick++;
            if (_tick % EventEveryTicks == 1) EventCollector.Update(_store);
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
