using System;
using System.Collections.Generic;
using System.Configuration;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// The removal list (Admin → Subscribers → Removal list) and the emails that go with removing people.
    ///
    ///   • Every alert sign-up that is removed gets a short record here: email, ZIP, whether it was confirmed, when it
    ///     signed up, why and by whom it was removed, and whether the "you've been removed" email went out.
    ///     Removed by an admin, by the Unsubscribe link in an email, or in the phone app.
    ///     No IP address or map location is kept. Records are deleted after 12 months (DataRetention.cs), and right away
    ///     when the person signs up again.
    ///   • Pending (never confirmed) sign-ups that an admin removes can be sent a short email saying so, with a button to
    ///     sign up again.
    ///   • PolicyMailJob: emails all subscribers about a privacy policy update, in the background (one every 2 seconds).
    /// </summary>
    public static class SubscriberRemovals
    {
        private static volatile bool _ready;
        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        public const string ReasonAdmin = "Removed by admin";
        public const string ReasonUnconfirmed = "Email not confirmed";
        public const string ReasonUnsubLink = "Unsubscribed (email link)";
        public const string ReasonUnsubOneClick = "Unsubscribed (mail app button)";
        public const string ReasonApp = "Unsubscribed in the app";

        public static void EnsureTable(MySqlConnection c)
        {
            if (_ready) return;
            using (var cmd = new MySqlCommand(@"CREATE TABLE IF NOT EXISTS subscriber_removals (
                    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                    email VARCHAR(190) NOT NULL,
                    zipcode VARCHAR(20) NULL,
                    was_confirmed TINYINT NOT NULL DEFAULT 0,
                    subscribed_at DATETIME NULL,
                    reason VARCHAR(60) NOT NULL,
                    removed_by VARCHAR(100) NULL,
                    removed_at DATETIME NOT NULL,
                    notice VARCHAR(10) NULL,
                    KEY ix_subscriber_removals_email (email),
                    KEY ix_subscriber_removals_at (removed_at)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4", c))
                cmd.ExecuteNonQuery();
            _ready = true;
        }

        /// <summary>
        /// Records a removal. Call BEFORE deleting the users_subscribe row (it copies ZIP / status / sign-up date from it).
        /// notice: "sent", "failed" or null (no email). Never throws.
        /// </summary>
        public static void Record(MySqlConnection c, string email, string reason, string by, string notice = null)
        {
            try
            {
                EnsureTable(c);
                using (var cmd = new MySqlCommand(@"INSERT INTO subscriber_removals (email, zipcode, was_confirmed, subscribed_at, reason, removed_by, removed_at, notice)
                        SELECT @e, s.zipcode, IFNULL(s.confirm_email, 0), s.date_subscribe, @r, @by, UTC_TIMESTAMP(), @n
                        FROM users_subscribe s WHERE s.email_address = @e LIMIT 1", c))
                {
                    cmd.Parameters.AddWithValue("@e", (email ?? "").Trim());
                    cmd.Parameters.AddWithValue("@r", reason);
                    cmd.Parameters.AddWithValue("@by", by ?? "");
                    cmd.Parameters.AddWithValue("@n", (object)notice ?? DBNull.Value);
                    cmd.ExecuteNonQuery(); // nothing is recorded when there was no sign-up to remove
                }
            }
            catch (Exception ex) { AdminAuth.Log("Removal list: couldn't record " + email + ": " + ex.Message); }
        }

        /// <summary>Signed up again: they're no longer on the removal list.</summary>
        public static void Forget(MySqlConnection c, string email)
        {
            try
            {
                EnsureTable(c);
                using (var cmd = new MySqlCommand("DELETE FROM subscriber_removals WHERE email = @e", c))
                {
                    cmd.Parameters.AddWithValue("@e", (email ?? "").Trim());
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex) { AdminAuth.Log("Removal list: couldn't clear " + email + ": " + ex.Message); }
        }

        // ------------------------------------------------------------------ "you've been removed" email
        /// <summary>For pending sign-ups an admin removes: tells them why and how to sign up again.</summary>
        public static bool SendRemovedNotice(string email, out string error)
        {
            const string p = "margin:0 0 14px;font:15px/1.55 Arial,Helvetica,sans-serif;color:#474d55;";
            string inner =
                "<p style=\"" + p + "\">Hi,</p>" +
                "<p style=\"" + p + "\">We've removed <b>" + HttpUtility.HtmlEncode(email) + "</b> from WildFireCheck wildfire alerts because the email address was never confirmed. " +
                "We only send alerts to addresses that have been confirmed, so we know they reach the right person.</p>" +
                "<p style=\"" + p + "\">You won't get any more emails from us about this sign-up.</p>" +
                "<p style=\"" + p + "\"><b>Still want wildfire alerts?</b> You can sign up again any time. It takes a minute: enter your email, ZIP code and alert radius, then confirm your email address.</p>" +
                "<p style=\"margin:22px 0;text-align:center;\"><a href=\"https://www.wildfirecheck.com/#subscribe\" style=\"display:inline-block;background:#ee5a2b;color:#ffffff;font:bold 15px/1 Arial,Helvetica,sans-serif;text-decoration:none;padding:15px 30px;border-radius:999px;\">Sign up again</a></p>" +
                "<p style=\"margin:0;font:13px/1.5 Arial,Helvetica,sans-serif;color:#7a8089;\">If you didn't sign up for WildFireCheck, someone may have entered your address by mistake. No action is needed.</p>";
            string text = "We've removed " + email + " from WildFireCheck wildfire alerts because the email address was never confirmed.\n\n" +
                          "You won't get any more emails from us about this sign-up.\n\n" +
                          "Still want wildfire alerts? You can sign up again any time: https://www.wildfirecheck.com/#subscribe\n\n" +
                          "If you didn't sign up for WildFireCheck, no action is needed.";
            return EmailTracker.SendTracked(email, "removed", "Your WildFireCheck alert sign-up was removed",
                SiteMailer.Wrap("Your alert sign-up was removed", inner, "We removed your sign-up because the email address was never confirmed."),
                text, out error);
        }

        // ------------------------------------------------------------------ admin lists
        public static List<Dictionary<string, object>> List(MySqlConnection c)
        {
            EnsureTable(c);
            var rows = new List<Dictionary<string, object>>();
            using (var cmd = new MySqlCommand(@"SELECT id, email, zipcode, was_confirmed, subscribed_at, reason, removed_by, removed_at, notice
                                               FROM subscriber_removals ORDER BY removed_at DESC LIMIT 5000", c))
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                {
                    var d = new Dictionary<string, object>();
                    for (int i = 0; i < r.FieldCount; i++) d[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                    rows.Add(d);
                }
            return rows;
        }
    }

    // ====================================================================== privacy policy update email
    /// <summary>
    /// Admin → Subscribers → "Email policy update": sends one email to every subscriber, in the background,
    /// one every 2 seconds (so the mail server isn't flagged). Skips people who unsubscribed from emails.
    /// The date and count of the last send are kept in site_settings ("Policy:LastSent") and shown on the button.
    /// </summary>
    public static class PolicyMailJob
    {
        public const string LastSentKey = "Policy:LastSent";
        private static readonly object _lock = new object();
        private static int _total, _sent, _failed;
        private static bool _running;
        private static DateTime _finishedUtc = DateTime.MinValue;
        private static string _by = "", _lastError = "";

        public static bool Running { get { lock (_lock) return _running; } }

        public static object Status()
        {
            lock (_lock)
                return new
                {
                    running = _running, total = _total, sent = _sent, failed = _failed, by = _by, lastError = _lastError,
                    finishedAgoSec = _finishedUtc == DateTime.MinValue ? -1 : (int)(DateTime.UtcNow - _finishedUtc).TotalSeconds,
                    lastSent = SiteSettings.Get(LastSentKey)
                };
        }

        public const string DefaultSubject = "We've updated the WildFireCheck Privacy Policy";
        public const string DefaultMessage =
            "Hi,\n\n" +
            "We've updated our Privacy Policy, effective November 19, 2026. The main changes:\n\n" +
            "• Sign-ups that are never confirmed are removed. We send up to three reminders first, and a short email when a sign-up is removed. You can sign up again any time.\n" +
            "• Every alert email now has an Unsubscribe link, so you can stop emails with one click.\n" +
            "• When a sign-up is removed, we keep a short record (email address, ZIP code, date and reason) for 12 months, then delete it.\n\n" +
            "Nothing else has changed: we never sell your information, and your location is never shared.\n\n" +
            "Thank you for using WildFireCheck.";

        /// <summary>Who gets it: confirmed subscribers (and pending ones if asked) who haven't turned emails off or unsubscribed.</summary>
        public static List<string> Recipients(MySqlConnection c, bool includePending)
        {
            Unsubscribe.EnsureTable(c);
            bool emailCol = MobileApi.EnsureSubscribeColumns(c);
            var list = new List<string>();
            string sql = @"SELECT DISTINCT s.email_address FROM users_subscribe s
                           WHERE s.email_address IS NOT NULL AND s.email_address <> ''" +
                         (includePending ? "" : " AND s.confirm_email = 1") +
                         (emailCol ? " AND (s.email_alerts IS NULL OR s.email_alerts = 1)" : "") +
                         " AND NOT EXISTS (SELECT 1 FROM email_unsubscribes x WHERE x.email = LOWER(TRIM(s.email_address)))";
            using (var cmd = new MySqlCommand(sql, c))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) list.Add(r.GetString(0).Trim());
            return list;
        }

        public static void Start(List<string> emails, string subject, string message, string by)
        {
            lock (_lock)
            {
                if (_running) return;
                _running = true; _total = emails.Count; _sent = 0; _failed = 0; _by = by; _lastError = "";
                _finishedUtc = DateTime.MinValue;
            }
            System.Web.Hosting.HostingEnvironment.QueueBackgroundWorkItem(async ct =>
            {
                try
                {
                    foreach (var to in emails)
                    {
                        if (ct.IsCancellationRequested) break;
                        string err;
                        bool ok = SendOne(to, subject, message, out err);
                        lock (_lock) { if (ok) _sent++; else { _failed++; _lastError = err; } }
                        await Task.Delay(2000, ct).ContinueWith(_ => { });
                    }
                }
                catch (Exception ex) { lock (_lock) _lastError = ex.Message; AdminAuth.Log("Policy email batch error: " + ex.Message); }
                finally
                {
                    int sent, failed, total;
                    lock (_lock) { _running = false; _finishedUtc = DateTime.UtcNow; sent = _sent; failed = _failed; total = _total; }
                    try
                    {
                        SiteSettings.Save(new Dictionary<string, string> { { LastSentKey, DateTime.UtcNow.ToString("o") + "|" + sent + "|" + by } }, by);
                    }
                    catch { }
                    AdminAuth.Log("Privacy policy email by " + by + ": " + sent + " sent, " + failed + " failed of " + total);
                }
            });
        }

        public static bool SendOne(string to, string subject, string message, out string error)
        {
            // The message is plain text from the admin: escape it, blank lines = paragraphs, "• " lines = a list
            var html = new StringBuilder();
            const string p = "margin:0 0 14px;font:15px/1.55 Arial,Helvetica,sans-serif;color:#474d55;";
            foreach (var block in (message ?? "").Replace("\r", "").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                var lines = block.Trim('\n').Split('\n');
                bool list = Array.TrueForAll(lines, l => l.TrimStart().StartsWith("•") || l.TrimStart().StartsWith("- "));
                if (list)
                {
                    html.Append("<ul style=\"margin:0 0 14px;padding-left:20px;font:15px/1.55 Arial,Helvetica,sans-serif;color:#474d55;\">");
                    foreach (var l in lines) html.Append("<li style=\"margin:0 0 6px;\">").Append(HttpUtility.HtmlEncode(l.TrimStart().TrimStart('•', '-').Trim())).Append("</li>");
                    html.Append("</ul>");
                }
                else html.Append("<p style=\"").Append(p).Append("\">").Append(HttpUtility.HtmlEncode(block.Trim('\n')).Replace("\n", "<br>")).Append("</p>");
            }
            html.Append("<p style=\"margin:22px 0;text-align:center;\"><a href=\"https://www.wildfirecheck.com/privacy-policy.html\" style=\"display:inline-block;background:#ee5a2b;color:#ffffff;font:bold 15px/1 Arial,Helvetica,sans-serif;text-decoration:none;padding:15px 30px;border-radius:999px;\">Read the privacy policy</a></p>");
            string text = (message ?? "").Trim() + "\n\nRead the privacy policy: https://www.wildfirecheck.com/privacy-policy.html\n\n" + Unsubscribe.FooterText(to);
            string token;
            return EmailTracker.SendTracked(to, "policy", subject, SiteMailer.Wrap("Privacy policy update", html.ToString(), subject, to), text,
                                            out error, out token, null, "WildFireCheck", Unsubscribe.Link(to));
        }
    }
}
