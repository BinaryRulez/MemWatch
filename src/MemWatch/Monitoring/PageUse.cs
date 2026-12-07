using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using MemWatch.Native;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Physical memory broken down by use, page by page, like RAMMap's "Use Counts" tab.
    /// Reads the PFN database through NtQuerySystemInformation(SystemSuperfetchInformation).
    /// Needs administrator rights (SeProfileSingleProcessPrivilege): it runs in the optional elevated helper.
    /// </summary>
    internal static class PageUse
    {
        // MMPFNUSE_* values of MEMORY_FRAME_INFORMATION.UseDescription, in this order.
        public static readonly string[] UseKeys =
            { "priv", "file", "pfm", "pt", "pp", "np", "pte", "sess", "meta", "awe", "lock", "kstk" };

        public sealed class Result
        {
            public double PageMB;                 // size of a page in MB
            public long TotalPages;
            public readonly long[] ActiveByUse = new long[16];
            public long Zero, Free, Standby, Modified, Bad;
            public double Seconds;
        }

        private const int SuperfetchPfnQuery = 6;
        private const int SuperfetchMemoryRangesQuery = 17;
        private const int Version = 45;
        private const int Magic = 0x6B756843; // 'kuhC'
        private const int RequestHeader = 192; // Version, Flags, PfnCount, SYSTEM_MEMORY_LIST_INFORMATION (22 pointers)
        private const int Identity = 24;       // MMPFN_IDENTITY: u1, PageFrameIndex, u2
        private const int Batch = 65536;

        public static Result Query()
        {
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException("64-bit Windows only");
            NtSystem.EnablePrivilege("SeProfileSingleProcessPrivilege");
            NtSystem.EnablePrivilege("SeDebugPrivilege");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ranges = Ranges();
            var r = new Result { PageMB = Environment.SystemPageSize / 1048576.0 };
            var size = RequestHeader + Batch * Identity;
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                foreach (var (basePfn, count) in ranges)
                {
                    for (long done = 0; done < count; done += Batch)
                    {
                        var n = (int)Math.Min(Batch, count - done);
                        ZeroMemory(buf, RequestHeader + n * Identity);
                        Marshal.WriteInt32(buf, 0, 1);                 // PF_PFN_PRIO_REQUEST_VERSION
                        Marshal.WriteInt32(buf, 4, 1);                 // PF_PFN_PRIO_REQUEST_QUERY_MEMORY_LIST
                        Marshal.WriteInt64(buf, 8, n);                 // PfnCount
                        for (var i = 0; i < n; i++)
                            Marshal.WriteInt64(buf, RequestHeader + i * Identity + 8, basePfn + done + i);
                        var st = Superfetch(SuperfetchPfnQuery, buf, RequestHeader + n * Identity);
                        if (st != NtSystem.StatusSuccess) throw new NativeQueryException("SuperfetchPfnQuery", st);
                        for (var i = 0; i < n; i++)
                        {
                            var u1 = Marshal.ReadInt64(buf, RequestHeader + i * Identity);
                            var use = (int)(u1 & 0xF);
                            var list = (int)((u1 >> 4) & 0x7);
                            switch (list)
                            {
                                case 0: r.Zero++; break;
                                case 1: r.Free++; break;
                                case 2: r.Standby++; break;
                                case 3: case 4: r.Modified++; break;
                                case 5: r.Bad++; break;
                                default: r.ActiveByUse[use]++; break; // 6 active, 7 transition
                            }
                        }
                        r.TotalPages += n;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            r.Seconds = sw.Elapsed.TotalSeconds;
            return r;
        }

        private static int Superfetch(int infoClass, IntPtr data, int length)
        {
            // SUPERFETCH_INFORMATION (x64): Version, Magic, InfoClass, (pad), Data pointer, Length, (pad) = 32 bytes.
            var hdr = Marshal.AllocHGlobal(32);
            try
            {
                ZeroMemory(hdr, 32);
                Marshal.WriteInt32(hdr, 0, Version);
                Marshal.WriteInt32(hdr, 4, Magic);
                Marshal.WriteInt32(hdr, 8, infoClass);
                Marshal.WriteIntPtr(hdr, 16, data);
                Marshal.WriteInt32(hdr, 24, length);
                return NtSystem.NtQuerySystemInformation(NtSystem.SystemSuperfetchInformation, hdr, 32, out _);
            }
            finally { Marshal.FreeHGlobal(hdr); }
        }

        /// <summary>Physical memory ranges (base PFN, page count). Tries the V1 then the V2 layout.</summary>
        private static List<(long, long)> Ranges()
        {
            const int Size = 1 << 16;
            var buf = Marshal.AllocHGlobal(Size);
            try
            {
                var last = 0;
                foreach (var v in new[] { 1, 2 })
                {
                    ZeroMemory(buf, Size);
                    Marshal.WriteInt32(buf, 0, v);
                    last = Superfetch(SuperfetchMemoryRangesQuery, buf, Size);
                    if (last != NtSystem.StatusSuccess) continue;
                    // V1: Version, RangeCount, ranges at 8. V2: Version, Flags, RangeCount, (pad), ranges at 16.
                    var count = Marshal.ReadInt32(buf, v == 1 ? 4 : 8);
                    var first = v == 1 ? 8 : 16;
                    if (count <= 0 || first + count * 16 > Size) continue;
                    var list = new List<(long, long)>();
                    for (var i = 0; i < count; i++)
                        list.Add((Marshal.ReadInt64(buf, first + i * 16), Marshal.ReadInt64(buf, first + i * 16 + 8)));
                    return list;
                }
                throw new NativeQueryException("SuperfetchMemoryRangesQuery", last);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        private static void ZeroMemory(IntPtr p, int len)
        {
            var zeros = new byte[Math.Min(len, 1 << 16)];
            for (var off = 0; off < len; off += zeros.Length)
                Marshal.Copy(zeros, 0, IntPtr.Add(p, off), Math.Min(zeros.Length, len - off));
        }

        /// <summary>One JSON line for pages.jsonl. Values in MB.</summary>
        public static string ToLine(DateTime time, DateTime bootTime, Result r)
        {
            double Mb(long pages) => pages * r.PageMB;
            var sb = new StringBuilder(512);
            sb.Append("{\"t\":\"").Append(Json.Ts(time)).Append("\",\"bt\":\"").Append(Json.Ts(bootTime)).Append('"');
            for (var i = 0; i < UseKeys.Length; i++) sb.Append(",\"").Append(UseKeys[i]).Append("\":").Append(Json.Num(Mb(r.ActiveByUse[i])));
            long other = 0;
            for (var i = UseKeys.Length; i < 16; i++) other += r.ActiveByUse[i];
            sb.Append(",\"other\":").Append(Json.Num(Mb(other)));
            sb.Append(",\"zero\":").Append(Json.Num(Mb(r.Zero)));
            sb.Append(",\"free\":").Append(Json.Num(Mb(r.Free)));
            sb.Append(",\"sb\":").Append(Json.Num(Mb(r.Standby)));
            sb.Append(",\"mod\":").Append(Json.Num(Mb(r.Modified)));
            sb.Append(",\"bad\":").Append(Json.Num(Mb(r.Bad)));
            sb.Append(",\"tot\":").Append(Json.Num(Mb(r.TotalPages)));
            sb.Append(",\"sec\":").Append(r.Seconds.ToString("0.0", Json.Inv));
            sb.Append('}');
            return sb.ToString();
        }
    }
}
