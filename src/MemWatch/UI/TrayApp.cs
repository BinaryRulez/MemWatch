using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using BinaryRulez;
using MemWatch.Export;
using MemWatch.Monitoring;
using MemWatch.Setup;
using MemWatch.Util;

namespace MemWatch.UI
{
    /// <summary>The notification-area application: icon, menu, background monitor, update checks.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly SynchronizationContext _ui;
        private readonly Store _store = new Store();
        private readonly MonitorService _monitor;
        private readonly NotifyIcon _icon;
        private readonly UpdateMenu _updates;
        private readonly ContextMenuStrip _menu = new ContextMenuStrip();
        private readonly System.Windows.Forms.Timer _updateTimer = new System.Windows.Forms.Timer();
        private readonly EventWaitHandle _exitEvent;
        private readonly EventWaitHandle _showEvent;
        private RegisteredWaitHandle _exitWait, _showWait;

        private ToolStripMenuItem _status, _open, _export, _folder, _autoUpdate, _advanced, _language, _langAuto, _langEn, _langFr, _about, _quit;
        private DateTime _lastDisplayEvent = DateTime.MinValue, _lastNetEvent = DateTime.MinValue;
        private int _iconBucket = -1;
        private Sample _last;
        private bool _exiting;

        public TrayApp(bool firstRun, bool updated)
        {
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            _store.Load();

            _icon = new NotifyIcon { Text = AppInfo.Name, Visible = false };
            SetIcon(0);
            _updates = new UpdateMenu(_icon, AppInfo.Name, AppInfo.Version, FindUpdate, () => L.Lang == "fr") { LogError = Log.Error };
            _updates.Changed += OnUpdateChanged;
            BuildMenu();
            _icon.ContextMenuStrip = _menu;
            _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) OpenDashboard(); };
            _icon.Visible = true;

            // Signals from the installer (exit before an update) and from a second launch (show the dashboard).
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Instance.ExitEventName);
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Instance.ShowEventName);
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent, (s, t) => _ui.Post(_ => Shutdown(false, "update"), null), null, Timeout.Infinite, true);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (s, t) => _ui.Post(_ => OpenDashboard(), null), null, Timeout.Infinite, false);

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

            var previous = Settings.Current.LastRunVersion;
            if (!string.IsNullOrEmpty(previous) && previous != AppInfo.VersionText) _store.AddAppEvent("app_update", previous + " → " + AppInfo.VersionText);
            if (previous != AppInfo.VersionText) { Settings.Current.LastRunVersion = AppInfo.VersionText; Settings.Current.Save(); }
            _store.AddAppEvent("app_start", AppInfo.VersionText);
            _monitor = new MonitorService(_store);
            _monitor.SampleTaken += s => _ui.Post(_ => OnSample(s), null);
            _monitor.RefreshSystemInfo();
            _monitor.Start();

            if (firstRun) _updates.Notify(L.T("installed_title"), L.T("installed_text"));
            else if (updated) _updates.Notify(L.T("updated_title"), L.T("updated_text", AppInfo.VersionText));

            // The advanced-measurements helper (if enabled) follows the tray app.
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(15000); Advanced.StartTask(); });

            // Automatic update check: 1 minute after start, then every 6 hours.
            _updateTimer.Interval = 60 * 1000;
            _updateTimer.Tick += (s, e) => { _updateTimer.Interval = 6 * 3600 * 1000; AutoCheckForUpdate(); };
            _updateTimer.Start();
        }

        // ------------------------------------------------------------------ menu
        private void BuildMenu()
        {
            _status = new ToolStripMenuItem { Enabled = false };
            _open = new ToolStripMenuItem(null, null, (s, e) => OpenDashboard());
            _open.Font = new Font(_menu.Font, FontStyle.Bold);
            _export = new ToolStripMenuItem(null, null, (s, e) => ExportForClaude());
            _folder = new ToolStripMenuItem(null, null, (s, e) => Process.Start("explorer.exe", "\"" + AppInfo.DataDir + "\""));
            _autoUpdate = new ToolStripMenuItem(null, null, (s, e) =>
            {
                Settings.Current.AutoUpdateCheck = !Settings.Current.AutoUpdateCheck;
                Settings.Current.Save();
                ApplyTexts();
            });
            _advanced = new ToolStripMenuItem(null, null, (s, e) => ToggleAdvanced());
            _langAuto = new ToolStripMenuItem(null, null, (s, e) => SetLanguage("auto"));
            _langEn = new ToolStripMenuItem(null, null, (s, e) => SetLanguage("en"));
            _langFr = new ToolStripMenuItem(null, null, (s, e) => SetLanguage("fr"));
            _language = new ToolStripMenuItem();
            _language.DropDownItems.AddRange(new ToolStripItem[] { _langAuto, new ToolStripSeparator(), _langEn, _langFr });
            _about = new ToolStripMenuItem(null, null, (s, e) => Process.Start(new ProcessStartInfo(AppInfo.RepoUrl) { UseShellExecute = true }));
            _quit = new ToolStripMenuItem(null, null, (s, e) => Shutdown(true, "quit"));

            _menu.Items.AddRange(new ToolStripItem[]
            {
                _status, new ToolStripSeparator(),
                _open, _export, _folder, _advanced, new ToolStripSeparator(),
            });
            _updates.AddTo(_menu.Items);
            _menu.Items.AddRange(new ToolStripItem[] { _autoUpdate, _language, _about, new ToolStripSeparator(), _quit });
            ApplyTexts();
        }

        private void ApplyTexts()
        {
            _status.Text = _last == null ? L.T("first_sample") : L.T("status", L.Gb(_last["used"]), L.Gb(_last["tot"]), L.Gb(_last["na"]));
            _open.Text = L.T("open_dashboard");
            _export.Text = L.T("export");
            _folder.Text = L.T("open_data");
            _updates.RefreshTexts();
            _advanced.Text = L.T("advanced");
            _advanced.Checked = _store.AdvancedEnabled;
            _autoUpdate.Text = L.T("auto_check");
            _autoUpdate.Checked = Settings.Current.AutoUpdateCheck;
            _language.Text = L.T("language");
            _langAuto.Text = L.T("lang_auto");
            _langEn.Text = L.T("lang_en");
            _langFr.Text = L.T("lang_fr");
            var lang = Settings.Current.Language;
            _langAuto.Checked = lang != "en" && lang != "fr";
            _langEn.Checked = lang == "en";
            _langFr.Checked = lang == "fr";
            _about.Text = L.T("about", AppInfo.VersionText);
            _quit.Text = L.T("quit");
            if (_last != null) UpdateTooltip(_last);
        }

        private void SetLanguage(string lang)
        {
            Settings.Current.Language = lang;
            Settings.Current.Save();
            L.Apply(lang);
            ApplyTexts();
            try { _store.WriteDataJs(Dashboard.DataJsPath); } catch (Exception ex) { Log.Error("data.js", ex); }
        }

        // ------------------------------------------------------------------ readings
        private void OnSample(Sample s)
        {
            _last = s;
            var pct = 100.0 * s["used"] / Math.Max(1, s["tot"]);
            SetIcon(pct);
            UpdateTooltip(s);
            _status.Text = L.T("status", L.Gb(s["used"]), L.Gb(s["tot"]), L.Gb(s["na"]));
            _advanced.Checked = _store.AdvancedEnabled;
        }

        private void UpdateTooltip(Sample s)
        {
            var pct = 100.0 * s["used"] / Math.Max(1, s["tot"]);
            var text = L.T("tooltip", L.Gb(s["used"]), L.Gb(s["tot"]), Math.Round(pct).ToString(CultureInfo.InvariantCulture), L.Gb(s["na"]));
            if (_updates.Available != null) text += "\n" + L.T("tooltip_update", _updates.Available.ToString(3));
            _icon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        private void SetIcon(double pct)
        {
            var bucket = (int)Math.Floor(pct / 5);
            if (bucket == _iconBucket) return;
            _iconBucket = bucket;
            var old = _icon.Icon;
            _icon.Icon = ChipIcon.Create(pct);
            old?.Dispose();
        }

        // ------------------------------------------------------------------ actions
        private void OpenDashboard()
        {
            try
            {
                _monitor.DashboardOpenedAt = DateTime.Now;
                Dashboard.Open(_store);
            }
            catch (Exception ex)
            {
                Log.Error("Dashboard", ex);
                MessageBox.Show(ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void ExportForClaude()
        {
            _export.Enabled = false;
            _updates.Notify(AppInfo.Name, L.T("export_preparing"));
            try
            {
                var zip = await Task.Run(() => ClaudeExporter.Export(_store));
                _updates.Notify(AppInfo.Name, L.T("export_done", System.IO.Path.GetFileName(zip)));
                Process.Start("explorer.exe", "/select,\"" + zip + "\"");
            }
            catch (Exception ex)
            {
                Log.Error("Export", ex);
                _updates.Notify(AppInfo.Name, L.T("export_failed", ex.Message), ToolTipIcon.Error);
            }
            finally { _export.Enabled = true; }
        }

        private async void AutoCheckForUpdate()
        {
            if (!Settings.Current.AutoUpdateCheck) return;
            if (Json.TryParseTs(Settings.Current.LastUpdateCheck, out var last) && (DateTime.Now - last).TotalHours < 1) return;
            // An update that is waiting is looked up again at the next start, so that it comes back to the menu.
            if (!await _updates.Search(false) || _updates.Available != null) return;
            Settings.Current.LastUpdateCheck = Json.Ts(DateTime.Now);
            Settings.Current.Save();
        }

        private static AppUpdate FindUpdate()
        {
            var r = Updater.GetLatest();
            // The new version's installer then signals us to exit.
            return Updater.IsNewer(r) ? new AppUpdate(r.Version, () => Updater.DownloadAndInstall(r)) : null;
        }

        private void OnUpdateChanged()
        {
            _store.PendingUpdate = _updates.Available?.ToString(3) ?? "";
            if (_last != null) UpdateTooltip(_last);
        }

        // ------------------------------------------------------------------ advanced measurements (elevated helper)
        private void ToggleAdvanced()
        {
            var enable = !_store.AdvancedEnabled;
            if (enable && MessageBox.Show(L.T("advanced_text"), L.T("advanced_title"), MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            _advanced.Enabled = false;
            Task.Run(() => Advanced.RequestChange(enable)).ContinueWith(t =>
            {
                _ui.Post(_ =>
                {
                    _advanced.Enabled = true;
                    _store.AdvancedEnabled = Advanced.TaskExists();
                    ApplyTexts();
                    if (t.Result)
                    {
                        _updates.Notify(AppInfo.Name, L.T(enable ? "advanced_on" : "advanced_off"));
                        try { _store.WriteDataJs(Dashboard.DataJsPath); } catch (Exception ex) { Log.Error("data.js", ex); }
                    }
                }, null);
            });
        }

        // ------------------------------------------------------------------ session events
        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _store.AddAppEvent("lock");
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _store.AddAppEvent("unlock");
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend) _store.AddAppEvent("suspend");
            else if (e.Mode == PowerModes.Resume) _store.AddAppEvent("resume");
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            // Screens plugged / unplugged, resolution or GPU switch. Windows sends bursts: one event per 20 seconds at most.
            if ((DateTime.Now - _lastDisplayEvent).TotalSeconds < 20) return;
            _lastDisplayEvent = DateTime.Now;
            var screens = Screen.AllScreens;
            _store.AddAppEvent("display", screens.Length + " × " + string.Join(", ", Array.ConvertAll(screens, x => x.Bounds.Width + "x" + x.Bounds.Height)));
        }

        private void OnNetworkAddressChanged(object sender, EventArgs e)
        {
            if ((DateTime.Now - _lastNetEvent).TotalMinutes < 5) return;
            _lastNetEvent = DateTime.Now;
            _store.AddAppEvent("net");
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            _store.FlushBucket();
            _store.AddAppEvent("app_stop", e.Reason == SessionEndReasons.SystemShutdown ? "shutdown" : "logoff");
        }

        // ------------------------------------------------------------------ exit
        /// <param name="disableAutostart">True for the "Quit" menu: MemWatch will not start with Windows any more.</param>
        private void Shutdown(bool disableAutostart, string reason)
        {
            if (_exiting) return;
            _exiting = true;
            try
            {
                _updateTimer.Stop();
                _monitor.Dispose();
                _store.AddAppEvent("app_stop", reason);
                if (disableAutostart) Installer.SetAutostart(false);
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.SessionEnding -= OnSessionEnding;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
                _exitWait?.Unregister(null);
                _showWait?.Unregister(null);
                _icon.Visible = false;
                _icon.Dispose();
            }
            catch (Exception ex) { Log.Error("Exit", ex); }
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _exitEvent?.Dispose();
                _showEvent?.Dispose();
                _menu.Dispose();
                _updates.Dispose();
                _updateTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
