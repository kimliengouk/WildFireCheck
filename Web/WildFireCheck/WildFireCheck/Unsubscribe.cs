using System;
using System.Configuration;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// "Unsubscribe" links in alert and message emails.
    ///
    /// Link: https://www.wildfirecheck.com/Unsubscribe?e=person@example.com&amp;t=SIGNATURE
    /// The signature (HMAC of the email address with a secret kept in site_settings) means a link only works for the
    /// address it was sent to, so nobody can unsubscribe someone else by editing the link.
    ///
    /// Opening the link shows the Unsubscribe page with a button (email security scanners open links automatically,
    /// so nothing changes until the person clicks). Gmail / Yahoo / Apple Mail's own "Unsubscribe" button uses the
    /// List-Unsubscribe-Post header (RFC 8058) and posts to the same link, which unsubscribes right away.
    ///
    /// What unsubscribing does:
    ///   • "emails" — stop emails only; phone-app alerts keep working (users_subscribe.email_alerts = 0). Offered to app users.
    ///   • "all"    — remove the alert sign-up completely (same as Admin → Delete), plus pending alerts and email history.
    /// Either way the address is recorded in email_unsubscribes, so admin messages aren't emailed to it either.
    /// Signing up again removes that record.
    /// </summary>
    public static class Unsubscribe
    {
        private const string SecretKey = "Unsub:Secret";
        private static volatile bool _tableReady;
        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        // ------------------------------------------------------------------ links
        public static string Link(string email)
        {
            email = Norm(email);
            if (email.Length == 0) return "https://www.wildfirecheck.com/Unsubscribe";
            return "https://www.wildfirecheck.com/Unsubscribe?e=" + HttpUtility.UrlEncode(email) + "&t=" + Token(email);
        }

        public static string Token(string email)
        {
            using (var h = new HMACSHA256(Encoding.UTF8.GetBytes(Secret())))
            {
                byte[] mac = h.ComputeHash(Encoding.UTF8.GetBytes("unsubscribe:" + Norm(email)));
                return Convert.ToBase64String(mac, 0, 18).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            }
        }

        public static bool IsValid(string email, string token)
        {
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(token)) return false;
            string expected = Token(email);
            token = token.Trim();
            if (token.Length != expected.Length) return false;
            int diff = 0;
            for (int i = 0; i < expected.Length; i++) diff |= expected[i] ^ token[i]; // constant time
            return diff == 0;
        }

        public static string Norm(string email) => (email ?? "").Trim().ToLowerInvariant();

        private static string _secret;
        private static string Secret()
        {
            if (_secret != null) return _secret;
            string s = SiteSettings.Get(SecretKey);
            if (string.IsNullOrEmpty(s))
            {
                // First use: create a random secret and keep it (links in emails already sent must keep working)
                var b = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
                s = Convert.ToBase64String(b);
                SiteSettings.Save(new System.Collections.Generic.Dictionary<string, string> { { SecretKey, s } }, "system");
                string again = SiteSettings.Get(SecretKey);
                if (!string.IsNullOrEmpty(again)) s = again;
            }
            _secret = s;
            return s;
        }

        // ------------------------------------------------------------------ what the person has
        public class State
        {
            public bool Subscribed;      // has an alert sign-up
            public bool EmailsOn = true; // email_alerts (app users can turn emails off and keep push)
            public bool UsesApp;         // signed in to the phone app on at least one phone
            public bool Suppressed;      // already unsubscribed from emails
        }

        public static State Lookup(string email)
        {
            email = Norm(email);
            var st = new State();
            using (var c = new MySqlConnection(ConnStr))
            {
                c.Open();
                bool emailCol = MobileApi.EnsureSubscribeColumns(c);
                using (var cmd = new MySqlCommand("SELECT " + (emailCol ? "email_alerts" : "1") + " FROM users_subscribe WHERE email_address = @e LIMIT 1", c))
                {
                    cmd.Parameters.AddWithValue("@e", email);
                    object v = cmd.ExecuteScalar();
                    st.Subscribed = v != null;
                    if (v != null && v != DBNull.Value) st.EmailsOn = Convert.ToInt32(v) != 0;
                }
                try
                {
                    using (var cmd = new MySqlCommand(@"SELECT COUNT(*) FROM chat_users u JOIN app_devices d ON d.user_id = u.id WHERE u.email = @e", c))
                    {
                        cmd.Parameters.AddWithValue("@e", email);
                        st.UsesApp = Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                    }
                }
                catch (MySqlException) { /* chat tables not created yet */ }
                st.Suppressed = IsSuppressed(c, email);
            }
            return st;
        }

        /// <summary>mode "emails" = stop emails, keep phone alerts; "all" = remove the sign-up. Returns the message to show.</summary>
        public static string Apply(string email, string mode, string how)
        {
            email = Norm(email);
            using (var c = new MySqlConnection(ConnStr))
            {
                c.Open();
                EnsureTable(c);
                if (mode == "emails" && MobileApi.EnsureSubscribeColumns(c))
                {
                    Exec(c, "UPDATE users_subscribe SET email_alerts = 0 WHERE email_address = @e", email);
                }
                else
                {
                    mode = "all";
                    SubscriberRemovals.Record(c, email, how == "one-click" ? SubscriberRemovals.ReasonUnsubOneClick : SubscriberRemovals.ReasonUnsubLink, "self");
                    Exec(c, "DELETE FROM users_subscribe WHERE email_address = @e", email);
                    Exec(c, "DELETE FROM wildfire_user_distance WHERE email_address = @e AND sent = 0", email);
                    try { Exec(c, "DELETE FROM email_log WHERE email = @e", email); }
                    catch (MySqlException ex) when (ex.Number == 1146) { }
                }
                using (var cmd = new MySqlCommand(@"INSERT INTO email_unsubscribes (email, mode, how, unsubscribed_at) VALUES (@e, @m, @h, UTC_TIMESTAMP())
                                                   ON DUPLICATE KEY UPDATE mode = VALUES(mode), how = VALUES(how), unsubscribed_at = VALUES(unsubscribed_at)", c))
                {
                    cmd.Parameters.AddWithValue("@e", email);
                    cmd.Parameters.AddWithValue("@m", mode);
                    cmd.Parameters.AddWithValue("@h", how ?? "page");
                    cmd.ExecuteNonQuery();
                }
            }
            AdminAuth.Log("Unsubscribed (" + mode + ", " + how + "): " + email);
            return mode == "emails"
                ? "You won't get any more emails from WildFireCheck. Fire alerts still appear in the WildFireCheck app on your phone."
                : "You've been unsubscribed. You won't get any more wildfire alerts or emails from WildFireCheck.";
        }

        /// <summary>Called when the person signs up again or turns email alerts back on.</summary>
        public static void Clear(MySqlConnection c, string email)
        {
            try
            {
                EnsureTable(c);
                Exec(c, "DELETE FROM email_unsubscribes WHERE email = @e", Norm(email));
            }
            catch (Exception ex) { AdminAuth.Log("email_unsubscribes clear: " + ex.Message); }
            SubscriberRemovals.Forget(c, email); // signed up again: off the removal list
        }

        public static bool IsSuppressed(string email)
        {
            try { using (var c = new MySqlConnection(ConnStr)) { c.Open(); return IsSuppressed(c, Norm(email)); } }
            catch { return false; }
        }

        private static bool IsSuppressed(MySqlConnection c, string email)
        {
            try
            {
                EnsureTable(c);
                using (var cmd = new MySqlCommand("SELECT COUNT(*) FROM email_unsubscribes WHERE email = @e", c))
                {
                    cmd.Parameters.AddWithValue("@e", email);
                    return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }
            }
            catch { return false; }
        }

        public static void EnsureTable(MySqlConnection c)
        {
            if (_tableReady) return;
            using (var cmd = new MySqlCommand(@"CREATE TABLE IF NOT EXISTS email_unsubscribes (
                    email VARCHAR(190) NOT NULL PRIMARY KEY,
                    mode VARCHAR(10) NOT NULL,
                    how VARCHAR(20) NULL,
                    unsubscribed_at DATETIME NOT NULL
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4", c))
                cmd.ExecuteNonQuery();
            _tableReady = true;
        }

        private static void Exec(MySqlConnection c, string sql, string email)
        {
            using (var cmd = new MySqlCommand(sql, c))
            {
                cmd.Parameters.AddWithValue("@e", email);
                cmd.ExecuteNonQuery();
            }
        }

        // ------------------------------------------------------------------ email footer
        /// <summary>The footer line for HTML emails.</summary>
        public static string FooterHtml(string email, string what = "these emails")
        {
            return "Don't want " + HttpUtility.HtmlEncode(what) + "? <a href=\"" + HttpUtility.HtmlAttributeEncode(Link(email)) +
                   "\" style=\"color:#d4461a;\">Unsubscribe</a>.";
        }

        public static string FooterText(string email) => "Unsubscribe: " + Link(email);
    }
}
