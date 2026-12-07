using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using MemWatch.Util;

namespace MemWatch.Monitoring
{
    /// <summary>
    /// Imports boots, shutdowns, sessions and sleep events from the Windows System log.
    /// Details are stored as language-neutral codes; the dashboard translates them.
    /// </summary>
    internal static class EventCollector
    {
        private static readonly int[] Ids = { 1, 13, 27, 41, 42, 506, 507, 1074, 7001, 7002 };
        private static readonly Regex RestartWord = new Regex("red[ée]marr|restart|reboot", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Event ids added after 1.0 (Modern Standby), imported once over the whole retention period.</summary>
        private static readonly int[] IdsAddedInSchema1 = { 506, 507 };
        private const int Schema = 1;

        public static void Update(Store store)
        {
            if (store.State.EventSchema < Schema && store.State.MaxRecordId > 0) Backfill(store);
            Import(store);
        }

        private static void Backfill(Store store)
        {
            try
            {
                var since = DateTime.Now.AddDays(-Store.RetentionDays);
                foreach (var r in Read(IdsAddedInSchema1, since))
                    using (r)
                    {
                        var (kind, detail) = Classify(r);
                        // Newer records are imported by Import() as usual.
                        if (kind != null && r.TimeCreated.HasValue && (r.RecordId ?? 0) <= store.State.MaxRecordId)
                            store.AddEvent(r.TimeCreated.Value, kind, detail, "os", r.RecordId ?? 0);
                    }
                store.State.EventSchema = Schema;
                store.SaveState();
            }
            catch (Exception ex) { Log.Error("Event backfill", ex); }
        }

        private static List<EventRecord> Read(int[] ids, DateTime since)
        {
            var xpath = "*[System[(" + string.Join(" or ", ids.Select(i => "EventID=" + i)) + ") and TimeCreated[@SystemTime>='" +
                        since.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + "']]]";
            var records = new List<EventRecord>();
            using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath)))
            {
                EventRecord r;
                while ((r = reader.ReadEvent()) != null) records.Add(r);
            }
            return records;
        }

        private static void Import(Store store)
        {
            var since = DateTime.Now.AddDays(-Store.RetentionDays);
            if (Json.TryParseTs(store.State.LastEventTime, out var last)) since = last.AddMinutes(-5);

            var xpath = "*[System[(" + string.Join(" or ", Ids.Select(i => "EventID=" + i)) + ") and TimeCreated[@SystemTime>='" +
                        since.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + "']]]";
            var records = new List<EventRecord>();
            try
            {
                using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath)))
                {
                    EventRecord r;
                    while ((r = reader.ReadEvent()) != null) records.Add(r);
                }

                records.Sort((a, b) => (a.RecordId ?? 0).CompareTo(b.RecordId ?? 0));
                if (records.Count > 0 && (records[records.Count - 1].RecordId ?? 0) < store.State.MaxRecordId)
                    store.State.MaxRecordId = 0; // the log was cleared

                foreach (var r in records)
                {
                    var rid = r.RecordId ?? 0;
                    if (rid <= store.State.MaxRecordId) continue;
                    var (kind, detail) = Classify(r);
                    if (kind != null && r.TimeCreated.HasValue) store.AddEvent(r.TimeCreated.Value, kind, detail, "os", rid);
                    if (rid > store.State.MaxRecordId) store.State.MaxRecordId = rid;
                }
                store.State.LastEventTime = Json.Ts(DateTime.Now);
                if (store.State.EventSchema < Schema) store.State.EventSchema = Schema; // first import already covers every id
                store.SaveState();
            }
            catch (Exception ex)
            {
                Log.Error("Event log", ex);
            }
            finally
            {
                foreach (var r in records) r.Dispose();
            }
        }

        private static (string kind, string detail) Classify(EventRecord r)
        {
            var p = r.Properties;
            object Prop(int i) => p != null && p.Count > i ? p[i].Value : null;
            switch (r.ProviderName + "|" + r.Id)
            {
                case "Microsoft-Windows-Kernel-Boot|27":
                    switch (ToInt(Prop(0)))
                    {
                        case 0: return ("boot_cold", "");
                        case 1: return ("boot_fast", "");
                        case 2: return ("resume_hib", "");
                        default: return ("boot_cold", "type " + ToInt(Prop(0)));
                    }
                case "Microsoft-Windows-Kernel-General|13":
                    return ("shutdown", "");
                case "Microsoft-Windows-Kernel-Power|41":
                    var code = ToLong(Prop(0));
                    return ("crash", code != 0 ? "bugcheck:0x" + code.ToString("X", CultureInfo.InvariantCulture) : "nobugcheck");
                case "Microsoft-Windows-Kernel-Power|42":
                    var state = ToInt(Prop(0));
                    return (state >= 4 ? "hibernate" : "sleep", "S" + state);
                case "Microsoft-Windows-Kernel-Power|506":
                    return ("standby_in", "");   // entering Modern Standby (laptops that never use S3 sleep)
                case "Microsoft-Windows-Kernel-Power|507":
                    return ("standby_out", "");  // leaving Modern Standby
                case "Microsoft-Windows-Power-Troubleshooter|1":
                    return ("wake", "");
                case "User32|1074":
                    var proc = Convert.ToString(Prop(0), CultureInfo.InvariantCulture) ?? "";
                    var type = Convert.ToString(Prop(4), CultureInfo.InvariantCulture) ?? "";
                    var user = Convert.ToString(Prop(6), CultureInfo.InvariantCulture) ?? "";
                    var leaf = proc.Split('\\').LastOrDefault() ?? proc;
                    return (RestartWord.IsMatch(type) ? "req_restart" : "req_shutdown", (leaf + " (" + user + ")").Trim());
                case "Microsoft-Windows-Winlogon|7001":
                    return ("logon", Account(Prop(1)));
                case "Microsoft-Windows-Winlogon|7002":
                    return ("logoff", Account(Prop(1)));
                default:
                    return (null, null);
            }
        }

        private static string Account(object sidValue)
        {
            try
            {
                var sid = sidValue as SecurityIdentifier ?? new SecurityIdentifier(Convert.ToString(sidValue, CultureInfo.InvariantCulture));
                return sid.Translate(typeof(NTAccount)).Value;
            }
            catch
            {
                return Convert.ToString(sidValue, CultureInfo.InvariantCulture) ?? "";
            }
        }

        private static int ToInt(object o) { try { return o == null ? -1 : Convert.ToInt32(o, CultureInfo.InvariantCulture); } catch { return -1; } }
        private static long ToLong(object o) { try { return o == null ? 0 : Convert.ToInt64(o, CultureInfo.InvariantCulture); } catch { return 0; } }
    }
}
