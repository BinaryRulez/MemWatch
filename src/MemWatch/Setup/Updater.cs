using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using MemWatch.Util;

namespace MemWatch.Setup
{
    /// <summary>Checks GitHub Releases for a newer MemWatch.exe and installs it.</summary>
    internal static class Updater
    {
        public sealed class ReleaseInfo
        {
            public Version Version;
            public string Tag;
            public string ExeUrl;
            public string ShaUrl;
            public string PageUrl;
        }

        private static WebClient NewClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = AppInfo.Name + "/" + AppInfo.VersionText;
            wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            return wc;
        }

        public static ReleaseInfo GetLatest()
        {
            using (var wc = NewClient())
            {
                var d = Json.ParseObject(wc.DownloadString(AppInfo.LatestReleaseApi));
                var tag = Json.GetString(d, "tag_name") ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) throw new InvalidDataException("Unexpected release tag: " + tag);
                var info = new ReleaseInfo { Version = version, Tag = tag, PageUrl = Json.GetString(d, "html_url") };
                foreach (var a in Json.GetObjects(d, "assets"))
                {
                    var name = Json.GetString(a, "name");
                    var url = Json.GetString(a, "browser_download_url");
                    if (string.Equals(name, AppInfo.ExeName, StringComparison.OrdinalIgnoreCase)) info.ExeUrl = url;
                    else if (string.Equals(name, AppInfo.ExeName + ".sha256", StringComparison.OrdinalIgnoreCase)) info.ShaUrl = url;
                }
                if (info.ExeUrl == null) throw new InvalidDataException("Release " + tag + " has no " + AppInfo.ExeName);
                return info;
            }
        }

        public static bool IsNewer(ReleaseInfo r) => r != null && r.Version > new Version(AppInfo.Version.Major, AppInfo.Version.Minor, Math.Max(0, AppInfo.Version.Build));

        /// <summary>Downloads and verifies the new exe, then starts it in install mode (it stops this instance).</summary>
        public static void DownloadAndInstall(ReleaseInfo r)
        {
            var dir = Path.Combine(Path.GetTempPath(), "MemWatch-update");
            Directory.CreateDirectory(dir);
            var exe = Path.Combine(dir, "MemWatch-" + r.Version.ToString(3) + ".exe");
            using (var wc = NewClient())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/octet-stream";
                wc.DownloadFile(r.ExeUrl, exe);
                if (r.ShaUrl != null)
                {
                    var expected = wc.DownloadString(r.ShaUrl).Trim().Split(' ', '\t', '\r', '\n').First().ToLowerInvariant();
                    var actual = Sha256(exe);
                    if (expected != actual)
                    {
                        File.Delete(exe);
                        throw new InvalidDataException("SHA-256 mismatch for the downloaded file");
                    }
                }
            }
            Process.Start(new ProcessStartInfo(exe, "--install") { UseShellExecute = false, WorkingDirectory = dir });
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }
    }
}
