using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using MemWatch.Monitoring;
using MemWatch.Native;
using MemWatch.Setup;
using MemWatch.UI;
using MemWatch.Util;

namespace MemWatch
{
    /// <summary>
    /// Entry point.
    ///   (no argument)   from anywhere but the install folder: install / update, then start
    ///                   from the install folder: run in the notification area
    ///   --install       install or update, then start the installed copy (--no-launch to skip, --quiet: no dialogs)
    ///   --uninstall     remove MemWatch (--quiet: no dialogs, history kept)
    ///   --once          take one reading, write the dashboard files and exit (diagnostics / CI)
    ///   --selftest      internal consistency checks, exit code 0 when everything is fine (CI)
    ///   --advanced      the elevated helper of "advanced measurements" (started by its scheduled task)
    ///   --advanced-enable [SID] / --advanced-disable   create / delete that task (run elevated)
    ///   --advanced-once FILE   one page-use reading appended to FILE (diagnostics / CI, needs admin rights)
    ///   --pooltrace FILE [--tag TAG] [--seconds N]  records a pool tag with call stacks and names the drivers behind it (admin)
    ///   --probe FILE    writes which measurements work with the current rights to FILE (diagnostics / CI)
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var a = args.Select(x => x.Trim().ToLowerInvariant()).ToArray();
            bool Has(string flag) => a.Contains(flag);
            var quiet = Has("--quiet");

            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Settings.Load();
            L.Apply(Settings.Current.Language);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                if (Has("--selftest")) return SelfTest();
                if (Has("--advanced")) return Advanced.RunHelper();
                if (Has("--advanced-enable")) return Advanced.Enable(ArgAfter(args, "--advanced-enable"));
                if (Has("--advanced-disable")) return Advanced.Disable();
                if (Has("--advanced-once")) return Advanced.CollectOnce(ArgAfter(args, "--advanced-once") ?? Advanced.PagesFile, false) ? 0 : 5;
                if (Has("--probe")) return Probe(ArgAfter(args, "--probe"));
                if (Has("--pooltrace")) return PoolTraceCli(ArgAfter(args, "--pooltrace"), ArgAfter(args, "--tag") ?? "FMfn", ArgAfter(args, "--seconds"));
                if (Has("--once")) return Once();
                if (Has("--uninstall")) return Installer.Uninstall(quiet);
                if (Has("--install") || !AppInfo.IsRunningInstalled) return Installer.Install(quiet, !Has("--no-launch"));
                return RunTray(Has("--first-run"), Has("--updated"), Has("--autostart"));
            }
            catch (Exception ex)
            {
                Log.Error("Fatal", ex);
                if (!quiet) MessageBox.Show(ex.ToString(), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static string ArgAfter(string[] args, string flag)
        {
            var i = Array.FindIndex(args, x => string.Equals(x.Trim(), flag, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : null;
        }

        /// <summary>--pooltrace FILE [--tag TAG] [--seconds N]: records one pool tag with call stacks while touching files, writes the analysis to FILE (CI, elevated).</summary>
        private static int PoolTraceCli(string file, string tag, string seconds)
        {
            AppInfo.EnsureDirectories();
            var sec = int.TryParse(seconds, out var s) && s > 0 ? s : 20;
            var r = PoolTrace.Run(tag, sec, () =>
            {
                // File activity: every open asks the filter manager for file names (FMfn).
                var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MemWatch-trace-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(dir);
                var until = DateTime.Now.AddSeconds(Math.Max(5, sec - 5));
                for (var i = 0; DateTime.Now < until; i++)
                {
                    var f = System.IO.Path.Combine(dir, "f" + (i % 500) + ".txt");
                    System.IO.File.WriteAllText(f, "MemWatch " + i);
                    System.IO.File.ReadAllText(f);
                    if (i % 3 == 0) System.IO.File.Delete(f);
                }
                try { System.IO.Directory.Delete(dir, true); } catch { }
            });
            PoolTrace.Save(r, file);
            return string.IsNullOrEmpty(r.Error) ? 0 : 6;
        }

        /// <summary>Tests every native measurement with the current rights and writes the outcome as JSON.</summary>
        private static int Probe(string file)
        {
            var o = new System.Collections.Generic.Dictionary<string, object> { ["elevated"] = NtSystem.IsElevated(), ["ptr"] = IntPtr.Size };
            try
            {
                var tags = PoolTags.Query();
                long np = 0, pp = 0;
                foreach (var t in tags) { np += t.NonPagedBytes; pp += t.PagedBytes; }
                o["poolTags"] = "ok";
                o["poolTagCount"] = tags.Count;
                o["poolTagNonPagedMB"] = Math.Round(np / 1048576.0);
                o["poolTagPagedMB"] = Math.Round(pp / 1048576.0);
            }
            catch (Exception ex) { o["poolTags"] = ex.Message; }
            try
            {
                var s = Collector.Take();
                o["hypervisorMB"] = s["hv"];
                o["countersNonPagedMB"] = Math.Round(s["np"]);
                o["countersPagedMB"] = Math.Round(s["ppv"]);
                o["compressedMB"] = Math.Round(s["mc"]);
                o["gpuSharedMB"] = Math.Round(s["gsh"]);
                o["gpuAdapters"] = s.GpuJson;
            }
            catch (Exception ex) { o["counters"] = ex.Message; }
            try
            {
                var r = PageUse.Query();
                o["pageUse"] = "ok";
                o["pageUseLine"] = PageUse.ToLine(DateTime.Now, DateTime.Now, r);
            }
            catch (Exception ex) { o["pageUse"] = ex.Message; }
            try
            {
                var filters = MiniFilters.Query();
                o["miniFilters"] = filters.Count;
                o["miniFilterList"] = string.Join(", ", filters.ConvertAll(f => f.Name + " " + f.Altitude + " " + (f.Company ?? "?")));
            }
            catch (Exception ex) { o["miniFilters"] = ex.Message; }
            var json = Json.Serialize(o);
            if (string.IsNullOrEmpty(file)) Console.WriteLine(json);
            else System.IO.File.WriteAllText(file, json);
            return 0;
        }

        private static int RunTray(bool firstRun, bool updated, bool autostart)
        {
            using (var mutex = new Mutex(true, Instance.MutexName, out var createdNew))
            {
                if (!createdNew)
                {
                    // Already running: a manual launch opens the dashboard of the running instance.
                    if (!autostart) Instance.Signal(Instance.ShowEventName);
                    return 0;
                }
                // Launching MemWatch by hand (Start menu) re-enables autostart after a "Quit".
                if (!autostart) Installer.SetAutostart(true);
                AppInfo.EnsureDirectories();

                Application.ThreadException += (s, e) => Log.Error("UI", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Unhandled: " + e.ExceptionObject);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                using (var app = new TrayApp(firstRun, updated))
                    Application.Run(app);
                mutex.ReleaseMutex();
            }
            return 0;
        }

        private static int Once()
        {
            AppInfo.EnsureDirectories();
            var store = new Store();
            store.Load();
            var monitor = new MonitorService(store) { Interactive = false };
            monitor.RefreshSystemInfo();
            var s = monitor.Tick();
            store.FlushBucket();
            Dashboard.WriteFiles(store);
            return s == null ? 3 : 0;
        }

        private static int SelfTest()
        {
            var errors = 0;
            void Check(bool ok, string what)
            {
                if (ok) return;
                errors++;
                Log.Write("SELFTEST FAILED: " + what);
            }
            Check(L.TablesMatch(), "EN/FR string tables have the same keys");
            Check(AppInfo.Version.Major >= 1, "assembly version is set from version.txt");
            var html = Dashboard.ReadEmbeddedHtml();
            Check(html.Contains("data.js") && html.Length > 10000, "dashboard is embedded");
            Check(Json.Str("a\"b\\c") == "\"a\\\"b\\\\c\"", "JSON string escaping");
            Check(Json.Num(1234.56) == "1234.6", "JSON number formatting is culture invariant");
            using (var icon = ChipIcon.Create(72)) Check(icon.Width > 0, "tray icon renders");
            return errors == 0 ? 0 : 4;
        }
    }
}
