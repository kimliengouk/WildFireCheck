using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Linq;
using System.Threading;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using Timer = System.Threading.Timer;

namespace WildFireCheck
{
    /// <summary>
    /// Admin → Schedule: sends verification reminders to pending sign-ups automatically.
    ///
    /// When: every N days at a set time ("interval", e.g. every 3 days at 9:00 AM from a start date), or on chosen dates
    /// ("dates"). Times are Pacific time. A timer checks every 5 minutes; a run that was due while the site was asleep still
    /// happens within 12 hours, never twice for the same time slot (the last slot is stored in site_settings).
    ///
    /// Each run:
    ///  1. moves pending sign-ups that already had the maximum number of reminders, and still haven't confirmed a set
    ///     number of days after the last one, to Unconfirmed (SubscriberRules.MoveDue; no deleting here),
    ///  2. sends the next reminder to everyone pending who is below the maximum (ReminderJob, one email every 3 seconds).
    /// "Maximum reminders" and "days after the last one" are the same settings as Subscribers → Rules.
    /// Results are kept as a short history (last 30 runs) in site_settings.
    /// </summary>
    public static class ReminderSchedule
    {
        public const string KeyEnabled = "Schedule:Enabled";
        public const string KeyMode = "Schedule:Mode";          // interval | dates
        public const string KeyEveryDays = "Schedule:EveryDays";
        public const string KeyTime = "Schedule:Time";          // HH:mm, Pacific
        public const string KeyStart = "Schedule:Start";        // yyyy-MM-dd, first day of the interval schedule
        public const string KeyDates = "Schedule:Dates";        // yyyy-MM-dd,yyyy-MM-dd,…
        public const string KeyLastSlot = "Schedule:LastSlot";  // yyyy-MM-dd HH:mm (Pacific) of the last scheduled run
        public const string KeyHistory = "Schedule:History";    // JSON, newest first

        private const int HistoryMax = 30;
        private static readonly TimeSpan CatchUpWindow = TimeSpan.FromHours(12);

        public class Config
        {
            public bool Enabled;
            public string Mode = "interval";
            public int EveryDays = 3;
            public string Time = "09:00";
            public string Start;                          // yyyy-MM-dd
            public List<string> Dates = new List<string>(); // yyyy-MM-dd, sorted
        }

        public class RunInfo
        {
            public string At;        // UTC, yyyy-MM-dd HH:mm:ss
            public string Slot;      // Pacific slot, or "" for "Run now"
            public string By;
            public int Moved, Queued, Sent, Failed;
            public string Note;
        }

        private static Timer _timer;
        private static int _ticking;
        private static readonly object HistoryLock = new object();

        // ------------------------------------------------------------------ time zone (Pacific)
        private static readonly TimeZoneInfo Zone = FindZone();
        private static TimeZoneInfo FindZone()
        {
            foreach (var id in new[] { "Pacific Standard Time", "America/Los_Angeles" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
            }
            return TimeZoneInfo.Local;
        }
        public static DateTime NowLocal => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone);
        public static string ZoneName => Zone.IsDaylightSavingTime(NowLocal) ? "PDT" : "PST";

        // ------------------------------------------------------------------ settings
        public static Config Load()
        {
            var c = new Config
            {
                Enabled = "true".Equals(SiteSettings.Get(KeyEnabled), StringComparison.OrdinalIgnoreCase),
                Mode = "dates".Equals(SiteSettings.Get(KeyMode), StringComparison.OrdinalIgnoreCase) ? "dates" : "interval",
                EveryDays = SubscriberRules.Int(SiteSettings.Get(KeyEveryDays), 3, 1, 60),
                Time = CleanTime(SiteSettings.Get(KeyTime)) ?? "09:00",
                Start = CleanDate(SiteSettings.Get(KeyStart)) ?? NowLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Dates = ParseDates(SiteSettings.Get(KeyDates))
            };
            return c;
        }

