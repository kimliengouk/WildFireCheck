using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Subscribers tab → Rules. One rule for sign-ups that never confirm their email address:
    ///  1. Pending sign-ups that have had N reminders (default 3), and a grace period after the last one (default 7 days),
    ///     move to the "Unconfirmed" category (users_subscribe.unconfirmed_at). They get no more reminders.
    ///  2. Unconfirmed sign-ups are deleted after M months (default 12; 0 = never). Each one is added to the removal list
    ///     (SubscriberRemovals) and, if switched on, emailed once that it was removed (privacy-policy.html promises this).
    /// Someone who confirms or signs up again (a new verification code) leaves the category automatically, with a fresh
    /// reminder count. Runs once a day from DataRetention, and on demand from the admin ("Run now").
    /// Settings live in site_settings (Admin), so no Web.config change is needed.
    /// </summary>
    public static class SubscriberRules
    {
        public const string KeyEnabled = "Rule:Unconfirmed:Enabled";
        public const string KeyReminders = "Rule:Unconfirmed:Reminders";
        public const string KeyGraceDays = "Rule:Unconfirmed:GraceDays";
        public const string KeyDeleteMonths = "Rule:Unconfirmed:DeleteMonths";
        public const string KeyNotify = "Rule:Unconfirmed:Notify";
        public const string KeyLastRun = "Rule:Unconfirmed:LastRun";

        public const string ReasonRule = "Email not confirmed (deleted by rule)";
        private const int DeleteBatchMax = 500;

        public class Config
        {
            public bool Enabled = true;
            public int Reminders = 3;
            public int GraceDays = 7;
            public int DeleteMonths = 12;
            public bool Notify = true;
        }

        public class Result
        {
            public int Reset, Moved, Deleted, Notified, NoticeFailed;
            public string Error;
            public override string ToString()
            {
                if (Error != null) return "Failed: " + Error;
                return Moved + " moved to Unconfirmed, " + Deleted + " deleted" +
                       (Deleted > 0 ? " (" + Notified + " emailed" + (NoticeFailed > 0 ? ", " + NoticeFailed + " email(s) failed" : "") + ")" : "") +
                       (Reset > 0 ? ", " + Reset + " back to normal (confirmed or signed up again)" : "");
            }
        }

        private static readonly object RunLock = new object();
        private static volatile bool _colsReady;

        // ------------------------------------------------------------------ settings
        public static Config Load()
        {
            var c = new Config();
            c.Enabled = !"false".Equals(SiteSettings.Get(KeyEnabled), StringComparison.OrdinalIgnoreCase);
            c.Reminders = Int(SiteSettings.Get(KeyReminders), 3, 1, 10);
            c.GraceDays = Int(SiteSettings.Get(KeyGraceDays), 7, 0, 90);
            c.DeleteMonths = Int(SiteSettings.Get(KeyDeleteMonths), 12, 0, 60);
            c.Notify = !"false".Equals(SiteSettings.Get(KeyNotify), StringComparison.OrdinalIgnoreCase);
            return c;
        }

        public static void Save(Config c, string by)
        {
            SiteSettings.Save(new Dictionary<string, string>
            {
                { KeyEnabled, c.Enabled ? "true" : "false" },
                { KeyReminders, Int(c.Reminders.ToString(CultureInfo.InvariantCulture), 3, 1, 10).ToString(CultureInfo.InvariantCulture) },
                { KeyGraceDays, Int(c.GraceDays.ToString(CultureInfo.InvariantCulture), 7, 0, 90).ToString(CultureInfo.InvariantCulture) },
                { KeyDeleteMonths, Int(c.DeleteMonths.ToString(CultureInfo.InvariantCulture), 12, 0, 60).ToString(CultureInfo.InvariantCulture) },
                { KeyNotify, c.Notify ? "true" : "false" }
            }, by);
        }

        public static int Int(string s, int fallback, int min, int max)
        {
            int v;
            if (!int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return fallback;
            return Math.Max(min, Math.Min(max, v));
        }

        // ------------------------------------------------------------------ table
        /// <summary>Adds unconfirmed_at / unconfirmed_code to users_subscribe once (needs ALTER permission).</summary>
        public static bool EnsureColumns(MySqlConnection c)
        {
            if (_colsReady) return true;
            if (!AdminApi.EnsureReminderColumns(c)) return false;
            try
            {
                using (var check = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                                                      WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users_subscribe' AND COLUMN_NAME = 'unconfirmed_at'", c))
                {
                    if (Convert.ToInt32(check.ExecuteScalar()) == 0)
                        using (var alter = new MySqlCommand("ALTER TABLE users_subscribe ADD COLUMN unconfirmed_at DATETIME NULL, ADD COLUMN unconfirmed_code VARCHAR(100) NULL", c))
                            alter.ExecuteNonQuery();
                }
                _colsReady = true;
            }
            catch (MySqlException ex) when (ex.Number == 1060) { _colsReady = true; } // added by another request
            catch (Exception ex) { AdminAuth.Log("Subscriber rule columns: " + ex.Message); }
            return _colsReady;
        }

        private const string Pending = "(confirm_email IS NULL OR confirm_email = 0)";
        // Still the same sign-up that was moved (signing up again issues a new verification code)
        private const string StillUnconfirmed = Pending + " AND unconfirmed_at IS NOT NULL AND verify_email <=> unconfirmed_code";

        /// <summary>Confirmed or signed up again since being moved: back to Verified / Pending with a fresh reminder count.</summary>
        public static int ResetReturning(MySqlConnection c)
        {
            if (!EnsureColumns(c)) return 0;
            using (var cmd = new MySqlCommand(@"UPDATE users_subscribe SET unconfirmed_at = NULL, unconfirmed_code = NULL, reminder_count = 0, reminder_sent_at = NULL
                                                WHERE unconfirmed_at IS NOT NULL AND NOT (" + StillUnconfirmed + ")", c))
                return cmd.ExecuteNonQuery();
        }

        /// <summary>What the rule would do right now (nothing is changed).</summary>
        public static Dictionary<string, object> Preview(MySqlConnection c, Config cfg)
        {
            var o = new Dictionary<string, object>();
            if (!EnsureColumns(c)) { o["error"] = "Couldn't prepare the subscribers table (see App_Data/admin_log.txt)."; return o; }
            o["unconfirmed"] = Count(c, "SELECT COUNT(*) FROM users_subscribe WHERE " + StillUnconfirmed, cfg);
            o["toMove"] = Count(c, "SELECT COUNT(*) FROM users_subscribe WHERE " + MoveWhere, cfg);
            o["toDelete"] = cfg.DeleteMonths > 0 ? Count(c, "SELECT COUNT(*) FROM users_subscribe WHERE " + DeleteWhere, cfg) : 0;
            return o;
        }

        private const string MoveWhere = Pending + @" AND unconfirmed_at IS NULL AND reminder_count >= @n
                                         AND reminder_sent_at IS NOT NULL AND reminder_sent_at <= DATE_SUB(UTC_TIMESTAMP(), INTERVAL @g DAY)";
        private const string DeleteWhere = StillUnconfirmed + " AND unconfirmed_at <= DATE_SUB(UTC_TIMESTAMP(), INTERVAL @m MONTH)";

        private static int Count(MySqlConnection c, string sql, Config cfg)
        {
            using (var cmd = new MySqlCommand(sql, c))
            {
                AddParams(cmd, cfg);
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        private static void AddParams(MySqlCommand cmd, Config cfg)
        {
            cmd.Parameters.AddWithValue("@n", cfg.Reminders);
            cmd.Parameters.AddWithValue("@g", cfg.GraceDays);
            cmd.Parameters.AddWithValue("@m", Math.Max(1, cfg.DeleteMonths));
        }

        /// <summary>Step 1 only (no deleting): used by the reminder schedule before it sends. Returns how many moved.</summary>
        public static int MoveDue(MySqlConnection c, Config cfg)
        {
            if (!EnsureColumns(c)) return 0;
            ResetReturning(c);
            using (var cmd = new MySqlCommand("UPDATE users_subscribe SET unconfirmed_at = UTC_TIMESTAMP(), unconfirmed_code = verify_email WHERE " + MoveWhere, c))
            {
                AddParams(cmd, cfg);
                return cmd.ExecuteNonQuery();
            }
        }

        // ------------------------------------------------------------------ manual (Subscribers tab checkboxes)
        /// <summary>
        /// Admin moves pending sign-ups to Unconfirmed (the delete countdown starts now), or back to Pending
        /// (fresh reminder count, so the daily rule doesn't move them straight back). Verified subscribers are never touched.
        /// </summary>
        public static int MoveManual(MySqlConnection c, IList<string> emails, bool toUnconfirmed)
        {
            if (emails == null || emails.Count == 0 || !EnsureColumns(c)) return 0;
            var names = new List<string>();
            using (var cmd = new MySqlCommand { Connection = c })
            {
                for (int i = 0; i < emails.Count; i++)
                {
                    names.Add("@e" + i);
                    cmd.Parameters.AddWithValue("@e" + i, emails[i]);
                }
                cmd.CommandText = toUnconfirmed
                    ? "UPDATE users_subscribe SET unconfirmed_at = UTC_TIMESTAMP(), unconfirmed_code = verify_email WHERE " + Pending +
                      " AND NOT (unconfirmed_at IS NOT NULL AND verify_email <=> unconfirmed_code) AND email_address IN (" + string.Join(",", names) + ")"
                    : "UPDATE users_subscribe SET unconfirmed_at = NULL, unconfirmed_code = NULL, reminder_count = 0, reminder_sent_at = NULL WHERE " + Pending +
                      " AND unconfirmed_at IS NOT NULL AND email_address IN (" + string.Join(",", names) + ")";
                return cmd.ExecuteNonQuery();
            }
        }

        // ------------------------------------------------------------------ run
        /// <summary>Daily, from DataRetention (only when the rule is switched on).</summary>
        public static void RunScheduled(MySqlConnection c)
        {
            var cfg = Load();
            if (!cfg.Enabled) return;
            var r = Run(c, cfg, "daily rule");
            if (r.Error != null || r.Moved + r.Deleted + r.Reset > 0) AdminAuth.Log("Subscriber rule (daily): " + r);
        }

        public static Result Run(MySqlConnection c, Config cfg, string by)
        {
            var r = new Result();
            if (!Monitor.TryEnter(RunLock)) { r.Error = "The rule is already running."; return r; }
            try
            {
                if (!EnsureColumns(c)) { r.Error = "Couldn't prepare the subscribers table (see App_Data/admin_log.txt)."; return r; }
                r.Reset = ResetReturning(c);

                // 1. Pending → Unconfirmed
                using (var cmd = new MySqlCommand("UPDATE users_subscribe SET unconfirmed_at = UTC_TIMESTAMP(), unconfirmed_code = verify_email WHERE " + MoveWhere, c))
                {
                    AddParams(cmd, cfg);
                    r.Moved = cmd.ExecuteNonQuery();
                }

                // 2. Unconfirmed for M months → removal list, optional notice, delete
                if (cfg.DeleteMonths > 0)
                {
                    var emails = new List<string>();
                    using (var cmd = new MySqlCommand("SELECT email_address FROM users_subscribe WHERE " + DeleteWhere + " ORDER BY unconfirmed_at LIMIT " + DeleteBatchMax, c))
                    {
                        AddParams(cmd, cfg);
                        using (var rd = cmd.ExecuteReader())
                            while (rd.Read()) emails.Add(Convert.ToString(rd["email_address"]));
                    }
                    foreach (var email in emails)
                    {
                        string notice = null;
                        if (cfg.Notify)
                        {
                            string err;
                            bool sent = SubscriberRemovals.SendRemovedNotice(email, out err);
                            notice = sent ? "sent" : "failed";
                            if (sent) r.Notified++; else r.NoticeFailed++;
                            Thread.Sleep(2000); // gentle on the mail server
                        }
                        SubscriberRemovals.Record(c, email, ReasonRule, by, notice);
                        r.Deleted += Exec(c, "DELETE FROM users_subscribe WHERE email_address = @e AND " + Pending, email);
                        Exec(c, "DELETE FROM wildfire_user_distance WHERE email_address = @e AND sent = 0", email);
                        try { Exec(c, "DELETE FROM email_log WHERE email = @e", email.Trim().ToLowerInvariant()); }
                        catch (MySqlException ex) when (ex.Number == 1146) { /* table not created yet */ }
                    }
                }
            }
            catch (Exception ex) { r.Error = ex.Message; }
            finally { Monitor.Exit(RunLock); }

            try
            {
                SiteSettings.Save(new Dictionary<string, string>
                {
                    { KeyLastRun, DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z|" + by + "|" + r }
                }, by);
            }
            catch { }
            return r;
        }

        private static int Exec(MySqlConnection c, string sql, string email)
        {
            using (var cmd = new MySqlCommand(sql, c))
            {
                cmd.Parameters.AddWithValue("@e", email);
                return cmd.ExecuteNonQuery();
            }
        }
    }
}
