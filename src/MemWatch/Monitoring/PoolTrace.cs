using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MemWatch.Native;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Names the driver behind a growing pool tag. A pool tag only says which driver called the allocator
    /// (for FMfn always fltmgr.sys); to know on whose behalf, the elevated helper records the allocations of that tag
    /// with their call stacks for a few minutes (Windows Performance Recorder, built into Windows), keeps those that were
    /// not given back, and attributes each one to the first driver of its stack that is neither the kernel nor the
    /// filter manager. This is the method Microsoft documents for pool leaks, done automatically and without symbols.
    /// </summary>
    internal static class PoolTrace
    {
        public static string ResultFile => Path.Combine(AppInfo.DataDir, "pooltrace.json");
        private static string WorkDir => Path.Combine(AppInfo.DataDir, "trace");

        private static readonly Guid PoolGuid = new Guid("0268a8b6-74fd-4302-9dd0-6e8f1795c0cf");
        private static readonly Guid StackWalkGuid = new Guid("def2fe46-7bd6-4b80-bd94-f57fe20d0ce3");

        /// <summary>Modules that allocate on behalf of others: the culprit is the next driver up the stack.</summary>
        private static readonly HashSet<string> Brokers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "ntoskrnl.exe", "ntkrnlmp.exe", "ntkrnlpa.exe", "ntkrpamp.exe", "ntkrla57.exe", "hal.dll", "fltmgr.sys" };

        public sealed class Owner
        {
            public string Module, Company = "", Description = "", Version = "";
            public long Count, Bytes, Allocs;
        }

        public sealed class Result
        {
            public string Tag, Error = "";
            public int Seconds;
            public long Allocs, Frees, Stacks, OutCount, OutBytes;
            public List<Owner> Owners = new List<Owner>();
            public List<Owner> Processes = new List<Owner>();
        }

        // ------------------------------------------------------------------ recording
        /// <summary>Records <paramref name="tag"/> for <paramref name="seconds"/> s and analyses it. <paramref name="during"/> runs while recording (tests).</summary>
        public static Result Run(string tag, int seconds, Action during = null)
        {
            var r = new Result { Tag = tag, Seconds = seconds };
            if (IntPtr.Size != 8) { r.Error = "64-bit Windows only"; return r; }
            Directory.CreateDirectory(WorkDir);
            var profile = Path.Combine(WorkDir, "pool.wprp");
            var etl = Path.Combine(WorkDir, "pool.etl");
            try
            {
                File.WriteAllText(profile, ProfileXml(tag), new UTF8Encoding(false));
                TryDelete(etl);
                Wpr("-cancel", 60, out _); // a session left over by a crash
                var code = Wpr("-start \"" + profile + "!MemWatchPool\" -filemode", 120, out var output);
                if (code != 0) { r.Error = "wpr -start exited with " + code + ": " + Short(output); return r; }
                var sw = Stopwatch.StartNew();
                try { during?.Invoke(); } catch (Exception ex) { Log.Error("Pool trace activity", ex); }
                var left = seconds * 1000 - (int)sw.ElapsedMilliseconds;
                if (left > 0) Thread.Sleep(left);
                code = Wpr("-stop \"" + etl + "\" -skipPdbGen", 900, out output);
                if (code != 0 && !File.Exists(etl)) code = Wpr("-stop \"" + etl + "\"", 900, out output);
                if (!File.Exists(etl)) { r.Error = "wpr -stop exited with " + code + ": " + Short(output); return r; }
                Analyze(etl, r);
            }
            catch (Exception ex) { Log.Error("Pool trace", ex); r.Error = ex.Message; }
            finally
            {
                TryDelete(etl); TryDelete(profile);
                try { foreach (var d in Directory.GetDirectories(WorkDir)) Directory.Delete(d, true); } catch { }
            }
            return r;
        }

        private static string ProfileXml(string tag)
        {
            var t = System.Security.SecurityElement.Escape(tag);
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
                   "<WindowsPerformanceRecorder Version=\"1.0\" Author=\"MemWatch\">\r\n" +
                   "  <Profiles>\r\n" +
                   "    <SystemCollector Id=\"SystemCollector\" Name=\"NT Kernel Logger\"><BufferSize Value=\"1024\" /><Buffers Value=\"256\" /></SystemCollector>\r\n" +
                   "    <SystemProvider Id=\"SystemProvider\">\r\n" +
                   "      <Keywords><Keyword Value=\"Pool\" /></Keywords>\r\n" +
                   "      <Stacks><Stack Value=\"PoolAllocation\" /><Stack Value=\"PoolAllocationSession\" /></Stacks>\r\n" +
                   "      <PoolTags><PoolTag Value=\"" + t + "\" /></PoolTags>\r\n" +
                   "    </SystemProvider>\r\n" +
                   "    <Profile Id=\"MemWatchPool.Verbose.File\" Name=\"MemWatchPool\" Description=\"MemWatch pool tag trace\" LoggingMode=\"File\" DetailLevel=\"Verbose\">\r\n" +
                   "      <Collectors><SystemCollectorId Value=\"SystemCollector\"><SystemProviderId Value=\"SystemProvider\" /></SystemCollectorId></Collectors>\r\n" +
                   "    </Profile>\r\n" +
                   "  </Profiles>\r\n" +
                   "</WindowsPerformanceRecorder>\r\n";
        }

        private static int Wpr(string args, int timeoutSec, out string output)
        {
            output = "";
            var exe = Path.Combine(Environment.SystemDirectory, "wpr.exe");
            if (!File.Exists(exe)) { output = "wpr.exe not found"; return -2; }
            using (var p = Process.Start(new ProcessStartInfo(exe, args)
                   { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                var so = p.StandardOutput.ReadToEndAsync();
                var se = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutSec * 1000)) { try { p.Kill(); } catch { } output = "timeout"; return -1; }
                output = (so.Result + " " + se.Result).Trim();
                return p.ExitCode;
            }
        }

        private static string Short(string s) { s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); return s.Length > 300 ? s.Substring(0, 300) : s; }
        private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

        // ------------------------------------------------------------------ reading the trace
        [StructLayout(LayoutKind.Explicit, Size = 448)]
        private struct EventTraceLogfile // EVENT_TRACE_LOGFILEW, x64
        {
            [FieldOffset(0)] public IntPtr LogFileName;
            [FieldOffset(28)] public uint ProcessTraceMode;
            [FieldOffset(424)] public IntPtr EventRecordCallback;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void EventRecordCallback(IntPtr record);

        [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", SetLastError = true)]
        private static extern ulong OpenTrace(ref EventTraceLogfile logfile);

        [DllImport("advapi32.dll")]
        private static extern int ProcessTrace(ulong[] handles, int count, IntPtr start, IntPtr end);

        [DllImport("advapi32.dll")]
        private static extern int CloseTrace(ulong handle);

        private const uint ProcessTraceModeEventRecord = 0x10000000, ProcessTraceModeRawTimestamp = 0x00001000;

        private sealed class Alloc { public long Bytes; public int Owner = -1; public int Pid = -1; }

        private static void Analyze(string etl, Result r)
        {
            var modules = KernelModules();
            if (modules.Count == 0) throw new InvalidOperationException("kernel module addresses are not readable");
            var bases = modules.Select(m => m.Base).ToArray();
            var tagValue = BitConverter.ToUInt32(Encoding.ASCII.GetBytes((r.Tag + "    ").Substring(0, 4)), 0) & 0x7FFFFFFF;

            var live = new Dictionary<ulong, Alloc>();
            var waiting = new Dictionary<long, KeyValuePair<int, Alloc>>(); // timestamp -> (thread, alloc) until its stack arrives
            var ownerIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var owners = new List<Owner>();
            var allocsPerOwner = new List<long>();

            int OwnerOf(ulong[] frames, int n)
            {
                string first = null;
                for (var i = 0; i < n; i++)
                {
                    var m = Find(modules, bases, frames[i]);
                    if (m == null) break; // user-mode frames: the kernel part of the stack is over
                    if (first == null) first = m.Name;
                    if (Brokers.Contains(m.Name)) continue;
                    return Index(m.Name, m.Path);
                }
                return Index(first == null ? "?" : "(" + first + ")", null);
            }
            int Index(string name, string path)
            {
                if (ownerIndex.TryGetValue(name, out var i)) return i;
                var o = new Owner { Module = name };
                if (path != null) Describe(o, path);
                owners.Add(o); allocsPerOwner.Add(0);
                return ownerIndex[name] = owners.Count - 1;
            }

            var frameBuf = new ulong[256];
            EventRecordCallback cb = rec =>
            {
                try
                {
                    var provider = ReadGuid(rec, 24);
                    var opcode = Marshal.ReadByte(rec, 45);
                    var flags = (ushort)Marshal.ReadInt16(rec, 4);
                    var ps = (flags & 0x0020) != 0 ? 4 : 8; // EVENT_HEADER_FLAG_32_BIT_HEADER
                    var len = (ushort)Marshal.ReadInt16(rec, 86);
                    var data = Marshal.ReadIntPtr(rec, 96);
                    if (provider == PoolGuid)
                    {
                        if (len < 8 + ps) return;
                        var tag = (uint)Marshal.ReadInt32(data, 4) & 0x7FFFFFFF;
                        if (tag != tagValue) return;
                        if (opcode == 32 || opcode == 33) // PoolAlloc, PoolSessionAlloc
                        {
                            if (len < 8 + 2 * ps) return;
                            var a = new Alloc { Bytes = ReadPtr(data, 8, ps) };
                            var entry = (ulong)ReadPtr(data, 8 + ps, ps);
                            live[entry] = a;
                            r.Allocs++;
                            waiting[Marshal.ReadInt64(rec, 16)] = new KeyValuePair<int, Alloc>(Marshal.ReadInt32(rec, 8), a);
                        }
                        else if (opcode == 34 || opcode == 35) // PoolFree, PoolSessionFree
                        {
                            var entry = (ulong)ReadPtr(data, len >= 8 + 2 * ps ? 8 + ps : 8, ps);
                            if (live.Remove(entry)) r.Frees++;
                        }
                    }
                    else if (provider == StackWalkGuid && opcode == 32)
                    {
                        if (len < 16 + ps) return;
                        var ts = Marshal.ReadInt64(data, 0);
                        if (!waiting.TryGetValue(ts, out var w)) return;
                        var thread = Marshal.ReadInt32(data, 12);
                        if (w.Key != thread) return;
                        waiting.Remove(ts);
                        var n = Math.Min(frameBuf.Length, (len - 16) / ps);
                        for (var i = 0; i < n; i++) frameBuf[i] = (ulong)ReadPtr(data, 16 + i * ps, ps);
                        w.Value.Owner = OwnerOf(frameBuf, n);
                        w.Value.Pid = Marshal.ReadInt32(data, 8);
                        allocsPerOwner[w.Value.Owner]++;
                        r.Stacks++;
                    }
                }
                catch { /* one malformed event must not stop the analysis */ }
            };

            var name = Marshal.StringToHGlobalUni(etl);
            try
            {
                var lf = new EventTraceLogfile
                {
                    LogFileName = name,
                    ProcessTraceMode = ProcessTraceModeEventRecord | ProcessTraceModeRawTimestamp,
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(cb),
                };
                var h = OpenTrace(ref lf);
                if (h == ulong.MaxValue || h == 0x00000000FFFFFFFF) throw new InvalidOperationException("OpenTrace failed: " + Marshal.GetLastWin32Error());
                try
                {
                    var err = ProcessTrace(new[] { h }, 1, IntPtr.Zero, IntPtr.Zero);
                    if (err != 0 && r.Allocs == 0) throw new InvalidOperationException("ProcessTrace failed: " + err);
                }
                finally { CloseTrace(h); }
            }
            finally { Marshal.FreeHGlobal(name); GC.KeepAlive(cb); }

            var procs = new Dictionary<int, Owner>();
            foreach (var a in live.Values)
            {
                r.OutCount++; r.OutBytes += a.Bytes;
                if (a.Owner >= 0) { owners[a.Owner].Count++; owners[a.Owner].Bytes += a.Bytes; }
                if (a.Pid >= 0)
                {
                    if (!procs.TryGetValue(a.Pid, out var p)) procs[a.Pid] = p = new Owner { Module = ProcessName(a.Pid) };
                    p.Count++; p.Bytes += a.Bytes;
                }
            }
            for (var i = 0; i < owners.Count; i++) owners[i].Allocs = allocsPerOwner[i];
            r.Owners = owners.Where(o => o.Allocs > 0).OrderByDescending(o => o.Bytes).ThenByDescending(o => o.Allocs).Take(12).ToList();
            r.Processes = procs.Values.OrderByDescending(o => o.Bytes).Take(6).ToList();
        }

        private static Guid ReadGuid(IntPtr p, int offset)
        {
            var b = new byte[16];
            Marshal.Copy(IntPtr.Add(p, offset), b, 0, 16);
            return new Guid(b);
        }

        private static long ReadPtr(IntPtr p, int offset, int size) =>
            size == 8 ? Marshal.ReadInt64(p, offset) : (long)(uint)Marshal.ReadInt32(p, offset);

        private static string ProcessName(int pid)
        {
            if (pid == 0) return "Idle";
            if (pid == 4) return "System";
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; } catch { return "pid " + pid; }
        }

        // ------------------------------------------------------------------ kernel modules (address -> driver file)
        private sealed class Module { public ulong Base, End; public string Name, Path; }

        private static Module Find(List<Module> modules, ulong[] bases, ulong address)
        {
            var i = Array.BinarySearch(bases, address);
            if (i < 0) i = ~i - 1;
            if (i < 0) return null;
            var m = modules[i];
            return address < m.End ? m : null;
        }

        /// <summary>NtQuerySystemInformation(SystemModuleInformation): every loaded kernel module with its address range (needs SeDebugPrivilege on recent Windows).</summary>
        private static List<Module> KernelModules()
        {
            const int SystemModuleInformation = 11, Entry = 296;
            NtSystem.EnablePrivilege("SeDebugPrivilege");
            var size = 1 << 18;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var buf = Marshal.AllocHGlobal(size);
                try
                {
                    var st = NtSystem.NtQuerySystemInformation(SystemModuleInformation, buf, size, out var needed);
                    if (st == NtSystem.StatusInfoLengthMismatch || st == NtSystem.StatusBufferTooSmall) { size = Math.Max(size * 2, needed + 4096); continue; }
                    if (st != NtSystem.StatusSuccess) throw new NativeQueryException("SystemModuleInformation", st);
                    var count = Marshal.ReadInt32(buf);
                    var list = new List<Module>();
                    var path = new byte[256];
                    for (var i = 0; i < count && 8 + (long)(i + 1) * Entry <= size; i++)
                    {
                        var e = IntPtr.Add(buf, 8 + i * Entry);
                        var b = (ulong)Marshal.ReadInt64(e, 16);
                        var s = (uint)Marshal.ReadInt32(e, 24);
                        if (b == 0 || s == 0) continue;
                        Marshal.Copy(IntPtr.Add(e, 40), path, 0, 256);
                        var full = Encoding.Default.GetString(path).TrimEnd('\0');
                        var z = full.IndexOf('\0'); if (z >= 0) full = full.Substring(0, z);
                        var off = (ushort)Marshal.ReadInt16(e, 38);
                        var nm = off < full.Length ? full.Substring(off) : System.IO.Path.GetFileName(full);
                        list.Add(new Module { Base = b, End = b + s, Name = nm.ToLowerInvariant(), Path = full });
                    }
                    return list.OrderBy(m => m.Base).ToList();
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            throw new InvalidOperationException("module list kept growing");
        }

        private static void Describe(Owner o, string path)
        {
            try
            {
                var p = TagResolver.NormalizePath(path);
                if (p == null || !File.Exists(p)) p = System.IO.Path.Combine(Environment.SystemDirectory, "drivers", o.Module);
                if (!File.Exists(p)) return;
                var v = FileVersionInfo.GetVersionInfo(p);
                o.Company = (v.CompanyName ?? "").Trim();
                o.Description = (v.FileDescription ?? "").Trim();
                o.Version = (v.FileVersion ?? "").Trim();
            }
            catch { }
        }

        // ------------------------------------------------------------------ result file
        public static string ToJson(Result r)
        {
            object Row(Owner o) => new Dictionary<string, object>
            {
                ["m"] = o.Module, ["company"] = o.Company, ["desc"] = o.Description, ["ver"] = o.Version,
                ["n"] = o.Count, ["kb"] = o.Bytes / 1024, ["allocs"] = o.Allocs,
            };
            return Json.Serialize(new Dictionary<string, object>
            {
                ["t"] = Json.Ts(DateTime.Now), ["tag"] = r.Tag, ["sec"] = r.Seconds, ["err"] = r.Error ?? "",
                ["allocs"] = r.Allocs, ["frees"] = r.Frees, ["stacks"] = r.Stacks, ["outN"] = r.OutCount, ["outKb"] = r.OutBytes / 1024,
                ["owners"] = r.Owners.Select(Row).ToList(), ["procs"] = r.Processes.Select(Row).ToList(),
            });
        }

        public static void Save(Result r, string file = null)
        {
            try { File.WriteAllText(file ?? ResultFile, ToJson(r), new UTF8Encoding(false)); }
            catch (Exception ex) { Log.Error("Pool trace save", ex); }
        }

        /// <summary>The last result as JSON for data.js ("{}" when no trace ran).</summary>
        public static string SavedJson()
        {
            try { return File.Exists(ResultFile) ? File.ReadAllText(ResultFile, Encoding.UTF8).Trim() : "{}"; }
            catch { return "{}"; }
        }

        public static DateTime LastRun()
        {
            try { return File.Exists(ResultFile) ? File.GetLastWriteTime(ResultFile) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }

        // ------------------------------------------------------------------ when to trace (elevated helper)
        /// <summary>Stops a recording left running when the helper exits.</summary>
        public static void CancelIfRunning()
        {
            if (_running) { Wpr("-cancel", 60, out _); _running = false; }
        }

        private static List<PoolTags.Tag> _base;
        private static DateTime _baseTime;
        private static volatile bool _running;

        /// <summary>Called by the helper loop: after 2 h, traces the fastest-growing tag once a day (15 minutes, in the background).</summary>
        public static void MaybeStart()
        {
            if (_running) return;
            try
            {
                var now = DateTime.Now;
                if (_base == null) { _base = PoolTags.Query(); _baseTime = now; return; }
                var hours = (now - _baseTime).TotalHours;
                if (hours < 2 || (now - LastRun()).TotalHours < 24) return;
                var before = _base.ToDictionary(t => t.Name, t => t.Total);
                var top = PoolTags.Query()
                    .Where(t => !t.Name.StartsWith("sm", StringComparison.Ordinal) && !t.Name.StartsWith("Mm", StringComparison.Ordinal)) // compression store, memory manager (follows mapped files)
                    .Select(t => new { t.Name, Growth = t.Total - (before.TryGetValue(t.Name, out var b) ? b : 0) })
                    .OrderByDescending(x => x.Growth).FirstOrDefault();
                if (top == null || top.Growth < 40L << 20 || top.Growth / hours * 24 < 200L << 20) return;
                _running = true;
                new Thread(() =>
                {
                    try
                    {
                        Log.Write("Pool trace: recording tag " + top.Name + " (" + (top.Growth >> 20) + " MB in " + hours.ToString("0.0") + " h)");
                        var r = Run(top.Name, 15 * 60);
                        Save(r);
                        Log.Write("Pool trace: " + (r.Error.Length > 0 ? "error " + r.Error : r.Allocs + " allocations, " + r.Stacks + " stacks, top " + (r.Owners.FirstOrDefault()?.Module ?? "-")));
                    }
                    finally { _running = false; }
                }) { IsBackground = true, Name = "PoolTrace", Priority = ThreadPriority.BelowNormal }.Start();
            }
            catch (Exception ex) { Log.Error("Pool trace check", ex); }
        }
    }
}
