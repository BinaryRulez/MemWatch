using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MemWatch.UI
{
    /// <summary>Draws the tray icon: a memory chip whose fill level and colour follow RAM usage.</summary>
    internal static class ChipIcon
    {
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        private static readonly Color Pin = Color.FromArgb(196, 202, 210);
        private static readonly Color Body = Color.FromArgb(36, 40, 48);

        public static Icon Create(double percent, int size = 32)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var pin = new SolidBrush(Pin))
                using (var body = new SolidBrush(Body))
                using (var fill = new SolidBrush(LevelColor(percent)))
                using (var pen = new Pen(Pin, 2f))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    for (var i = 0; i < 4; i++)
                    {
                        var y = 5 + i * 6;
                        g.FillRectangle(pin, 0, y, 6, 3);
                        g.FillRectangle(pin, 26, y, 6, 3);
                    }
                    g.FillRectangle(body, 6, 1, 20, 30);
                    var h = (int)Math.Round(24 * Math.Min(1, Math.Max(0.1, percent / 100.0)));
                    g.FillRectangle(fill, 9, 28 - h, 14, h);
                    g.DrawRectangle(pen, 7, 2, 18, 28);
                    g.FillPie(pin, 12, -2, 8, 8, 0, 180);
                }
                var handle = bmp.GetHicon();
                try
                {
                    using (var tmp = Icon.FromHandle(handle))
                        return (Icon)tmp.Clone();
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }

        public static Color LevelColor(double percent) =>
            percent >= 85 ? Color.FromArgb(235, 77, 75) : percent >= 70 ? Color.FromArgb(240, 160, 40) : Color.FromArgb(70, 190, 110);
    }
}
