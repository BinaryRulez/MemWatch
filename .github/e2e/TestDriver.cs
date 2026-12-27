namespace BinaryRulez
{
    /// <summary>Temporary: plays the user inside the real installed app.</summary>
    internal static class TestDriver
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        private static readonly string Dir = Environment.GetEnvironmentVariable("PUBLIC") + "\\e2e\\";
        private static Timer _timer;

        private static void Log(string s) => System.IO.File.AppendAllText(Dir + "log.txt", s.Replace("\n", " / ") + "\r\n");
        private static void Check(bool ok, string what) { Log((ok ? "ok: " : "FAIL: ") + what); if (!ok) throw new Exception(what); }

        public static void Attach(UpdateMenu m)
        {
            _timer = new Timer { Interval = 6000 };
            _timer.Tick += async (s, e) =>
            {
                _timer.Stop();
                try { await Run(m); }
                catch (Exception ex) { Log("FAIL: " + ex + " | " + m.LastNotification); }
            };
            _timer.Start();
        }

        private static async Task Idle(UpdateMenu m)
        {
            for (int i = 0; i < 120 && (m._searching || m.Installing); i++) await Task.Delay(250);
            Check(!m._searching && !m.Installing, "idle");
        }

        private static async Task<bool[]> Menu(UpdateMenu m, string shot, Func<ToolStripMenuItem> click)
        {
            var menu = m._tray.ContextMenuStrip;
            menu.Show(new Point(60, 40));
            await Task.Delay(700);
            var seen = new[] { m._installItem.Visible, m._searchItem.Visible };
            Log("menu: install=" + (seen[0] ? m._installItem.Text : "-") + " search=" + (seen[1] ? m._searchItem.Text : "-"));
            if (shot != null)
            {
                var b = Screen.PrimaryScreen.Bounds;
                using (var bmp = new Bitmap(b.Width, b.Height))
                {
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                    bmp.Save(Dir + shot + ".png");
                }
            }
            if (click != null) click().PerformClick();
            menu.Close();
            await Task.Delay(300);
            return seen;
        }

        private static async Task Run(UpdateMenu m)
        {
            Log("running " + Application.ExecutablePath + " " + Application.ProductVersion);
            await Idle(m);
            var real = m._find;
            m._find = () => new AppUpdate(new Version(9, 9, 9), () => { });
            var seen = await Menu(m, null, () => m._searchItem);
            Check(seen[1], "search entry in the menu");
            await Idle(m);
            Check(m.LastNotification.Contains("9.9.9") && (m.LastNotification.Contains("Click here") || m.LastNotification.Contains("Cliquez ici")), m.LastNotification);
            m._find = () => null;
            seen = await Menu(m, "menu", () => m._installItem);
            Check(seen[0] && seen[1], "both entries in the menu");
            await Idle(m);
            Check(m.LastNotification.Contains("no longer exists") || m.LastNotification.Contains("n'existe plus"), m.LastNotification);
            m._find = real;
            seen = await Menu(m, null, () => m._searchItem);
            Check(!seen[0] && seen[1], "install entry gone");
            await Idle(m);
            Check(m.Available != null && (m.LastNotification.Contains("Click here") || m.LastNotification.Contains("Cliquez ici")), m.LastNotification);
            // What Windows sends when the notification is clicked.
            var f = typeof(NotifyIcon).GetField("window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Log("clicking the notification");
            SendMessage(((NativeWindow)f.GetValue(m._tray)).Handle, 0x800, IntPtr.Zero, (IntPtr)0x405);
            Check(m.Installing, "install started by the click");
            while (m.LastNotification.Contains("Download") || m.LastNotification.Contains("chargement")) await Task.Delay(200);
            Log("after download: " + m.LastNotification);
        }
    }
}
