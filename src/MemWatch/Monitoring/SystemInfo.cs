using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>Hardware / OS facts used by the analyses (short form) and by the export (full form).</summary>
    internal static class SystemInfo
    {
        public static Dictionary<string, object> Build(bool full)
        {
            var o = new Dictionary<string, object>();
            Try(() =>
            {
                foreach (var x in Collector.Query("SELECT Caption, BuildNumber, Version, LastBootUpTime, TotalVisibleMemorySize FROM Win32_OperatingSystem"))
                {
                    o["os"] = Str(x["Caption"]);
                    o["build"] = Str(x["BuildNumber"]);
                    o["version"] = Str(x["Version"]);
                    o["lastBoot"] = Json.Ts(ManagementDateTimeConverter.ToDateTime(Str(x["LastBootUpTime"])));
                    o["ramVisibleMB"] = Math.Round(Collector.D(x, "TotalVisibleMemorySize") / 1024);
                }
            });
            Try(() =>
            {
                foreach (var x in Collector.Query("SELECT Manufacturer, Model, TotalPhysicalMemory, AutomaticManagedPagefile FROM Win32_ComputerSystem"))
                {
                    o["manufacturer"] = Str(x["Manufacturer"]);
                    o["model"] = Str(x["Model"]);
                    o["ramInstalledMB"] = Math.Round(Collector.D(x, "TotalPhysicalMemory") / 1048576.0);
                    o["pagefileAuto"] = x["AutomaticManagedPagefile"] is bool b && b;
                }
            });
            // Chassis (SMBIOS): portable types 8-14, 30-32; a battery confirms a laptop.
            Try(() =>
            {
                var types = new List<int>();
                foreach (var x in Collector.Query("SELECT ChassisTypes FROM Win32_SystemEnclosure"))
                    if (x["ChassisTypes"] is Array arr) types.AddRange(arr.Cast<object>().Select(v => Convert.ToInt32(v, Json.Inv)));
                o["chassis"] = types;
            });
            Try(() => o["battery"] = Collector.Query("SELECT Name FROM Win32_Battery").Count);
            Try(() => o["cpu"] = Str(Collector.Query("SELECT Name FROM Win32_Processor").FirstOrDefault()?["Name"]).Trim());
            Try(() => o["gpus"] = Collector.Query("SELECT Name, DriverVersion, DriverDate, ConfigManagerErrorCode FROM Win32_VideoController").Select(x => new Dictionary<string, object>
            {
                ["name"] = Str(x["Name"]),
                ["error"] = (int)Collector.D(x, "ConfigManagerErrorCode"),
                ["driver"] = Str(x["DriverVersion"]),
                ["driverDate"] = DmtfDate(x["DriverDate"]),
            }).ToList());
            o["fastStartup"] = RegInt(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled");
            o["hibernation"] = RegInt(@"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
            o["vbs"] = -1;
            o["vbsServices"] = new List<int>();
            Try(() =>
            {
                foreach (var x in Collector.Query("SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard", @"root\Microsoft\Windows\DeviceGuard"))
                {
                    o["vbs"] = (int)Collector.D(x, "VirtualizationBasedSecurityStatus");
                    if (x["SecurityServicesRunning"] is Array arr) o["vbsServices"] = arr.Cast<object>().Select(v => Convert.ToInt32(v, Json.Inv)).ToList();
                }
            });

            // Third-party drivers in short form ([provider, device, version, date]): the dashboard ranks suspects by driver age.
            Try(() => o["drivers"] = Collector.Query("SELECT DeviceName, DriverProviderName, DriverVersion, DriverDate FROM Win32_PnPSignedDriver")
                .Where(x => !string.IsNullOrEmpty(Str(x["DriverProviderName"])) && !Str(x["DriverProviderName"]).StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
                .Select(x => new[] { Str(x["DriverProviderName"]), Str(x["DeviceName"]), Str(x["DriverVersion"]), DmtfDate(x["DriverDate"]) })
                .GroupBy(a => a[0] + "|" + a[1]).Select(g => g.First())
                .OrderBy(a => a[0]).ThenBy(a => a[1]).ToList());

            if (!full) return o;

            Try(() => o["memoryModules"] = Collector.Query("SELECT Capacity, Speed, Manufacturer, PartNumber FROM Win32_PhysicalMemory").Select(x => new Dictionary<string, object>
            {
                ["capacityMB"] = Math.Round(Collector.D(x, "Capacity") / 1048576.0),
                ["speed"] = Collector.D(x, "Speed"),
                ["manufacturer"] = Str(x["Manufacturer"]).Trim(),
                ["partNumber"] = Str(x["PartNumber"]).Trim(),
            }).ToList());
            Try(() => o["pagefiles"] = Collector.Query("SELECT Name, AllocatedBaseSize, CurrentUsage, PeakUsage FROM Win32_PageFileUsage").Select(x => new Dictionary<string, object>
            {
                ["path"] = Str(x["Name"]),
                ["sizeMB"] = Collector.D(x, "AllocatedBaseSize"),
                ["usedMB"] = Collector.D(x, "CurrentUsage"),
                ["peakMB"] = Collector.D(x, "PeakUsage"),
            }).ToList());
            Try(() =>
            {
                var hv = Collector.Query("SELECT InstallState FROM Win32_OptionalFeature WHERE Name='Microsoft-Hyper-V-All'").FirstOrDefault();
                o["hyperV"] = hv == null ? "absent" : ((int)Collector.D(hv, "InstallState") == 1 ? "enabled" : "disabled");
            });
            Try(() => o["thirdPartyDrivers"] = Collector.Query("SELECT DeviceName, DriverProviderName, DriverVersion, DriverDate, InfName FROM Win32_PnPSignedDriver")
                .Where(x => !string.IsNullOrEmpty(Str(x["DriverProviderName"])) && !Str(x["DriverProviderName"]).StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => Str(x["DriverProviderName"])).ThenBy(x => Str(x["DeviceName"]))
                .Select(x => new Dictionary<string, object>
                {
                    ["device"] = Str(x["DeviceName"]),
                    ["provider"] = Str(x["DriverProviderName"]),
                    ["version"] = Str(x["DriverVersion"]),
                    ["date"] = DmtfDate(x["DriverDate"]),
                    ["inf"] = Str(x["InfName"]),
                }).ToList());
            Try(() => o["runningKernelDrivers"] = Collector.Query("SELECT Name, DisplayName, PathName FROM Win32_SystemDriver WHERE State='Running'")
                .OrderBy(x => Str(x["Name"]))
                .Select(x => new Dictionary<string, object> { ["name"] = Str(x["Name"]), ["displayName"] = Str(x["DisplayName"]), ["path"] = Str(x["PathName"]) })
                .ToList());
            return o;
        }

        private static void Try(Action a)
        {
            try { a(); } catch (Exception ex) { Log.Error("System info", ex); }
        }

        private static string Str(object o) => o == null ? "" : Convert.ToString(o, Json.Inv);

        private static string DmtfDate(object o)
        {
            try { return ManagementDateTimeConverter.ToDateTime(Str(o)).ToString("yyyy-MM-dd", Json.Inv); } catch { return Str(o); }
        }

        private static int RegInt(string key, string name)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(key))
                    return k?.GetValue(name) is int v ? v : -1;
            }
            catch { return -1; }
        }
    }
}