        public static void Save(Config c, string by)
        {
            SiteSettings.Save(new Dictionary<string, string>
            {
                { KeyEnabled, c.Enabled ? "true" : "false" },
                { KeyMode, c.Mode == "dates" ? "dates" : "interval" },
                { KeyEveryDays, Math.Max(1, Math.Min(60, c.EveryDays)).ToString(CultureInfo.InvariantCulture) },
                { KeyTime, CleanTime(c.Time) ?? "09:00" },
                { KeyStart, CleanDate(c.Start) ?? NowLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                { KeyDates, string.Join(",", c.Dates ?? new List<string>()) }
            }, by);
        }

        public static string CleanTime(string s)
        {
            DateTime t;
            return DateTime.TryParseExact((s ?? "").Trim(), new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)
                ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : null;
        }

        public static string CleanDate(string s)
        {
            DateTime d;
            return DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
                ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        }

        public static List<string> ParseDates(string s)
        {
            return (s ?? "").Split(new[] { ',', ';', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(CleanDate).Where(d => d != null).Distinct().OrderBy(d => d, StringComparer.Ordinal).Take(200).ToList();
        }

        // ------------------------------------------------------------------ slots
        private static DateTime At(string date, string time)
        {
            return DateTime.ParseExact(date + " " + time, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>The latest slot at or before <paramref name="now"/> (Pacific), or null.</summary>
        public static DateTime? LatestSlot(Config c, DateTime now)
        {
            if (c.Mode == "dates")
            {
                DateTime? best = null;
                foreach (var d in c.Dates)
                {
                    var t = At(d, c.Time);
                    if (t <= now && (best == null || t > best)) best = t;
                }
                return best;
            }
            var anchor = At(c.Start, c.Time);
            if (now < anchor) return null;
            int k = (int)Math.Floor((now - anchor).TotalDays / c.EveryDays);
            return anchor.AddDays((double)k * c.EveryDays);
        }

        /// <summary>The next slot after <paramref name="now"/> (Pacific), or null.</summary>
        public static DateTime? NextSlot(Config c, DateTime now)
        {
            if (c.Mode == "dates")
            {
                foreach (var d in c.Dates)
                {
                    var t = At(d, c.Time);
                    if (t > now) return t;
                }
                return null;
            }
            var anchor = At(c.Start, c.Time);
            if (now < anchor) return anchor;
            var last = LatestSlot(c, now).Value;
            return last.AddDays(c.EveryDays);
        }

        private static string Slot(DateTime t) => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        /// <summary>Hours a person must wait between scheduled reminders: a little under the gap between runs.</summary>
        public static int GapHours(Config c) => c.Mode == "dates" ? 20 : Math.Max(20, c.EveryDays * 24 - 6);

        // ------------------------------------------------------------------ timer
        public static void Start()
        {
            if (_timer != null) return;
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5));
        }

        public static void Stop() { var t = _timer; _timer = null; if (t != null) t.Dispose(); }

        private static void Tick()
        {
            if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
            try
            {
                var c = Load();
                if (!c.Enabled) return;
                var now = NowLocal;
                var slot = LatestSlot(c, now);
                if (slot == null || now - slot.Value > CatchUpWindow) return;
                string key = Slot(slot.Value);
                if (string.Compare(SiteSettings.Get(KeyLastSlot) ?? "", key, StringComparison.Ordinal) >= 0) return; // already ran
                if (ReminderJob.Running) return; // a manual batch is still sending; try again in 5 minutes

                SiteSettings.Save(new Dictionary<string, string> { { KeyLastSlot, key } }, "schedule"); // claim the slot first
                RunNow("schedule", key, c);
            }
            catch (Exception ex) { AdminAuth.Log("Reminder schedule: " + ex.Message); }
            finally { Interlocked.Exchange(ref _ticking, 0); }
        }

        // ------------------------------------------------------------------ run
        /// <summary>Moves those past the maximum to Unconfirmed, then queues the next reminder for everyone else pending.</summary>
        public static RunInfo RunNow(string by, string slot, Config c = null)
        {
            c = c ?? Load();
            var info = new RunInfo { At = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), Slot = slot ?? "", By = by };
            if (ReminderJob.Running) { info.Note = "Skipped: reminders were already being sent."; AddHistory(info); return info; }

            var rule = SubscriberRules.Load();
            List<ReminderJob.Item> list;
            try
            {
                using (var conn = new MySqlConnection(ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString))
                {
                    conn.Open();
                    info.Moved = SubscriberRules.MoveDue(conn, rule);
                    list = ReminderJob.Pending(conn, rule.Reminders, GapHours(c), AdminApi.ReminderMaxAgeDays, AdminApi.ReminderBatchMax);
                }
            }
            catch (Exception ex)
            {
                info.Note = "Failed: " + ex.Message;
                AddHistory(info);
                AdminAuth.Log("Reminder schedule run: " + ex.Message);
                return info;
            }

            info.Queued = list.Count;
            if (list.Count == 0) info.Note = "Nobody due for a reminder.";
            AddHistory(info);
            AdminAuth.Log("Reminder schedule (" + by + (string.IsNullOrEmpty(slot) ? "" : ", " + slot) + "): " + info.Moved + " moved to Unconfirmed, " + list.Count + " reminders queued");
            if (list.Count > 0)
            {
                string at = info.At;
                ReminderJob.Start(list, by, (sent, failed) => UpdateHistory(at, sent, failed));
            }
            return info;
        }

        // ------------------------------------------------------------------ history
        public static List<RunInfo> History()
        {
            try { return JsonConvert.DeserializeObject<List<RunInfo>>(SiteSettings.Get(KeyHistory) ?? "") ?? new List<RunInfo>(); }
            catch { return new List<RunInfo>(); }
        }

        private static void AddHistory(RunInfo r)
        {
            lock (HistoryLock)
            {
                var h = History();
                h.Insert(0, r);
                if (h.Count > HistoryMax) h.RemoveRange(HistoryMax, h.Count - HistoryMax);
                SiteSettings.Save(new Dictionary<string, string> { { KeyHistory, JsonConvert.SerializeObject(h) } }, "schedule");
            }
        }

        private static void UpdateHistory(string at, int sent, int failed)
        {
            try
            {
                lock (HistoryLock)
                {
                    var h = History();
                    var r = h.FirstOrDefault(x => x.At == at);
                    if (r == null) return;
                    r.Sent = sent; r.Failed = failed;
                    SiteSettings.Save(new Dictionary<string, string> { { KeyHistory, JsonConvert.SerializeObject(h) } }, "schedule");
                }
            }
            catch (Exception ex) { AdminAuth.Log("Reminder schedule history: " + ex.Message); }
        }
    }
}
