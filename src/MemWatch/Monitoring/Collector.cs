using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>Reads system and per-process memory counters (WMI raw performance classes, language independent).</summary>
    internal static class Collector
    {
        private const double MB = 1048576.0;
        public const int TopNames = 20;
        public const int TopCommitNames = 10;
        public const int TopPids = 10;

        private static readonly Regex InstanceSuffix = new Regex(@"#\d+$", RegexOptions.Compiled);
        /// <summary>The compressed memory store: holds compressed pages of other programs, it is not a program.</summary>
        private static readonly Regex CompressionName = new Regex(@"^(Memory Compression|MemCompression)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        /// <summary>Virtualization-based security (secure kernel, Credential Guard).</summary>
        private static readonly Regex SecureName = new Regex(@"^(Secure System|LsaIso)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static DateTime _hvRetry = DateTime.MinValue;

        private sealed class ProcAgg
        {
            public double Priv, Com;
            public int Count;
            public long Handles;
        }

        public static Sample Take()
        {
            var s = new Sample { Time = DateTime.Now };

            double totalKb = 0;
            foreach (var o in Query("SELECT TotalVisibleMemorySize, LastBootUpTime FROM Win32_OperatingSystem"))
            {
                totalKb = D(o, "TotalVisibleMemorySize");
                var boot = o["LastBootUpTime"] as string;
                if (!string.IsNullOrEmpty(boot)) s.BootTime = ManagementDateTimeConverter.ToDateTime(boot);
            }

            ManagementBaseObject mem = Query("SELECT * FROM Win32_PerfRawData_PerfOS_Memory").FirstOrDefault();
            if (mem == null) throw new InvalidOperationException("Win32_PerfRawData_PerfOS_Memory returned nothing");

            var byName = new Dictionary<string, ProcAgg>(StringComparer.OrdinalIgnoreCase);
            var pids = new List<(string Name, long Pid, double Priv, double Com, long Handles)>();
            double sumPriv = 0, sumCom = 0, compressed = 0, secure = 0;
            long sumHandles = 0;
            int count = 0;
            foreach (var p in Query("SELECT Name, IDProcess, WorkingSetPrivate, PrivateBytes, HandleCount FROM Win32_PerfRawData_PerfProc_Process"))
            {
                var name = p["Name"] as string ?? "?";
                if (name == "_Total" || name == "Idle") continue;
                name = InstanceSuffix.Replace(name, "");
                var priv = D(p, "WorkingSetPrivate") / MB;
                var com = D(p, "PrivateBytes") / MB;
                var handles = (long)D(p, "HandleCount");
                if (CompressionName.IsMatch(name)) compressed += priv;
                else if (SecureName.IsMatch(name)) secure += priv;
                else sumPriv += priv;
                sumCom += com; sumHandles += handles; count++;
                if (!byName.TryGetValue(name, out var a)) byName[name] = a = new ProcAgg();
                a.Priv += priv; a.Com += com; a.Count++; a.Handles += handles;
                pids.Add((name, (long)D(p, "IDProcess"), priv, com, handles));
            }

            var selected = byName.OrderByDescending(kv => kv.Value.Priv).Take(TopNames).Select(kv => kv.Key)
                .Union(byName.OrderByDescending(kv => kv.Value.Com).Take(TopCommitNames).Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase)
                .ToList();
            s.ProcessesJson = "[" + string.Join(",", selected.Select(n =>
            {
                var a = byName[n];
                return "[" + Json.Str(n) + "," + Json.Num(a.Priv) + "," + Json.Num(a.Com) + "," + a.Count + "," + a.Handles + "]";
            })) + "]";
            s.TopPidsJson = "[" + string.Join(",", pids.OrderByDescending(x => x.Com).Take(TopPids).Select(x =>
                "[" + Json.Str(x.Name) + "," + x.Pid + "," + Json.Num(x.Priv) + "," + Json.Num(x.Com) + "," + x.Handles + "]")) + "]";
            foreach (var kv in byName) s.PrivByName[kv.Key] = kv.Value.Priv;
            s.NamesJson = "[" + string.Join(",", byName.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(Json.Str)) + "]";

            double tot = totalKb / 1024.0;
            double avail = D(mem, "AvailableBytes") / MB;
            var v = s.V;
            v["tot"] = tot;
            v["used"] = tot - avail;
            v["avail"] = avail;
            v["com"] = D(mem, "CommittedBytes") / MB;
            v["lim"] = D(mem, "CommitLimit") / MB;
            v["pp"] = D(mem, "PoolPagedResidentBytes") / MB;
            v["ppv"] = D(mem, "PoolPagedBytes") / MB;
            v["np"] = D(mem, "PoolNonpagedBytes") / MB;
            v["drv"] = D(mem, "SystemDriverResidentBytes") / MB;
            v["code"] = D(mem, "SystemCodeResidentBytes") / MB;
            v["fc"] = D(mem, "SystemCacheResidentBytes") / MB;
            v["mod"] = D(mem, "ModifiedPageListBytes") / MB;
            v["sb"] = (D(mem, "StandbyCacheCoreBytes") + D(mem, "StandbyCacheNormalPriorityBytes") + D(mem, "StandbyCacheReserveBytes")) / MB;
            v["free"] = D(mem, "FreeAndZeroPageListBytes") / MB;
            v["priv"] = sumPriv;
            v["mc"] = compressed;
            v["vbs"] = secure;
            v["hv"] = HypervisorMB();
            var gpu = Gpu.Read(pids.GroupBy(x => x.Pid).ToDictionary(g => g.Key, g => g.First().Name));
            v["gsh"] = gpu.SharedMB;
            v["gde"] = gpu.DedicatedMB;
            try
            {
                var line = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;
                v["ac"] = line == System.Windows.Forms.PowerLineStatus.Online ? 1 : line == System.Windows.Forms.PowerLineStatus.Offline ? 0 : -1;
            }
            catch { v["ac"] = -1; }
            s.GpuJson = gpu.AdaptersJson;
            s.GpuProcessesJson = gpu.ProcessesJson;
            v["pcom"] = sumCom;
            v["h"] = sumHandles;
            v["n"] = count;
            // "Unattributed": used memory minus everything we can attribute. Holds page tables, shared/mapped memory,
            // driver-locked memory, memory given to the hypervisor, kernel stacks...
            var na = v["used"] - sumPriv - compressed - secure - v["pp"] - v["np"] - v["drv"] - v["code"] - v["fc"] - v["mod"];
            v["na"] = Math.Max(0, na);
            return s;
        }

        /// <summary>
        /// Memory deposited by the root partition into the hypervisor (Hyper-V, virtualization-based security), in MB.
        /// -1 when Windows does not expose the counter (no hypervisor, or not readable without admin rights).
        /// </summary>
        private static double HypervisorMB()
        {
            if (DateTime.Now < _hvRetry) return -1;
            try
            {
                double pages = 0;
                var found = false;
                foreach (var o in Query("SELECT Name, DepositedPages FROM Win32_PerfRawData_HvStats_HyperVHypervisorRootPartition"))
                {
                    if (string.Equals(o["Name"] as string, "_Total", StringComparison.OrdinalIgnoreCase)) continue;
                    pages += D(o, "DepositedPages");
                    found = true;
                }
                if (found) return pages * 4096 / MB;
            }
            catch (ManagementException) { }
            catch (Exception ex) { Log.Error("Hypervisor counter", ex); }
            _hvRetry = DateTime.Now.AddHours(1);
            return -1;
        }

        /// <summary>Full process list for the export (one row per process).</summary>
        public static List<string[]> ProcessTable()
        {
            var rows = new List<string[]>();
            foreach (var p in Query("SELECT Name, IDProcess, WorkingSetPrivate, PrivateBytes, WorkingSet, HandleCount, ThreadCount FROM Win32_PerfRawData_PerfProc_Process"))
            {
                var name = p["Name"] as string ?? "?";
                if (name == "_Total" || name == "Idle") continue;
                rows.Add(new[]
                {
                    InstanceSuffix.Replace(name, ""),
                    ((long)D(p, "IDProcess")).ToString(Json.Inv),
                    Json.Num(D(p, "WorkingSetPrivate") / MB),
                    Json.Num(D(p, "PrivateBytes") / MB),
                    Json.Num(D(p, "WorkingSet") / MB),
                    ((long)D(p, "HandleCount")).ToString(Json.Inv),
                    ((long)D(p, "ThreadCount")).ToString(Json.Inv),
                });
            }
            return rows.OrderByDescending(r => double.Parse(r[3], Json.Inv)).ToList();
        }

        public static List<ManagementBaseObject> Query(string wql, string scope = null)
        {
            using (var searcher = scope == null ? new ManagementObjectSearcher(wql) : new ManagementObjectSearcher(scope, wql))
            using (var results = searcher.Get())
            {
                return results.Cast<ManagementBaseObject>().ToList();
            }
        }

        public static double D(ManagementBaseObject o, string prop)
        {
            try
            {
                var v = o[prop];
                return v == null ? 0 : Convert.ToDouble(v, Json.Inv);
            }
            catch (ManagementException)
            {
                return 0;
            }
        }
    }
}
