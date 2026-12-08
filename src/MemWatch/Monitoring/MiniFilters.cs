using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MemWatch.Util;
using Microsoft.Win32;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// File-system filter drivers (what <c>fltmc filters</c> lists), with the file and publisher of each.
    /// The FM* pool tags (FMfn: file names…) are allocated by fltmgr.sys on behalf of these filters, so when they grow,
    /// one of these filters is the culprit. Listing them needs administrator rights: the elevated helper does it.
    /// </summary>
    internal static class MiniFilters
    {
        public static string FilePath => Path.Combine(AppInfo.DataDir, "minifilters.json");

        [DllImport("fltlib.dll")]
        private static extern int FilterFindFirst(int infoClass, IntPtr buffer, int size, out int returned, out IntPtr find);

        [DllImport("fltlib.dll")]
        private static extern int FilterFindNext(IntPtr find, int infoClass, IntPtr buffer, int size, out int returned);

        [DllImport("fltlib.dll")]
        private static extern int FilterFindClose(IntPtr find);

        private const int FilterAggregateStandardInformation = 2;
        private const int NoMoreItems = unchecked((int)0x80070103);

        public sealed class Filter
        {
            public string Name, Altitude, File, Company, Description, Version;
            public int Instances;
            public bool Legacy;
        }

        /// <summary>Enumerates the loaded filters. Throws when Windows refuses (no admin rights).</summary>
        public static List<Filter> Query()
        {
            var list = new List<Filter>();
            const int Size = 4096;
            var buf = Marshal.AllocHGlobal(Size);
            var find = IntPtr.Zero;
            try
            {
                var hr = FilterFindFirst(FilterAggregateStandardInformation, buf, Size, out _, out find);
                while (hr == 0)
                {
                    // FILTER_AGGREGATE_STANDARD_INFORMATION: NextEntryOffset, Flags (1 = minifilter, 2 = legacy), then
                    // minifilter: Flags, FrameID, NumberOfInstances, NameLength, NameOffset, AltitudeLength, AltitudeOffset
                    // legacy:     Flags, NameLength, NameOffset, AltitudeLength, AltitudeOffset (offsets from the entry start)
                    var offset = 0;
                    while (true)
                    {
                        var e = IntPtr.Add(buf, offset);
                        var next = Marshal.ReadInt32(e, 0);
                        var legacy = (Marshal.ReadInt32(e, 4) & 2) != 0;
                        var f = new Filter { Legacy = legacy };
                        if (legacy)
                        {
                            f.Name = Str(e, Marshal.ReadInt16(e, 14), Marshal.ReadInt16(e, 12));
                            f.Altitude = Str(e, Marshal.ReadInt16(e, 18), Marshal.ReadInt16(e, 16));
                        }
                        else
                        {
                            f.Instances = Marshal.ReadInt32(e, 16);
                            f.Name = Str(e, Marshal.ReadInt16(e, 22), Marshal.ReadInt16(e, 20));
                            f.Altitude = Str(e, Marshal.ReadInt16(e, 26), Marshal.ReadInt16(e, 24));
                        }
                        if (!string.IsNullOrEmpty(f.Name)) list.Add(f);
                        if (next == 0) break;
                        offset += next;
                    }
                    hr = FilterFindNext(find, FilterAggregateStandardInformation, buf, Size, out _);
                }
                if (hr != NoMoreItems && hr != 0) throw new InvalidOperationException("FilterFindFirst/Next: HRESULT 0x" + hr.ToString("X8"));
            }
            finally
            {
                if (find != IntPtr.Zero && find != new IntPtr(-1)) FilterFindClose(find);
                Marshal.FreeHGlobal(buf);
            }
            foreach (var f in list) Describe(f);
            return list;
        }

        private static string Str(IntPtr entry, short offset, short lengthBytes)
        {
            if (offset <= 0 || lengthBytes <= 0) return "";
            return Marshal.PtrToStringUni(IntPtr.Add(entry, offset), lengthBytes / 2);
        }

        /// <summary>Finds the driver file through the service key, then its publisher.</summary>
        private static void Describe(Filter f)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + f.Name))
                {
                    var image = k?.GetValue("ImagePath") as string;
                    var path = TagResolver.NormalizePath(image) ??
                               Path.Combine(Environment.SystemDirectory, "drivers", f.Name + ".sys");
                    if (!System.IO.File.Exists(path)) path = Path.Combine(Environment.SystemDirectory, "drivers", f.Name + ".sys");
                    if (!System.IO.File.Exists(path)) return;
                    f.File = Path.GetFileName(path).ToLowerInvariant();
                    var v = FileVersionInfo.GetVersionInfo(path);
                    f.Company = (v.CompanyName ?? "").Trim();
                    f.Description = (v.FileDescription ?? "").Trim();
                    f.Version = (v.FileVersion ?? "").Trim();
                }
            }
            catch (Exception ex) { Log.Error("Minifilter " + f.Name, ex); }
        }

        /// <summary>Elevated helper: writes data\minifilters.json.</summary>
        public static void Save()
        {
            try
            {
                var rows = new List<Dictionary<string, object>>();
                foreach (var f in Query())
                    rows.Add(new Dictionary<string, object>
                    {
                        ["name"] = f.Name, ["altitude"] = f.Altitude, ["instances"] = f.Instances, ["legacy"] = f.Legacy,
                        ["file"] = f.File ?? "", ["company"] = f.Company ?? "", ["description"] = f.Description ?? "", ["version"] = f.Version ?? "",
                    });
                var json = "{\"t\":\"" + Util.Json.Ts(DateTime.Now) + "\",\"filters\":" + Util.Json.Serialize(rows) + "}";
                System.IO.File.WriteAllText(FilePath, json, new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Error("Minifilters", ex); }
        }

        /// <summary>The saved list as JSON for data.js ("{}" when never read).</summary>
        public static string SavedJson()
        {
            try { return System.IO.File.Exists(FilePath) ? System.IO.File.ReadAllText(FilePath, Encoding.UTF8).Trim() : "{}"; }
            catch { return "{}"; }
        }
    }
}
