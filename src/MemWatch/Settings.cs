using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MemWatch.Util;

namespace MemWatch
{
    /// <summary>User settings stored in %LOCALAPPDATA%\MemWatch\settings.json.</summary>
    internal sealed class Settings
    {
        /// <summary>"auto" (follow Windows), "en" or "fr".</summary>
        public string Language { get; set; } = "auto";
        public bool AutoUpdateCheck { get; set; } = true;
        public string LastUpdateCheck { get; set; } = "";
        public string LastNotifiedVersion { get; set; } = "";
        /// <summary>Version that ran last time, to record updates in the event list.</summary>
        public string LastRunVersion { get; set; } = "";

        public static Settings Current { get; private set; } = new Settings();

        public static void Load()
        {
            try
            {
                if (!File.Exists(AppInfo.SettingsFile)) return;
                var d = Json.ParseObject(File.ReadAllText(AppInfo.SettingsFile, Encoding.UTF8));
                var s = new Settings
                {
                    Language = Json.GetString(d, "language") ?? "auto",
                    LastUpdateCheck = Json.GetString(d, "lastUpdateCheck") ?? "",
                    LastNotifiedVersion = Json.GetString(d, "lastNotifiedVersion") ?? "",
                    LastRunVersion = Json.GetString(d, "lastRunVersion") ?? "",
                };
                if (d.TryGetValue("autoUpdateCheck", out var a) && a is bool b) s.AutoUpdateCheck = b;
                Current = s;
            }
            catch (Exception ex)
            {
                Log.Error("Settings load", ex);
            }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppInfo.HomeDir);
                var d = new Dictionary<string, object>
                {
                    ["language"] = Language,
                    ["autoUpdateCheck"] = AutoUpdateCheck,
                    ["lastUpdateCheck"] = LastUpdateCheck,
                    ["lastNotifiedVersion"] = LastNotifiedVersion,
                    ["lastRunVersion"] = LastRunVersion,
                };
                File.WriteAllText(AppInfo.SettingsFile, Json.Serialize(d), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Error("Settings save", ex);
            }
        }
    }
}
