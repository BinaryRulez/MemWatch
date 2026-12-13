using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Graphics memory per adapter and per process (the “Shared GPU memory” Task Manager shows): RAM of the PC that a
    /// graphics driver keeps for the GPU. Integrated GPUs live on it; a graphics driver that leaks makes it grow while
    /// it belongs to no program. Read from the GPU performance counters, no admin rights needed.
    /// </summary>
    internal static class Gpu
    {
        private const double MB = 1048576.0;
        private static readonly Regex AdapterInstance = new Regex(@"luid_0x([0-9a-f]{8})_0x([0-9a-f]{8})_phys_(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ProcessInstance = new Regex(@"^pid_(\d+)_luid_0x([0-9a-f]{8})_0x([0-9a-f]{8})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static Dictionary<string, string> _names;
        private static DateTime _namesAt = DateTime.MinValue;
        private static DateTime _retry = DateTime.MinValue;

        public sealed class Reading
        {
            public double SharedMB, DedicatedMB;
            /// <summary>JSON [[adapter, shared MB, dedicated MB], …]</summary>
            public string AdaptersJson = "[]";
            /// <summary>JSON [[process, shared MB, dedicated MB], …], biggest shared users first.</summary>
            public string ProcessesJson = "[]";
        }

        public static Reading Read(IDictionary<long, string> pidNames)
        {
            var r = new Reading();
            if (DateTime.Now < _retry) return r;
            try
            {
                if (_names == null || DateTime.Now - _namesAt > TimeSpan.FromHours(1)) { _names = AdapterNames(); _namesAt = DateTime.Now; }
                var adapters = new Dictionary<string, double[]>();
                foreach (var o in Collector.Query("SELECT Name, SharedUsage, DedicatedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUAdapterMemory"))
                {
                    var m = AdapterInstance.Match(o["Name"] as string ?? "");
                    if (!m.Success) continue;
                    var key = Key(m.Groups[1].Value, m.Groups[2].Value);
                    var sh = Num(o["SharedUsage"]) / MB; var de = Num(o["DedicatedUsage"]) / MB;
                    if (!adapters.TryGetValue(key, out var a)) adapters[key] = a = new double[2];
                    a[0] += sh; a[1] += de;
                }
                r.SharedMB = adapters.Values.Sum(a => a[0]);
                r.DedicatedMB = adapters.Values.Sum(a => a[1]);
                r.AdaptersJson = "[" + string.Join(",", adapters.Where(kv => kv.Value[0] + kv.Value[1] > 1)
                    .Select(kv => "[" + Json.Str(_names.TryGetValue(kv.Key, out var n) ? n : "GPU " + kv.Key) + "," + Json.Num(kv.Value[0]) + "," + Json.Num(kv.Value[1]) + "]")) + "]";

                var procs = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var o in Collector.Query("SELECT Name, SharedUsage, DedicatedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory"))
                {
                    var m = ProcessInstance.Match(o["Name"] as string ?? "");
                    if (!m.Success) continue;
                    var pid = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    var name = pidNames != null && pidNames.TryGetValue(pid, out var pn) ? pn : "pid " + pid;
                    if (!procs.TryGetValue(name, out var a)) procs[name] = a = new double[2];
                    a[0] += Num(o["SharedUsage"]) / MB; a[1] += Num(o["DedicatedUsage"]) / MB;
                }
                r.ProcessesJson = "[" + string.Join(",", procs.Where(kv => kv.Value[0] + kv.Value[1] >= 20).OrderByDescending(kv => kv.Value[0]).Take(8)
                    .Select(kv => "[" + Json.Str(kv.Key) + "," + Json.Num(kv.Value[0]) + "," + Json.Num(kv.Value[1]) + "]")) + "]";
            }
            catch (ManagementException) { _retry = DateTime.Now.AddHours(1); }
            catch (Exception ex) { Log.Error("GPU memory", ex); _retry = DateTime.Now.AddHours(1); }
            return r;
        }

        private static string Key(string high, string low) => (high + "_" + low).ToLowerInvariant();
        private static double Num(object o) { try { return o == null ? 0 : Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return 0; } }

        // ------------------------------------------------------------------ adapter names (DXGI, by LUID)
        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumAdapters1Fn(IntPtr self, int index, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDesc1Fn(IntPtr self, IntPtr desc);

        private static T Slot<T>(IntPtr com, int index) where T : class =>
            Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), index * IntPtr.Size), typeof(T)) as T;

        /// <summary>LUID → adapter description (“AMD Radeon(TM) Graphics”, “NVIDIA GeForce RTX 4060 Laptop GPU”…).</summary>
        private static Dictionary<string, string> AdapterNames()
        {
            var names = new Dictionary<string, string>();
            if (IntPtr.Size != 8) return names;
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(ref iid, out var factory) != 0 || factory == IntPtr.Zero) return names;
            var desc = Marshal.AllocHGlobal(512);
            try
            {
                var enumAdapters = Slot<EnumAdapters1Fn>(factory, 12);
                for (var i = 0; i < 16; i++)
                {
                    if (enumAdapters(factory, i, out var adapter) != 0 || adapter == IntPtr.Zero) break;
                    try
                    {
                        if (Slot<GetDesc1Fn>(adapter, 10)(adapter, desc) != 0) continue;
                        var name = Marshal.PtrToStringUni(desc, 128).TrimEnd('\0');
                        var z = name.IndexOf('\0'); if (z >= 0) name = name.Substring(0, z);
                        var low = (uint)Marshal.ReadInt32(desc, 296); var high = (uint)Marshal.ReadInt32(desc, 300);
                        var flags = Marshal.ReadInt32(desc, 304);
                        if ((flags & 2) != 0) continue; // DXGI_ADAPTER_FLAG_SOFTWARE (Microsoft Basic Render Driver)
                        names[Key(high.ToString("x8"), low.ToString("x8"))] = name.Trim();
                    }
                    finally { Marshal.Release(adapter); }
                }
            }
            catch (Exception ex) { Log.Error("GPU names", ex); }
            finally { Marshal.FreeHGlobal(desc); Marshal.Release(factory); }
            return names;
        }
    }
}
