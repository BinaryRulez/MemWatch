using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Threading;
using MemWatch.Native;
using MemWatch.Setup;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Optional "advanced measurements": a helper copy of MemWatch that runs with administrator rights
    /// (scheduled task, approved once through UAC) and reads the page-by-page breakdown of physical memory
    /// every 15 minutes into data\pages.jsonl. It follows the tray app: it starts with it and stops when it quits.
    /// </summary>
    internal static class Advanced
    {
        public const string TaskName = "MemWatch Advanced";
        private const string HelperMutex = @"Local\MemWatch.Advanced";
        public const int EveryMinutes = 15;

        public static string PagesFile => Path.Combine(AppInfo.DataDir, "pages.jsonl");
        public static string StatusFile => Path.Combine(AppInfo.DataDir, "advanced-status.json");
        /// <summary>Written by the tray app when Windows refuses pool tags without admin rights: the helper then reads them.</summary>
        public static string PoolTagsDeniedMarker => Path.Combine(AppInfo.DataDir, "pooltags.denied");

        // ------------------------------------------------------------------ task management
        public static bool TaskExists() => Run("schtasks.exe", "/Query /TN \"" + TaskName + "\"") == 0;

        public static void StartTask()
        {
            try { if (TaskExists()) Run("schtasks.exe", "/Run /TN \"" + TaskName + "\""); }
            catch (Exception ex) { Log.Error("Advanced start", ex); }
        }

        /// <summary>From the tray app: asks for elevation (UAC) to create or delete the task. True if the change was made.</summary>
        public static bool RequestChange(bool enable)
        {
            try
            {
                var sid = WindowsIdentity.GetCurrent().User?.Value ?? "";
                var args = enable ? "--advanced-enable " + sid : "--advanced-disable";
                using (var p = Process.Start(new ProcessStartInfo(AppInfo.InstalledExe, args) { UseShellExecute = true, Verb = "runas" }))
                    p?.WaitForExit(60000);
            }
            catch (Win32Exception) { return false; } // UAC declined
            return TaskExists() == enable;
        }

        /// <summary>Elevated: creates the task for the given user and starts it.</summary>
        public static int Enable(string userSid)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(userSid)) userSid = WindowsIdentity.GetCurrent().User?.Value;
                var xml = TaskXml(userSid, AppInfo.InstalledExe);
                var file = Path.Combine(Path.GetTempPath(), "MemWatch-advanced-task.xml");
                File.WriteAllText(file, xml, Encoding.Unicode);
                var code = Run("schtasks.exe", "/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F");
                try { File.Delete(file); } catch { }
                if (code != 0) { Log.Write("Advanced: schtasks /Create exited with " + code); return 1; }
                Run("schtasks.exe", "/Run /TN \"" + TaskName + "\"");
                return 0;
            }
            catch (Exception ex) { Log.Error("Advanced enable", ex); return 1; }
        }

        /// <summary>Removes the task (needs admin rights when the task runs elevated).</summary>
        public static int Disable()
        {
            if (!TaskExists()) return 0;
            Run("schtasks.exe", "/End /TN \"" + TaskName + "\"");
            return Run("schtasks.exe", "/Delete /TN \"" + TaskName + "\" /F") == 0 ? 0 : 1;
        }

        private static string TaskXml(string sid, string exe)
        {
            var s = SecurityElement.Escape(sid);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                   "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                   "  <RegistrationInfo><Description>MemWatch advanced memory measurements (page-by-page breakdown, needs administrator rights). Started by MemWatch; stops when MemWatch quits.</Description></RegistrationInfo>\r\n" +
                   "  <Triggers><LogonTrigger><UserId>" + s + "</UserId><Delay>PT30S</Delay></LogonTrigger></Triggers>\r\n" +
                   "  <Principals><Principal id=\"Author\"><UserId>" + s + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                   "  <Settings>\r\n" +
                   "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                   "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                   "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                   "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                   "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                   "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                   "    <Enabled>true</Enabled>\r\n" +
                   "    <Hidden>true</Hidden>\r\n" +
                   "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                   "    <Priority>7</Priority>\r\n" +
                   "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                   "  </Settings>\r\n" +
                   "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>--advanced</Arguments></Exec></Actions>\r\n" +
                   "</Task>\r\n";
        }

        // ------------------------------------------------------------------ the helper itself
        /// <summary>--advanced: loop while the tray app runs (waits up to 5 minutes for it at start).</summary>
        public static int RunHelper()
        {
            using (var m = new Mutex(true, HelperMutex, out var createdNew))
            {
                if (!createdNew) return 0;
                AppInfo.EnsureDirectories();
                var waitStart = Stopwatch.StartNew();
                while (!Instance.IsTrayRunning())
                {
                    if (waitStart.Elapsed > TimeSpan.FromMinutes(5)) return 0;
                    Thread.Sleep(5000);
                }
                // An update replaces the exe: this copy then exits and the tray app starts the new one.
                var exeStamp = ExeStamp();
                var next = DateTime.Now.AddSeconds(20);
                var failures = 0;
                var nextFilters = DateTime.MinValue;
                var nextTraceCheck = DateTime.Now.AddMinutes(1);
                var trayMissing = 0;
                while (true)
                {
                    if (DateTime.Now >= nextFilters)
                    {
                        MiniFilters.Save(); // file-system filters: the owners of the FM* pool tags
                        nextFilters = DateTime.Now.AddHours(1);
                    }
                    if (DateTime.Now >= nextTraceCheck)
                    {
                        PoolTrace.MaybeStart(); // names the driver behind the fastest-growing pool tag
                        nextTraceCheck = DateTime.Now.AddMinutes(30);
                    }
                    if (DateTime.Now >= next)
                    {
                        var ok = CollectOnce(PagesFile, true);
                        failures = ok ? 0 : failures + 1;
                        next = NextSlot(DateTime.Now, failures >= 3 ? 60 : EveryMinutes);
                    }
                    Thread.Sleep(10000);
                    trayMissing = Instance.IsTrayRunning() ? 0 : trayMissing + 1;
                    if (trayMissing >= 2) break; // MemWatch quit or is being updated
                    if (ExeStamp() != exeStamp) break;
                }
                PoolTrace.CancelIfRunning();
                m.ReleaseMutex();
            }
            return 0;
        }

        private static DateTime ExeStamp()
        {
            try { return File.GetLastWriteTimeUtc(AppInfo.InstalledExe); } catch { return DateTime.MinValue; }
        }

        private static DateTime NextSlot(DateTime now, int minutes)
        {
            var slot = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute / minutes * minutes, 0).AddMinutes(minutes);
            return slot.AddSeconds(30);
        }

        /// <summary>One page-use reading appended to <paramref name="file"/>; also pool tags when the tray app cannot read them.</summary>
        public static bool CollectOnce(string file, bool writeStatus)
        {
            var boot = BootTime();
            try
            {
                var r = PageUse.Query();
                var line = PageUse.ToLine(DateTime.Now, boot, r);
                File.AppendAllText(file, line + "\n", new UTF8Encoding(false));
                if (writeStatus) WriteStatus(true, "", r.Seconds);
                if (File.Exists(PoolTagsDeniedMarker))
                {
                    try
                    {
                        var tags = PoolTags.Query();
                        File.AppendAllText(Path.Combine(AppInfo.DataDir, "pooltags.jsonl"), PoolTags.ToLine(DateTime.Now, boot, tags, null) + "\n", new UTF8Encoding(false));
                    }
                    catch (Exception ex) { Log.Error("Advanced pool tags", ex); }
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Advanced reading", ex);
                if (writeStatus) WriteStatus(false, ex.Message, 0);
                return false;
            }
        }

        private static void WriteStatus(bool ok, string error, double seconds)
        {
            try
            {
                File.WriteAllText(StatusFile, "{\"t\":\"" + Json.Ts(DateTime.Now) + "\",\"ok\":" + (ok ? "true" : "false") +
                                              ",\"err\":" + Json.Str(error) + ",\"sec\":" + seconds.ToString("0.0", Json.Inv) +
                                              ",\"ver\":" + Json.Str(AppInfo.VersionText) + "}", new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Error("Advanced status", ex); }
        }

        /// <summary>The helper status as JSON for data.js ("{}" when the helper never ran).</summary>
        public static string StatusJson()
        {
            try { return File.Exists(StatusFile) ? File.ReadAllText(StatusFile, Encoding.UTF8).Trim() : "{}"; }
            catch { return "{}"; }
        }

        public static DateTime BootTime()
        {
            try
            {
                var o = Collector.Query("SELECT LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
                if (o?["LastBootUpTime"] is string s) return System.Management.ManagementDateTimeConverter.ToDateTime(s);
            }
            catch (Exception ex) { Log.Error("Boot time", ex); }
            return DateTime.MinValue;
        }

        private static int Run(string file, string args)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(file, args)
                       { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(30000);
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { Log.Error(file, ex); return -1; }
        }
    }
}
