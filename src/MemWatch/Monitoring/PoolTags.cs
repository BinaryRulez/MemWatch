using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using MemWatch.Native;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Kernel pool usage per tag (what PoolMon shows), from NtQuerySystemInformation(SystemPoolTagInformation).
    /// Every driver labels its pool allocations with a 4-character tag, so a growing tag points at the leaking driver.
    /// </summary>
    internal static class PoolTags
    {
        public sealed class Tag
        {
            public string Name;
            public long PagedBytes, NonPagedBytes;
            public long PagedLive, NonPagedLive; // allocations minus frees
            public long Total => PagedBytes + NonPagedBytes;
        }

        /// <summary>Reads every pool tag. Throws NativeQueryException when Windows refuses the query.</summary>
        public static List<Tag> Query()
        {
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException("pool tags are read on 64-bit Windows only");
            var size = 1 << 20;
            for (var attempt = 0; attempt < 6; attempt++)
            {
                var buf = Marshal.AllocHGlobal(size);
                try
                {
                    var st = NtSystem.NtQuerySystemInformation(NtSystem.SystemPoolTagInformation, buf, size, out var needed);
                    if (st == NtSystem.StatusInfoLengthMismatch || st == NtSystem.StatusBufferTooSmall)
                    {
                        size = Math.Max(size * 2, needed + 65536);
                        continue;
                    }
                    if (st != NtSystem.StatusSuccess) throw new NativeQueryException("SystemPoolTagInformation", st);
                    return Parse(buf, size);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            throw new InvalidOperationException("pool tag buffer kept growing");
        }

        // x64 layout: ULONG Count; (pad) SYSTEM_POOLTAG[Count], each 40 bytes:
        //   0 Tag[4] · 4 PagedAllocs · 8 PagedFrees · 16 PagedUsed (SIZE_T) · 24 NonPagedAllocs · 28 NonPagedFrees · 32 NonPagedUsed (SIZE_T)
        private static List<Tag> Parse(IntPtr buf, int size)
        {
            const int Entry = 40, First = 8;
            var count = Marshal.ReadInt32(buf);
            if (count < 0 || First + (long)count * Entry > size) throw new InvalidOperationException("unexpected pool tag count " + count);
            var list = new List<Tag>(count);
            var raw = new byte[4];
            for (var i = 0; i < count; i++)
            {
                var p = IntPtr.Add(buf, First + i * Entry);
                Marshal.Copy(p, raw, 0, 4);
                list.Add(new Tag
                {
                    Name = TagText(raw),
                    PagedLive = (uint)Marshal.ReadInt32(p, 4) - (long)(uint)Marshal.ReadInt32(p, 8),
                    PagedBytes = Marshal.ReadInt64(p, 16),
                    NonPagedLive = (uint)Marshal.ReadInt32(p, 24) - (long)(uint)Marshal.ReadInt32(p, 28),
                    NonPagedBytes = Marshal.ReadInt64(p, 32),
                });
            }
            return list;
        }

        public static string TagText(byte[] raw)
        {
            var sb = new StringBuilder(4);
            foreach (var b in raw) sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '?');
            return sb.ToString();
        }

        /// <summary>
        /// One JSON line for pooltags.jsonl: the biggest tags, plus every tag listed in <paramref name="keep"/>
        /// so the growth of a tag can be followed even when it is small. Values in KB.
        /// </summary>
        public static string ToLine(DateTime time, DateTime bootTime, List<Tag> tags, ICollection<string> keep, int top = 50)
        {
            var chosen = tags.OrderByDescending(t => t.Total).Take(top)
                .Concat(tags.Where(t => keep != null && keep.Contains(t.Name)))
                .GroupBy(t => t.Name).Select(g => g.First())
                .Where(t => t.Total > 0);
            var sb = new StringBuilder(4096);
            sb.Append("{\"t\":\"").Append(Json.Ts(time)).Append("\",\"bt\":\"").Append(Json.Ts(bootTime)).Append('"');
            sb.Append(",\"np\":").Append(Json.Num(tags.Sum(t => t.NonPagedBytes) / 1048576.0));
            sb.Append(",\"pp\":").Append(Json.Num(tags.Sum(t => t.PagedBytes) / 1048576.0));
            sb.Append(",\"tags\":[");
            var first = true;
            foreach (var t in chosen)
            {
                if (!first) sb.Append(',');
                first = false;
                // [tag, non-paged KB, paged KB, non-paged live allocations, paged live allocations]
                sb.Append('[').Append(Json.Str(t.Name)).Append(',')
                  .Append(Json.Num(t.NonPagedBytes / 1024.0)).Append(',').Append(Json.Num(t.PagedBytes / 1024.0)).Append(',')
                  .Append(t.NonPagedLive.ToString(Json.Inv)).Append(',').Append(t.PagedLive.ToString(Json.Inv)).Append(']');
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}
