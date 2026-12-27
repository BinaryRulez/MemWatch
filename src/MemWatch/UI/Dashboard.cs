using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using MemWatch.Monitoring;
using MemWatch.Util;

namespace MemWatch.UI
{
    /// <summary>Writes the dashboard (embedded HTML + data.js) and opens it in an Edge app window.</summary>
    internal static class Dashboard
    {
        public static string HtmlPath => Path.Combine(AppInfo.WebDir, "dashboard.html");
        public static string DataJsPath => Path.Combine(AppInfo.WebDir, "data.js");

        public static string ReadEmbeddedHtml()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MemWatch.dashboard.html"))
            using (var r = new StreamReader(s))
                return r.ReadToEnd();
        }

        public static void WriteFiles(Store store, string dir = null)
        {
            dir = dir ?? AppInfo.WebDir;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "dashboard.html"), ReadEmbeddedHtml(), new System.Text.UTF8Encoding(false));
            store.WriteDataJs(Path.Combine(dir, "data.js"));
        }

        public static void Open(Store store)
        {
            WriteFiles(store);
            var url = new Uri(HtmlPath).AbsoluteUri;
            var edge = FindEdge();
            try
            {
                if (edge != null)
                {
                    Process.Start(new ProcessStartInfo(edge, "--app=\"" + url + "\" --window-size=1500,950") { UseShellExecute = false });
                    return;
                }
            }
            catch (Exception ex) { Log.Error("Edge", ex); }
            Process.Start(new ProcessStartInfo(HtmlPath) { UseShellExecute = true });
        }

        /// <summary>True when a browser window shows the dashboard (its title is the page title, “MemWatch”).</summary>
        public static bool IsOpen()
        {
            var found = false;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    var sb = new StringBuilder(64);
                    GetWindowText(h, sb, sb.Capacity);
                    var t = sb.ToString();
                    if (t == AppInfo.Name || t.StartsWith(AppInfo.Name + " - ", StringComparison.Ordinal) || t.StartsWith(AppInfo.Name + " \u2014 ", StringComparison.Ordinal))
                    {
                        var cls = new StringBuilder(64);
                        GetClassName(h, cls, cls.Capacity);
                        if (cls.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) || cls.ToString().StartsWith("MozillaWindowClass", StringComparison.Ordinal)) { found = true; return false; }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Error("Dashboard window", ex); }
            return found;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);

        private static string FindEdge()
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using (var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"))
                    {
                        var p = k?.GetValue(null) as string;
                        if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
                    }
                }
                catch { }
            }
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe");
            return File.Exists(fallback) ? fallback : null;
        }
    }
}
