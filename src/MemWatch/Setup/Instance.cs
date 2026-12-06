using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using MemWatch.Util;

namespace MemWatch.Setup
{
    /// <summary>Single-instance coordination between the tray app and the installer / updater.</summary>
    internal static class Instance
    {
        public const string MutexName = @"Local\MemWatch.Tray";
        public const string ExitEventName = @"Local\MemWatch.Exit";
        public const string ShowEventName = @"Local\MemWatch.Show";

        public static bool IsTrayRunning()
        {
            if (Mutex.TryOpenExisting(MutexName, out var m)) { m.Dispose(); return true; }
            return false;
        }

        public static bool Signal(string eventName)
        {
            if (!EventWaitHandle.TryOpenExisting(eventName, out var ev)) return false;
            using (ev) ev.Set();
            return true;
        }

        /// <summary>Asks the running tray app to exit (without touching autostart), then kills leftovers.</summary>
        public static void StopRunning(TimeSpan timeout)
        {
            try
            {
                if (Signal(ExitEventName))
                {
                    var sw = Stopwatch.StartNew();
                    while (IsTrayRunning() && sw.Elapsed < timeout) Thread.Sleep(200);
                }
                var self = Process.GetCurrentProcess().Id;
                var installed = Path.GetFullPath(AppInfo.InstalledExe);
                foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.ExeName)))
                {
                    using (p)
                    {
                        if (p.Id == self) continue;
                        try
                        {
                            if (string.Equals(Path.GetFullPath(p.MainModule.FileName), installed, StringComparison.OrdinalIgnoreCase))
                            {
                                p.Kill();
                                p.WaitForExit(5000);
                            }
                        }
                        catch (Exception ex) { Log.Error("Stop instance", ex); }
                    }
                }
            }
            catch (Exception ex) { Log.Error("Stop instance", ex); }
        }
    }
}
