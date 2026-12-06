using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace MemWatch.Util
{
    /// <summary>Tiny append-only error log (data\memwatch.log).</summary>
    internal static class Log
    {
        private static readonly object Sync = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(AppInfo.LogFile));
                    var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + message + "\r\n";
                    File.AppendAllText(AppInfo.LogFile, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Logging must never crash the app.
            }
        }

        public static void Error(string context, Exception ex) => Write(context + ": " + ex.GetType().Name + ": " + ex.Message);

        /// <summary>Keeps the log under ~2 MB.</summary>
        public static void Trim()
        {
            try
            {
                lock (Sync)
                {
                    var fi = new FileInfo(AppInfo.LogFile);
                    if (!fi.Exists || fi.Length < 2 * 1024 * 1024) return;
                    var lines = File.ReadAllLines(fi.FullName);
                    var keep = new string[Math.Min(5000, lines.Length)];
                    Array.Copy(lines, lines.Length - keep.Length, keep, 0, keep.Length);
                    File.WriteAllLines(fi.FullName, keep, new UTF8Encoding(false));
                }
            }
            catch { }
        }
    }
}
