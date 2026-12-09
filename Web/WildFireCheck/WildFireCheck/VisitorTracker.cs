using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web;
using System.Web.Hosting;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>One visitor currently (or recently) on the site. Kept in memory only.</summary>
    public class LiveVisitor
    {
        public string Id;
        public string Ip;            // masked, e.g. 203.0.113.x
        public DateTime FirstSeenUtc;
        public DateTime LastSeenUtc;
        public string Page;
        public string Title;
        public string Referrer;      // external referrer host only
        public string Zip;           // ZIP the visitor checked on the map (if any)
        public string Place;         // e.g. "Yorba Linda, CA"
        public string Device;        // Mobile / Tablet / Desktop
        public string Browser;
        public int PageViews;
    }

    /// <summary>
    /// Live visitor tracking for the admin panel.
    /// - Browsers send a small beacon (Track.ashx) on page view, every 30s while visible, and on leave.
    /// - "Live" visitors are kept in memory (reset when the app restarts).
    /// - Each page view is also written to the site_visits table for daily stats (no IP addresses stored).
    /// </summary>
    public static class VisitorTracker
    {
        public static readonly TimeSpan LiveWindow = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan KeepWindow = TimeSpan.FromMinutes(30);
        private const int MaxTracked = 5000;

        private static readonly ConcurrentDictionary<string, LiveVisitor> _visitors = new ConcurrentDictionary<string, LiveVisitor>();
        private static int _tableReady = 0;
        private static DateTime _lastSweepUtc = DateTime.MinValue;

        private static readonly Regex BotRegex = new Regex(
            "bot|crawl|spider|slurp|bingpreview|facebookexternalhit|embedly|quora link preview|pinterest|vkshare|whatsapp|telegrambot|discordbot|headless|lighthouse|pagespeed|gtmetrix|monitor|uptime|python-requests|curl|wget",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        public static bool IsBot(string userAgent)
        {
            return string.IsNullOrWhiteSpace(userAgent) || BotRegex.IsMatch(userAgent);
        }

        public static void Record(HttpRequest req, string visitorId, string type, string page, string title, string referrer, string zip, string place)
        {
            var now = DateTime.UtcNow;
            Sweep(now);

            if (type == "leave")
            {
                LiveVisitor gone;
                _visitors.TryRemove(visitorId, out gone);
                return;
            }
            if (_visitors.Count >= MaxTracked && !_visitors.ContainsKey(visitorId)) return;

            string ua = req.UserAgent ?? "";
            string refHost = ExternalHost(referrer, req.Url.Host);
            zip = Clean(zip, 10);
            place = Clean(place, 80);
            page = Clean(page, 255);

            var v = _visitors.GetOrAdd(visitorId, id => new LiveVisitor
            {
                Id = id,
                FirstSeenUtc = now,
                Ip = MaskIp(ClientIp(req)),
                Device = DeviceOf(ua),
                Browser = BrowserOf(ua)
            });
            lock (v)
            {
                v.LastSeenUtc = now;
                if (!string.IsNullOrEmpty(page)) v.Page = page;
                if (!string.IsNullOrEmpty(title)) v.Title = Clean(title, 120);
                if (!string.IsNullOrEmpty(zip)) v.Zip = zip;
                if (!string.IsNullOrEmpty(place)) v.Place = place;
                if (type == "view")
                {
                    v.PageViews++;
                    if (!string.IsNullOrEmpty(refHost)) v.Referrer = refHost;
                }
            }

            if (type == "view") LogViewAsync(visitorId, page, refHost, zip, DeviceOf(ua));
        }

        public static List<LiveVisitor> GetLive()
        {
            var cutoff = DateTime.UtcNow - LiveWindow;
            return _visitors.Values.Where(v => v.LastSeenUtc >= cutoff).OrderByDescending(v => v.LastSeenUtc).ToList();
        }

        public static int LiveCount()
        {
            var cutoff = DateTime.UtcNow - LiveWindow;
            return _visitors.Values.Count(v => v.LastSeenUtc >= cutoff);
        }

        private static void Sweep(DateTime now)
        {
            if ((now - _lastSweepUtc).TotalSeconds < 60) return;
            _lastSweepUtc = now;
            var cutoff = now - KeepWindow;
            foreach (var kv in _visitors)
                if (kv.Value.LastSeenUtc < cutoff) { LiveVisitor gone; _visitors.TryRemove(kv.Key, out gone); }
        }

        // ---------- Database (daily stats) ----------
        public static void EnsureTable(MySqlConnection openConn)
        {
            if (_tableReady == 1) return;
            const string sql = @"CREATE TABLE IF NOT EXISTS site_visits (
                id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                visit_time DATETIME NOT NULL,
                visitor_id VARCHAR(40) NOT NULL,
                page VARCHAR(255) NULL,
                referrer VARCHAR(255) NULL,
                zip VARCHAR(10) NULL,
                device VARCHAR(20) NULL,
                INDEX ix_site_visits_time (visit_time),
                INDEX ix_site_visits_visitor (visitor_id)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";
            using (var cmd = new MySqlCommand(sql, openConn)) cmd.ExecuteNonQuery();
            _tableReady = 1;
        }

        private static void LogViewAsync(string visitorId, string page, string refHost, string zip, string device)
        {
            HostingEnvironment.QueueBackgroundWorkItem(ct =>
            {
                try
                {
                    using (var conn = new MySqlConnection(ConnStr))
                    {
                        conn.Open();
                        EnsureTable(conn);
                        using (var cmd = new MySqlCommand("INSERT INTO site_visits (visit_time, visitor_id, page, referrer, zip, device) VALUES (UTC_TIMESTAMP(), @v, @p, @r, @z, @d)", conn))
                        {
                            cmd.Parameters.AddWithValue("@v", visitorId);
                            cmd.Parameters.AddWithValue("@p", (object)page ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@r", (object)refHost ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@z", string.IsNullOrEmpty(zip) ? (object)DBNull.Value : zip);
                            cmd.Parameters.AddWithValue("@d", device);
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        string path = System.IO.Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "error_log.txt");
                        System.IO.File.AppendAllText(path, DateTime.Now + " - VisitorTracker: " + ex.Message + Environment.NewLine);
                    }
                    catch { }
                }
            });
        }

        // ---------- Helpers ----------
        // Forwarded headers are only trusted when Web.config says so (see RequestGuard.ClientIp)
        public static string ClientIp(HttpRequest req) => RequestGuard.ClientIp(req);

        public static string MaskIp(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return "";
            if (ip.Contains("."))
            {
                var p = ip.Split('.');
                return p.Length == 4 ? p[0] + "." + p[1] + "." + p[2] + ".x" : ip;
            }
            var parts = ip.Split(':');
            return parts.Length > 3 ? string.Join(":", parts.Take(3)) + ":…" : ip;
        }

        private static string ExternalHost(string referrer, string ownHost)
        {
            if (string.IsNullOrWhiteSpace(referrer)) return null;
            Uri u;
            if (!Uri.TryCreate(referrer, UriKind.Absolute, out u)) return null;
            string h = u.Host.ToLowerInvariant();
            if (h.StartsWith("www.")) h = h.Substring(4);
            string own = (ownHost ?? "").ToLowerInvariant();
            if (own.StartsWith("www.")) own = own.Substring(4);
            return h == own ? null : Clean(h, 255);
        }

        private static string DeviceOf(string ua)
        {
            if (Regex.IsMatch(ua, "iPad|Tablet", RegexOptions.IgnoreCase)) return "Tablet";
            if (Regex.IsMatch(ua, "Mobi|iPhone|Android", RegexOptions.IgnoreCase)) return "Mobile";
            return "Desktop";
        }

        private static string BrowserOf(string ua)
        {
            if (ua.Contains("Edg/")) return "Edge";
            if (ua.Contains("OPR/")) return "Opera";
            if (ua.Contains("SamsungBrowser")) return "Samsung";
            if (ua.Contains("Firefox/") || ua.Contains("FxiOS")) return "Firefox";
            if (ua.Contains("Chrome/") || ua.Contains("CriOS")) return "Chrome";
            if (ua.Contains("Safari/")) return "Safari";
            return "Other";
        }

        private static string Clean(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length > max ? s.Substring(0, max) : s;
        }
    }
}
