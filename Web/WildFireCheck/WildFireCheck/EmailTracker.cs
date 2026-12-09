using System;
using System.Collections.Generic;
using System.Configuration;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Records every email sent to subscribers and whether it was opened or clicked (Admin → Subscribers).
    ///
    /// How it works:
    ///   • Each email gets a random token and a row in email_log (sent / failed + the mail server's error).
    ///   • "Opened": the HTML contains a tiny invisible image (EmailTrack.ashx?o=TOKEN). When the mail app shows images,
    ///     the image is requested and the email is marked opened. This is an ESTIMATE: some apps block images (no open
    ///     recorded) and Apple Mail Privacy Protection loads them automatically (opened even if not read).
    ///   • "Clicked": links to wildfirecheck.com go through EmailTrack.ashx?c=TOKEN&amp;u=… first, then straight on.
    ///     Clicks are reliable. Only wildfirecheck.com addresses are redirected (no open redirect).
    ///   • Nobody can tell whether an email went to the Spam folder; "sent but never opened" is the closest hint.
    ///
    /// Settings (Web.config appSettings, optional):
    ///   EmailTrack:Enabled  (default true)
    ///   EmailTrack:BaseUrl  (default https://www.wildfirecheck.com) – where the image/links point.
    /// Rows older than 13 months are deleted by DataRetention.
    /// </summary>
    public static class EmailTracker
    {
        private static volatile bool _tableReady;
        private static readonly object TableLock = new object();

        private static string ConnStr
        {
            get
            {
                var cs = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"];
                return cs == null ? null : cs.ConnectionString;
            }
        }

        public static bool Enabled => !"false".Equals((ConfigurationManager.AppSettings["EmailTrack:Enabled"] ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        public static string BaseUrl
        {
            get
            {
                string v = (ConfigurationManager.AppSettings["EmailTrack:BaseUrl"] ?? "").Trim().TrimEnd('/');
                return v.Length == 0 ? "https://www.wildfirecheck.com" : v;
            }
        }

        // ------------------------------------------------------------------ sending
        /// <summary>
        /// Sends through SiteMailer with open/click tracking and logs the result. Never throws.
        /// kind: verify · reminder · alert · install · other
        /// </summary>
        public static bool SendTracked(string to, string kind, string subject, string html, string text, out string error,
                                       string replyTo = null, string fromName = "WildFireCheck")
        {
            string token;
            return SendTracked(to, kind, subject, html, text, out error, out token, replyTo, fromName);
        }

        /// <summary>Same, and returns the email_log token (null if tracking is off) so the caller can link the email to its own record.</summary>
        public static bool SendTracked(string to, string kind, string subject, string html, string text, out string error, out string token,
                                       string replyTo = null, string fromName = "WildFireCheck", string unsubscribeUrl = null)
        {
            token = null;
            if (Enabled)
            {
                token = Begin(to, kind, subject);
                if (token != null) html = Instrument(html, token);
            }
            bool ok = SiteMailer.TrySend(to, subject, html, text, out error, replyTo, fromName, unsubscribeUrl);
            if (token != null) Finish(token, ok, error);
            return ok;
        }

        public static bool SendTracked(string to, string kind, string subject, string html, string text, string fromName = "WildFireCheck")
        {
            string error;
            return SendTracked(to, kind, subject, html, text, out error, null, fromName);
        }

        /// <summary>Creates the log row (status "sending") and returns its token, or null if the database isn't reachable.</summary>
        public static string Begin(string to, string kind, string subject)
        {
            try
            {
                string token = NewToken();
                using (var c = new MySqlConnection(ConnStr))
                {
                    c.Open();
                    EnsureTable(c);
                    using (var cmd = new MySqlCommand(@"INSERT INTO email_log (token, email, kind, subject, sent_at, status)
                                                        VALUES (@t, @e, @k, @s, UTC_TIMESTAMP(), 'sending')", c))
                    {
                        cmd.Parameters.AddWithValue("@t", token);
                        cmd.Parameters.AddWithValue("@e", Cut((to ?? "").Trim().ToLowerInvariant(), 190));
                        cmd.Parameters.AddWithValue("@k", Cut(kind ?? "other", 20));
                        cmd.Parameters.AddWithValue("@s", Cut(subject ?? "", 250));
                        cmd.ExecuteNonQuery();
                    }
                }
                return token;
            }
            catch (Exception ex)
            {
                SiteMailer.Log("Email tracking (begin) skipped: " + ex.Message);
                return null;
            }
        }

        public static void Finish(string token, bool ok, string error)
        {
            try
            {
                using (var c = new MySqlConnection(ConnStr))
                {
                    c.Open();
                    using (var cmd = new MySqlCommand("UPDATE email_log SET status = @st, error = @er WHERE token = @t", c))
                    {
                        cmd.Parameters.AddWithValue("@st", ok ? "sent" : "failed");
                        cmd.Parameters.AddWithValue("@er", ok ? (object)DBNull.Value : Cut(error ?? "", 500));
                        cmd.Parameters.AddWithValue("@t", token);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex) { SiteMailer.Log("Email tracking (finish) skipped: " + ex.Message); }
        }

        // Matches href="…" / href='…' pointing at our own site
        private static readonly Regex OwnLink = new Regex(@"href\s*=\s*(""|')(https?://(?:www\.)?wildfirecheck\.com(?:[/?#][^""']*)?)\1",
                                                          RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Adds the open-tracking image and routes our own links through the click counter.</summary>
        public static string Instrument(string html, string token)
        {
            if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(token)) return html;
            string b = BaseUrl;
            html = OwnLink.Replace(html, m =>
            {
                string url = HttpUtility.HtmlDecode(m.Groups[2].Value);
                if (url.IndexOf("/Unsubscribe", StringComparison.OrdinalIgnoreCase) >= 0) return m.Value; // not counted as a click
                string tracked = b + "/EmailTrack.ashx?c=" + token + "&u=" + Uri.EscapeDataString(url);
                return "href=" + m.Groups[1].Value + HttpUtility.HtmlAttributeEncode(tracked) + m.Groups[1].Value;
            });
            string pixel = "<img src=\"" + b + "/EmailTrack.ashx?o=" + token + "\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block;width:1px;height:1px;border:0;opacity:0;\">";
            int i = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            return i >= 0 ? html.Insert(i, pixel) : html + pixel;
        }

        /// <summary>True for absolute http(s) links on wildfirecheck.com (the only places a click may redirect to).</summary>
        public static bool IsOwnUrl(string url, out Uri uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
            string h = uri.Host.ToLowerInvariant();
            return h == "wildfirecheck.com" || h == "www.wildfirecheck.com";
        }

        // ------------------------------------------------------------------ recording
        public static bool ValidToken(string t) => !string.IsNullOrEmpty(t) && Regex.IsMatch(t, @"^[A-Za-z0-9_-]{16,40}$");

        public static void RecordOpen(string token)
        {
            Exec(@"UPDATE email_log SET open_count = open_count + 1, opened_at = IFNULL(opened_at, UTC_TIMESTAMP()), last_open_at = UTC_TIMESTAMP()
                   WHERE token = @t", token);
        }

        /// <summary>A click also counts as an open (the person obviously saw the email, even with images blocked).</summary>
        public static void RecordClick(string token)
        {
            Exec(@"UPDATE email_log SET click_count = click_count + 1, clicked_at = IFNULL(clicked_at, UTC_TIMESTAMP()),
                          opened_at = IFNULL(opened_at, UTC_TIMESTAMP()), open_count = GREATEST(open_count, 1)
                   WHERE token = @t", token);
        }

        private static void Exec(string sql, string token)
        {
            try
            {
                using (var c = new MySqlConnection(ConnStr))
                {
                    c.Open();
                    using (var cmd = new MySqlCommand(sql, c))
                    {
                        cmd.Parameters.AddWithValue("@t", token);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (MySqlException ex) when (ex.Number == 1146) { /* table not created yet */ }
            catch (Exception ex) { SiteMailer.Log("Email tracking (record) skipped: " + ex.Message); }
        }

        // ------------------------------------------------------------------ schema
        public static void EnsureTable(MySqlConnection c)
        {
            if (_tableReady) return;
            lock (TableLock)
            {
                if (_tableReady) return;
                using (var cmd = new MySqlCommand(@"CREATE TABLE IF NOT EXISTS email_log (
                        id            BIGINT AUTO_INCREMENT PRIMARY KEY,
                        token         VARCHAR(40)  NOT NULL,
                        email         VARCHAR(190) NOT NULL,
                        kind          VARCHAR(20)  NOT NULL,
                        subject       VARCHAR(250) NULL,
                        sent_at       DATETIME     NOT NULL,
                        status        VARCHAR(10)  NOT NULL,
                        error         VARCHAR(500) NULL,
                        opened_at     DATETIME     NULL,
                        last_open_at  DATETIME     NULL,
                        open_count    INT          NOT NULL DEFAULT 0,
                        clicked_at    DATETIME     NULL,
                        click_count   INT          NOT NULL DEFAULT 0,
                        UNIQUE KEY ux_email_log_token (token),
                        KEY ix_email_log_email (email, sent_at)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4", c))
                    cmd.ExecuteNonQuery();
                _tableReady = true;
            }
        }

        /// <summary>One row per email address: totals and the most recent email. Empty if the table doesn't exist yet.</summary>
        public static Dictionary<string, Dictionary<string, object>> Summary(MySqlConnection c)
        {
            var map = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            EnsureTable(c);
            using (var cmd = new MySqlCommand(@"SELECT g.email, g.emails_sent, g.emails_failed, g.emails_opened, g.emails_clicked,
                           l.kind AS last_kind, l.subject AS last_subject, l.sent_at AS last_sent_at, l.status AS last_status, l.error AS last_error,
                           l.opened_at AS last_opened_at, l.open_count AS last_open_count, l.clicked_at AS last_clicked_at, l.click_count AS last_click_count
                    FROM (SELECT email, MAX(id) AS last_id,
                                 SUM(status = 'sent') AS emails_sent, SUM(status = 'failed') AS emails_failed,
                                 SUM(status = 'sent' AND opened_at IS NOT NULL) AS emails_opened,
                                 SUM(status = 'sent' AND clicked_at IS NOT NULL) AS emails_clicked
                          FROM email_log GROUP BY email) g
                    JOIN email_log l ON l.id = g.last_id", c) { CommandTimeout = 60 })
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    var row = new Dictionary<string, object>();
                    for (int i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                    map[Convert.ToString(row["email"])] = row;
                }
            }
            return map;
        }

        /// <summary>The last 100 emails sent to one address (Admin → Subscribers → History).</summary>
        public static List<Dictionary<string, object>> History(MySqlConnection c, string email)
        {
            var list = new List<Dictionary<string, object>>();
            EnsureTable(c);
            using (var cmd = new MySqlCommand(@"SELECT kind, subject, sent_at, status, error, opened_at, last_open_at, open_count, clicked_at, click_count
                                                FROM email_log WHERE email = @e ORDER BY id DESC LIMIT 100", c))
            {
                cmd.Parameters.AddWithValue("@e", (email ?? "").Trim().ToLowerInvariant());
                using (var r = cmd.ExecuteReader())
                    while (r.Read())
                    {
                        var row = new Dictionary<string, object>();
                        for (int i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                        list.Add(row);
                    }
            }
            return list;
        }

        // ------------------------------------------------------------------ helpers
        private static string NewToken()
        {
            var bytes = new byte[18];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'); // 24 chars, URL-safe
        }

        private static string Cut(string s, int max) => s == null ? null : (s.Length <= max ? s : s.Substring(0, max));
    }
}
