using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using MemWatch.Monitoring;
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
            var monitor = new MonitorService(store);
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
