using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using MemWatch.Util;

namespace MemWatch.Setup
{
    /// <summary>
    /// Per-user installation (no admin rights): copies the exe to %LOCALAPPDATA%\Programs\MemWatch, registers
    /// autostart (HKCU Run), an "Installed apps" entry (HKCU Uninstall) and a Start menu shortcut.
    /// </summary>
    internal static class Installer
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppInfo.Name;

        public static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppInfo.Name + ".lnk");

        // ------------------------------------------------------------------ install / update
        public static int Install(bool quiet, bool launch)
        {
            try
            {
                var previous = InstalledVersion();
                var src = AppInfo.ExePath;
                var dest = AppInfo.InstalledExe;
                Directory.CreateDirectory(AppInfo.InstallDir);
                AppInfo.EnsureDirectories();

                Instance.StopRunning(TimeSpan.FromSeconds(10));
                if (!string.Equals(src, Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) CopyWithRetry(src, dest);
                TryDelete(dest + ".old");

                SetAutostart(true);
                RegisterUninstallEntry();
                CreateShortcut();
                CleanLegacyFiles();
                if (!quiet) RemoveLegacyScheduledTasks();

                if (launch)
                {
                    var arg = previous == null ? "--first-run" : "--updated";
                    Process.Start(new ProcessStartInfo(dest, arg) { UseShellExecute = false, WorkingDirectory = AppInfo.InstallDir });
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("Install", ex);
                if (!quiet) MessageBox.Show(L.T("install_failed", ex.Message), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static void CopyWithRetry(string src, string dest)
        {
            for (var i = 0; i < 20; i++)
            {
                try { File.Copy(src, dest, true); return; }
                catch (IOException) { Thread.Sleep(250); }
                catch (UnauthorizedAccessException) { Thread.Sleep(250); }
            }
            // Still locked: a running exe can be renamed but not overwritten.
            TryDelete(dest + ".old");
            File.Move(dest, dest + ".old");
            File.Copy(src, dest, true);
        }

        public static Version InstalledVersion()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    return k?.GetValue("DisplayVersion") is string v && Version.TryParse(v, out var ver) ? ver : null;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ autostart
        public static void SetAutostart(bool enabled)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enabled) k.SetValue(AppInfo.Name, "\"" + AppInfo.InstalledExe + "\" --autostart");
                    else if (k.GetValue(AppInfo.Name) != null) k.DeleteValue(AppInfo.Name, false);
                }
            }
            catch (Exception ex) { Log.Error("Autostart", ex); }
        }

        public static bool IsAutostartEnabled()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue(AppInfo.Name) != null; }
            catch { return false; }
        }

        // ------------------------------------------------------------------ "Installed apps" entry
        private static void RegisterUninstallEntry()
        {
            var exe = AppInfo.InstalledExe;
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppInfo.Name);
                k.SetValue("DisplayVersion", AppInfo.VersionText);
                k.SetValue("Publisher", AppInfo.Publisher);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", AppInfo.InstallDir);
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet");
                k.SetValue("URLInfoAbout", AppInfo.RepoUrl);
                k.SetValue("HelpLink", AppInfo.RepoUrl + "#readme");
                k.SetValue("URLUpdateInfo", AppInfo.RepoUrl + "/releases");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", Json.Inv));
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                try { k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord); } catch { }
            }
        }

        // ------------------------------------------------------------------ Start menu shortcut (WScript.Shell, late bound)
        private static void CreateShortcut()
        {
            object shell = null, link = null;
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                shell = Activator.CreateInstance(t);
                link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { ShortcutPath });
                var lt = link.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { AppInfo.InstalledExe });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { AppInfo.InstallDir });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { AppInfo.InstalledExe + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "MemWatch - memory monitor" });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            catch (Exception ex) { Log.Error("Shortcut", ex); }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
            }
        }

        // ------------------------------------------------------------------ uninstall
        public static int Uninstall(bool quiet)
        {
            var deleteData = false;
            if (!quiet)
            {
                var r = MessageBox.Show(L.T("uninstall_confirm"), L.T("uninstall_title"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (r == DialogResult.Cancel) return 2;
                deleteData = r == DialogResult.Yes;
            }
            try
            {
                Instance.StopRunning(TimeSpan.FromSeconds(10));
                RemoveAdvancedTask(quiet);
                SetAutostart(false);
                try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch (Exception ex) { Log.Error("Uninstall key", ex); }
                TryDelete(ShortcutPath);
                TryDeleteDir(AppInfo.WebDir);
                if (deleteData) TryDeleteDir(AppInfo.HomeDir);
                RemoveInstallDir();
                if (!quiet) MessageBox.Show(L.T("uninstall_done"), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("Uninstall", ex);
                if (!quiet) MessageBox.Show(ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        /// <summary>The advanced-measurements task runs elevated: deleting it may need administrator approval.</summary>
        private static void RemoveAdvancedTask(bool quiet)
        {
            try
            {
                if (!Monitoring.Advanced.TaskExists()) return;
                if (Monitoring.Advanced.Disable() == 0) return;
                if (!quiet) Monitoring.Advanced.RequestChange(false);
                if (Monitoring.Advanced.TaskExists()) Log.Write("Uninstall: the \"" + Monitoring.Advanced.TaskName + "\" scheduled task could not be removed");
            }
            catch (Exception ex) { Log.Error("Advanced task removal", ex); }
        }

        private static void RemoveInstallDir()
        {
            var dir = AppInfo.InstallDir;
            if (!Directory.Exists(dir)) return;
            if (AppInfo.IsRunningInstalled)
            {
                // We cannot delete our own exe while running: let cmd do it a few seconds after we exit.
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 15 > nul & rmdir /s /q \"" + dir + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetTempPath(),
                });
            }
            else
            {
                TryDeleteDir(dir);
            }
        }

        // ------------------------------------------------------------------ migration from the PowerShell version
        private static readonly string[] LegacyFiles = { "MemWatch.ps1", "install.ps1", "uninstall.ps1", "Installer.cmd", "Desinstaller.cmd", "LISEZ-MOI.txt" };

        private static void CleanLegacyFiles()
        {
            foreach (var f in LegacyFiles) TryDelete(Path.Combine(AppInfo.HomeDir, f));
        }

        private static bool LegacyTaskExists() => RunHidden("schtasks.exe", "/Query /TN \"MemWatch\"") == 0;

        private static void RemoveLegacyScheduledTasks()
        {
            try
            {
                if (!LegacyTaskExists()) return;
                if (MessageBox.Show(L.T("legacy_text"), L.T("legacy_title"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                const string script =
                    "Get-CimInstance Win32_Process -Filter \"Name='powershell.exe'\" | Where-Object { $_.CommandLine -like '*MemWatch.ps1*' } | " +
                    "ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }; " +
                    "Unregister-ScheduledTask -TaskName 'MemWatch' -Confirm:$false -ErrorAction SilentlyContinue; " +
                    "Unregister-ScheduledTask -TaskName 'MemWatch-Dashboard' -Confirm:$false -ErrorAction SilentlyContinue";
                var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                try
                {
                    using (var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + encoded)
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden,
                    }))
                    {
                        p?.WaitForExit(60000);
                    }
                }
                catch (Win32Exception) { /* UAC declined */ }
                if (LegacyTaskExists()) MessageBox.Show(L.T("legacy_failed"), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex) { Log.Error("Legacy cleanup", ex); }
        }

        // ------------------------------------------------------------------ helpers
        private static int RunHidden(string file, string args)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                {
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit(15000);
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) { Log.Error("Delete " + path, ex); }
        }

        private static void TryDeleteDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch (Exception ex) { Log.Error("Delete " + path, ex); }
        }
    }
}
