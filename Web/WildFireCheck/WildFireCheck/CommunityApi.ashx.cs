using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;

namespace WildFireCheck
{
    /// <summary>
    /// Community Chat storage, sign-in and helpers. Tables are created automatically on first use.
    ///   chat_users     – email (never shown publicly), display name, sign-in code (hashed), banned flag
    ///   chat_sessions  – sign-in sessions (only a SHA-256 hash of the cookie token is stored)
    ///   chat_groups    – neighborhood groups: centre point + radius (miles)
    ///   chat_members   – who joined which group (owner/member, removed flag)
    ///   chat_messages  – messages (soft delete; auto-hidden after 3 reports)
    ///   chat_reports   – one report per user per message
    /// </summary>
    public static class Community
    {
        public const string CookieName = "wfc_chat";
        public const double MinRadius = 0.5, MaxRadius = 10, JoinToleranceMiles = 1.0, DiscoverMiles = 25;
        public const int ReportsToHide = 3, MaxMessageLength = 1000;
        private static int _ready = 0;

        public static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        public static MySqlConnection Open()
        {
            var c = new MySqlConnection(ConnStr);
            c.Open();
            EnsureTables(c);
            return c;
        }

        private static readonly object _ensureLock = new object();

        public static void EnsureTables(MySqlConnection c)
        {
            if (_ready == 1) return;
            lock (_ensureLock) // first requests after a deploy arrive together: create/upgrade tables only once
            {
                if (_ready == 1) return;
                EnsureTablesCore(c);
            }
        }

        private static void EnsureTablesCore(MySqlConnection c)
        {
            string[] ddl =
            {
                @"CREATE TABLE IF NOT EXISTS chat_users (
                    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                    email VARCHAR(190) NOT NULL,
                    display_name VARCHAR(40) NULL,
                    code_hash VARCHAR(64) NULL,
                    code_expires DATETIME NULL,
                    code_attempts INT NOT NULL DEFAULT 0,
                    created_at DATETIME NOT NULL,
                    verified_at DATETIME NULL,
                    last_ip VARCHAR(64) NULL,
                    banned TINYINT NOT NULL DEFAULT 0,
                    UNIQUE KEY ux_chat_users_email (email)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
                @"CREATE TABLE IF NOT EXISTS chat_sessions (
                    token_hash CHAR(64) NOT NULL PRIMARY KEY,
                    user_id INT NOT NULL,
                    created_at DATETIME NOT NULL,
                    expires_at DATETIME NOT NULL,
                    INDEX ix_chat_sessions_user (user_id)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
                @"CREATE TABLE IF NOT EXISTS chat_groups (
                    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                    slug VARCHAR(80) NOT NULL,
                    slug_old VARCHAR(12) NULL,
                    name VARCHAR(60) NOT NULL,
                    description VARCHAR(300) NULL,
                    place_label VARCHAR(80) NULL,
                    latitude DOUBLE NOT NULL,
                    longitude DOUBLE NOT NULL,
                    radius_mi DOUBLE NOT NULL,
                    created_by INT NOT NULL,
                    created_at DATETIME NOT NULL,
                    last_message_at DATETIME NULL,
                    hidden TINYINT NOT NULL DEFAULT 0,
                    deleted TINYINT NOT NULL DEFAULT 0,
                    UNIQUE KEY ux_chat_groups_slug (slug),
                    KEY ix_chat_groups_slug_old (slug_old),
                    INDEX ix_chat_groups_geo (latitude, longitude)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
                @"CREATE TABLE IF NOT EXISTS chat_members (
                    group_id INT NOT NULL,
                    user_id INT NOT NULL,
                    role VARCHAR(10) NOT NULL DEFAULT 'member',
                    joined_at DATETIME NOT NULL,
                    removed TINYINT NOT NULL DEFAULT 0,
                    PRIMARY KEY (group_id, user_id),
                    INDEX ix_chat_members_user (user_id)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
                @"CREATE TABLE IF NOT EXISTS chat_messages (
                    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                    group_id INT NOT NULL,
                    user_id INT NOT NULL,
                    body TEXT NOT NULL,
                    created_at DATETIME NOT NULL,
                    deleted TINYINT NOT NULL DEFAULT 0,
                    deleted_at DATETIME NULL,
                    deleted_by VARCHAR(20) NULL,
                    report_count INT NOT NULL DEFAULT 0,
                    hidden TINYINT NOT NULL DEFAULT 0,
                    INDEX ix_chat_messages_group (group_id, id),
                    INDEX ix_chat_messages_reports (report_count)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
                @"CREATE TABLE IF NOT EXISTS chat_reports (
                    message_id BIGINT NOT NULL,
                    user_id INT NOT NULL,
                    reason VARCHAR(200) NULL,
                    created_at DATETIME NOT NULL,
                    PRIMARY KEY (message_id, user_id)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
                // Mobile apps: phones that receive push alerts (one row per installed app)
                @"CREATE TABLE IF NOT EXISTS app_devices (
                    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                    user_id INT NOT NULL,
                    platform VARCHAR(10) NOT NULL,
                    token VARCHAR(255) NOT NULL,
                    session_hash CHAR(64) NULL,
                    created_at DATETIME NOT NULL,
                    last_seen_at DATETIME NOT NULL,
                    UNIQUE KEY ux_app_devices_token (token),
                    KEY ix_app_devices_user (user_id),
                    KEY ix_app_devices_session (session_hash)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4",
                // Mobile apps: where each user's bell was last cleared (unread alert count)
                @"CREATE TABLE IF NOT EXISTS app_user_state (
                    user_id INT NOT NULL PRIMARY KEY,
                    alerts_seen_at DATETIME NULL,
                    updated_at DATETIME NOT NULL
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4"
            };
            foreach (var sql in ddl) using (var cmd = new MySqlCommand(sql, c)) cmd.ExecuteNonQuery();

            // v2: photo columns (added to existing installs; MySQL has no "ADD COLUMN IF NOT EXISTS")
            using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                                               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'chat_messages' AND COLUMN_NAME = 'image_id'", c))
            {
                if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                    using (var alter = new MySqlCommand(@"ALTER TABLE chat_messages ADD COLUMN image_id VARCHAR(50) NULL, ADD COLUMN image_w INT NULL,
                                                         ADD COLUMN image_h INT NULL, ADD INDEX ix_chat_messages_image (image_id)", c))
                        alter.ExecuteNonQuery();
            }
            // v3: animated GIFs and videos (NULL = photo)
            using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                                               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'chat_messages' AND COLUMN_NAME = 'media_type'", c))
            {
                if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                    using (var alter = new MySqlCommand("ALTER TABLE chat_messages ADD COLUMN media_type VARCHAR(10) NULL", c))
                        alter.ExecuteNonQuery();
            }
            // v4: length of voice messages and videos (seconds)
            using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                                               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'chat_messages' AND COLUMN_NAME = 'media_seconds'", c))
            {
                if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                    using (var alter = new MySqlCommand("ALTER TABLE chat_messages ADD COLUMN media_seconds INT NULL", c))
                        alter.ExecuteNonQuery();
            }
            UpgradeSlugs(c);
            _ready = 1;
        }

        // ---------- crypto helpers ----------
        public static string Sha256(string s)
        {
            using (var h = SHA256.Create())
            {
                var b = h.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
                var sb = new StringBuilder(64);
                foreach (var x in b) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string RandomToken(int bytes)
        {
            var b = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static string RandomSlug()
        {
            const string chars = "abcdefghjkmnpqrstuvwxyz23456789"; // no look-alikes (0/o, 1/l/i)
            var b = new byte[8];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            var sb = new StringBuilder(8);
            foreach (var x in b) sb.Append(chars[x % chars.Length]);
            return sb.ToString();
        }

        // ---------- Friendly group links: /community/canyon-box-park-neighbor ----------
        public static readonly Regex SlugRx = new Regex(@"^[a-z0-9](?:[a-z0-9-]{0,78}[a-z0-9])?$", RegexOptions.Compiled);
        private static readonly string[] ReservedSlugs = { "new", "create", "admin", "api", "groups", "group", "search", "help", "rules", "privacy" };

        /// <summary>"Canyon Box Park Neighbor!" -> "canyon-box-park-neighbor" (max 60 chars, cut at a word).</summary>
        public static string Slugify(string name)
        {
            string s = (name ?? "").Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue; // é -> e
                char c = char.ToLowerInvariant(ch);
                if (c == '&') sb.Append("-and-");
                else if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if (c == '\'') continue; // "O'Neill" -> "oneill"
                else sb.Append('-');
            }
            string slug = Regex.Replace(sb.ToString(), "-{2,}", "-").Trim('-');
            if (slug.Length > 60)
            {
                slug = slug.Substring(0, 60);
                int cut = slug.LastIndexOf('-');
                if (cut > 30) slug = slug.Substring(0, cut);
                slug = slug.Trim('-');
            }
            if (slug.Length < 3 || Array.IndexOf(ReservedSlugs, slug) >= 0) slug = (slug.Length > 0 ? slug + "-" : "") + "neighbors";
            return slug;
        }

        /// <summary>First free slug: name, name-2, name-3 … (checks current and old links).</summary>
        public static string UniqueSlug(MySqlConnection c, string name, long excludeId = 0)
        {
            string baseSlug = Slugify(name);
            for (int i = 1; i <= 200; i++)
            {
                string s = i == 1 ? baseSlug : baseSlug + "-" + i;
                using (var cmd = new MySqlCommand("SELECT COUNT(*) FROM chat_groups WHERE (slug = @s OR slug_old = @s) AND id <> @id", c))
                {
                    cmd.Parameters.AddWithValue("@s", s);
                    cmd.Parameters.AddWithValue("@id", excludeId);
                    if (Convert.ToInt32(cmd.ExecuteScalar()) == 0) return s;
                }
            }
            return baseSlug + "-" + RandomSlug().Substring(0, 5);
        }

        /// <summary>
        /// One-time upgrade: existing groups get a name-based link. Their old random code is kept in slug_old,
        /// so links people already shared (/community.html?g=xnmx8dze) still open the group.
        /// </summary>
        private static void UpgradeSlugs(MySqlConnection c)
        {
            using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                                               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'chat_groups' AND COLUMN_NAME = 'slug_old'", c))
                if (Convert.ToInt32(chk.ExecuteScalar()) > 0) return;

            using (var alter = new MySqlCommand(@"ALTER TABLE chat_groups MODIFY slug VARCHAR(80) NOT NULL,
                                                  ADD COLUMN slug_old VARCHAR(12) NULL, ADD INDEX ix_chat_groups_slug_old (slug_old)", c))
                alter.ExecuteNonQuery();

            var rows = new List<KeyValuePair<long, string>>();
            using (var q = new MySqlCommand("SELECT id, name FROM chat_groups ORDER BY id", c))
            using (var r = q.ExecuteReader())
                while (r.Read()) rows.Add(new KeyValuePair<long, string>(Convert.ToInt64(r["id"]), r["name"].ToString()));

            foreach (var row in rows)
            {
                string s = UniqueSlug(c, row.Value, row.Key);
                using (var u = new MySqlCommand("UPDATE chat_groups SET slug_old = slug, slug = @s WHERE id = @id", c))
                {
                    u.Parameters.AddWithValue("@s", s);
                    u.Parameters.AddWithValue("@id", row.Key);
                    u.ExecuteNonQuery();
                }
            }
            if (rows.Count > 0) AdminAuth.Log("Community: " + rows.Count + " group link(s) upgraded to name-based URLs");
        }

        public static string GroupUrl(string slug) => "/community/" + slug;

        public static double Miles(double lat1, double lon1, double lat2, double lon2)
        {
            double r = 3958.8, dLat = (lat2 - lat1) * Math.PI / 180, dLon = (lon2 - lon1) * Math.PI / 180;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
        }

        public static string Iso(object v)
        {
            if (v == null || v == DBNull.Value) return null;
            return DateTime.SpecifyKind(Convert.ToDateTime(v), DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        // ---------- signed-in user (from the HttpOnly cookie) ----------
        public class ChatUser { public int Id; public string Email; public string Name; public bool Banned; }

        /// <summary>Mobile apps send "Authorization: Bearer &lt;token&gt;" instead of the cookie.</summary>
        public static string AppToken(HttpRequest req)
        {
            string h = req.Headers["Authorization"];
            if (string.IsNullOrEmpty(h) || !h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
            string t = h.Substring(7).Trim();
            return t.Length == 0 || t.Length > 100 ? null : t;
        }

        /// <summary>True for requests from the WildFireCheck iOS/Android apps (custom header + no browser Origin).</summary>
        public static bool IsAppRequest(HttpRequest req)
        {
            string app = req.Headers["X-WFC-App"];
            return !string.IsNullOrEmpty(app) && string.IsNullOrEmpty(req.Headers["Origin"]);
        }

        public static string SessionToken(HttpContext ctx)
        {
            string t = AppToken(ctx.Request);
            if (t != null) return t;
            var cookie = ctx.Request.Cookies[CookieName];
            return cookie == null || string.IsNullOrEmpty(cookie.Value) || cookie.Value.Length > 100 ? null : cookie.Value;
        }

        public static ChatUser CurrentUser(HttpContext ctx, MySqlConnection c)
        {
            string token = SessionToken(ctx);
            if (token == null) return null;
            using (var cmd = new MySqlCommand(@"SELECT u.id, u.email, u.display_name, u.banned FROM chat_sessions s JOIN chat_users u ON u.id = s.user_id
                                               WHERE s.token_hash = @h AND s.expires_at > UTC_TIMESTAMP() LIMIT 1", c))
            {
                cmd.Parameters.AddWithValue("@h", Sha256(token));
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read()) return null;
                    return new ChatUser
                    {
                        Id = Convert.ToInt32(r["id"]),
                        Email = r["email"].ToString(),
                        Name = r["display_name"] == DBNull.Value ? null : r["display_name"].ToString(),
                        Banned = Convert.ToInt32(r["banned"]) == 1
                    };
                }
            }
        }
    }

    /// <summary>
    /// JSON API for /community.html.  GET: me, groups, group, messages.  POST (same-origin + X-Requested-With): requestcode,
    /// verifycode, signout, setname, creategroup, join, leave, post, deletemessage, report, removemember.
    /// </summary>
    /// <summary>
    /// "Ann is typing…" in a group chat. Kept in memory only (nothing is stored): each typing ping lasts 6 seconds,
    /// and posting a message clears it. Chat screens get the list with every message check.
    /// </summary>
    public static class ChatTyping
    {
        private class Entry { public string Name; public DateTime UntilUtc; }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, System.Collections.Concurrent.ConcurrentDictionary<int, Entry>> Groups =
            new System.Collections.Concurrent.ConcurrentDictionary<long, System.Collections.Concurrent.ConcurrentDictionary<int, Entry>>();
        public static readonly TimeSpan Lasts = TimeSpan.FromSeconds(6);

        public static void Set(long groupId, int userId, string name)
        {
            var g = Groups.GetOrAdd(groupId, _ => new System.Collections.Concurrent.ConcurrentDictionary<int, Entry>());
            g[userId] = new Entry { Name = string.IsNullOrWhiteSpace(name) ? "A neighbor" : name, UntilUtc = DateTime.UtcNow + Lasts };
        }

        public static void Clear(long groupId, int userId)
        {
            System.Collections.Concurrent.ConcurrentDictionary<int, Entry> g;
            Entry e;
            if (Groups.TryGetValue(groupId, out g)) g.TryRemove(userId, out e);
        }

        /// <summary>Names of people typing in this group right now (not including the person asking).</summary>
        public static List<string> Who(long groupId, int exceptUserId)
        {
            var list = new List<string>();
            System.Collections.Concurrent.ConcurrentDictionary<int, Entry> g;
            if (!Groups.TryGetValue(groupId, out g)) return list;
            var now = DateTime.UtcNow;
            foreach (var kv in g)
            {
                Entry e;
                if (kv.Value.UntilUtc < now) { g.TryRemove(kv.Key, out e); continue; }
                if (kv.Key != exceptUserId) list.Add(kv.Value.Name);
            }
            if (g.IsEmpty) { System.Collections.Concurrent.ConcurrentDictionary<int, Entry> x; Groups.TryRemove(groupId, out x); }
            return list;
        }
    }

    public class CommunityApi : IHttpHandler
    {
        private static readonly Regex EmailRx = new Regex(@"^[^@\s]{1,64}@[^@\s]+\.[^@\s]{2,}$", RegexOptions.Compiled);
        private static readonly Regex NameRx = new Regex(@"^[\p{L}\p{N} .'\-]{2,30}$", RegexOptions.Compiled);
        // Strips control characters, zero-width spaces and text-direction tricks.
        // Keeps U+200D (zero-width joiner) so combined emoji like ❤️‍🔥 and 👨‍👩‍👧 stay intact.
        private static readonly Regex ControlRx = new Regex(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F\u200B\u200C\u200E\u200F\u202A-\u202E\u2066-\u2069]", RegexOptions.Compiled);

        public bool IsReusable => false; // holds per-request state below

        private HttpContext ctx;
        private string ip;

        public void ProcessRequest(HttpContext context)
        {
            ctx = context;
            var req = ctx.Request;
            var res = ctx.Response;
            res.ContentType = "application/json";
            res.Cache.SetCacheability(HttpCacheability.NoCache);
            res.Cache.SetNoStore();
            res.AddHeader("X-Robots-Tag", "noindex");
            ip = RequestGuard.ClientIp(req);
            string action = (req.QueryString["action"] ?? "").ToLowerInvariant();

            try
            {
                using (var c = Community.Open())
                {
                    var me = Community.CurrentUser(ctx, c);
                    object result;

                    if (req.HttpMethod == "POST")
                    {
                        // Browsers: same-origin fetch only (blocks cross-site form posts). Apps: custom header, no Origin.
                        bool browserOk = req.Headers["X-Requested-With"] == "fetch" && SameOrigin(req);
                        if (!browserOk && !Community.IsAppRequest(req)) { Fail(403, "Forbidden."); return; }
                        var f = req.Form;
                        switch (action)
                        {
                            case "requestcode": result = RequestCode(c, f["email"], f["g"], Community.IsAppRequest(req)); break;
                            case "verifycode": result = VerifyCode(c, f["email"], f["code"], f["name"]); break;
                            case "signout": result = SignOut(c); break;
                            case "setname": result = NeedUser(me) ?? SetName(c, me, f["name"]); break;
                            case "creategroup": result = NeedUser(me) ?? CreateGroup(c, me, f); break;
                            case "join": result = NeedUser(me) ?? Join(c, me, f["g"], f["lat"], f["lon"]); break;
                            case "leave": result = NeedUser(me) ?? Leave(c, me, f["g"]); break;
                            case "post": result = NeedUser(me) ?? Post(c, me, f["g"], f["body"], req.Files["image"], req.Files["poster"], f["kind"]); break;
                            case "deletemessage": result = NeedUser(me) ?? DeleteMessage(c, me, f["id"]); break;
                            case "report": result = NeedUser(me) ?? Report(c, me, f["id"], f["reason"]); break;
                            case "removemember": result = NeedUser(me) ?? RemoveMember(c, me, f["g"], f["user"]); break;
                            case "setnotify": result = NeedUser(me) ?? SetNotify(c, me, f["g"], f["on"]); break;
                            case "typing": result = NeedUser(me) ?? Typing(c, me, f["g"]); break;
                            default: Fail(400, "Unknown action."); return;
                        }
                    }
                    else
                    {
                        switch (action)
                        {
                            case "me": result = new { ok = true, user = me == null ? null : new { id = me.Id, name = me.Name, needsName = string.IsNullOrEmpty(me.Name), banned = me.Banned } }; break;
                            case "groups": result = Groups(c, me, req.QueryString["lat"], req.QueryString["lon"]); break;
                            case "group": result = Group(c, me, req.QueryString["g"]); break;
                            case "messages": result = Messages(c, me, req.QueryString["g"], req.QueryString["after"]); break;
                            default: Fail(400, "Unknown action."); return;
                        }
                    }
                    res.Write(JsonConvert.SerializeObject(result));
                }
            }
            catch (Exception ex)
            {
                AdminAuth.Log("Community API error (" + action + "): " + ex.Message);
                Fail(500, "Something went wrong. Please try again.");
            }
        }

        // ================================================================== sign-in
        /// <param name="returnSlug">The group the person was looking at (the email's button brings them back to it)</param>
        /// <param name="fromApp">Phone apps: the email only shows the code (a web link can't sign in to the app)</param>
        private object RequestCode(MySqlConnection c, string email, string returnSlug = null, bool fromApp = false)
        {
            email = (email ?? "").Trim().ToLowerInvariant();
            if (email.Length > 190 || !EmailRx.IsMatch(email)) return Err("Enter a valid email address.");
            if (!RequestGuard.Allow("chatcode-ip:" + ip, 6, TimeSpan.FromHours(1)) || !RequestGuard.Allow("chatcode-email:" + email, 3, TimeSpan.FromMinutes(30)))
                return Err("Too many code requests. Please wait a few minutes and check your inbox and spam folder.");

            string code = WildFireAlert.GenerateVerificationCode(6);
            Exec(c, @"INSERT INTO chat_users (email, code_hash, code_expires, code_attempts, created_at, last_ip)
                      VALUES (@e, @h, DATE_ADD(UTC_TIMESTAMP(), INTERVAL 15 MINUTE), 0, UTC_TIMESTAMP(), @ip)
                      ON DUPLICATE KEY UPDATE code_hash = @h, code_expires = DATE_ADD(UTC_TIMESTAMP(), INTERVAL 15 MINUTE), code_attempts = 0, last_ip = @ip",
                 P("@e", email), P("@h", Community.Sha256(email + ":" + code)), P("@ip", ip));

            string codeBox = "<div style=\"text-align:center;margin:18px 0;\"><span style=\"display:inline-block;background:#fdf0ea;border:1px dashed #f3b39b;border-radius:14px;padding:14px 26px;font:bold 30px/1 'Courier New',monospace;letter-spacing:8px;color:#b13a14;\">" + code + "</span></div>";
            string ignore = "<p style=\"margin:0;font:13px/1.5 Arial,Helvetica,sans-serif;color:#7a8089;\">If you didn't request this, you can ignore this email. The code and button expire in 15 minutes.</p>";
            string inner, text;
            if (fromApp)
            {
                inner = "<p style=\"margin:0 0 14px;font:15px/1.55 Arial,Helvetica,sans-serif;color:#474d55;\">Enter this code in the WildFireCheck app to sign in. It expires in 15 minutes.</p>" + codeBox + ignore;
                text = "Your WildFireCheck sign-in code is " + code + ". Enter it in the WildFireCheck app. It expires in 15 minutes.";
            }
            else
            {
                // The code goes after "#" so it never reaches the server's logs, and nothing happens until the person
                // clicks "Sign in" on the page (email security scanners open links automatically)
                string link = "https://www.wildfirecheck.com/community.html#signin=" + code + "&e=" + Uri.EscapeDataString(email) +
                              (!string.IsNullOrEmpty(returnSlug) && Community.SlugRx.IsMatch(returnSlug) ? "&g=" + returnSlug : "");
                inner = "<p style=\"margin:0 0 6px;font:15px/1.55 Arial,Helvetica,sans-serif;color:#474d55;\">Click the button to sign in to WildFireCheck Community Chat.</p>" +
                        "<p style=\"margin:22px 0;text-align:center;\"><a href=\"" + HttpUtility.HtmlAttributeEncode(link) + "\" style=\"display:inline-block;background:#ee5a2b;color:#ffffff;font:bold 15px/1 Arial,Helvetica,sans-serif;text-decoration:none;padding:15px 30px;border-radius:999px;\">Sign me in</a></p>" +
                        "<p style=\"margin:0;font:14px/1.5 Arial,Helvetica,sans-serif;color:#474d55;text-align:center;\">Or type this code on the sign-in screen:</p>" + codeBox + ignore;
                text = "Sign in to WildFireCheck Community Chat: " + link + "\n\nOr type this code on the sign-in screen: " + code + "\nIt expires in 15 minutes.";
            }
            // Sent right away (not in the background) so the visitor is told if it fails
            string mailError;
            bool sent = SiteMailer.TrySend(email, "Your WildFireCheck community code: " + code, SiteMailer.Wrap(fromApp ? "Your sign-in code" : "Sign in to Community Chat", inner, "Your code is " + code),
                                           text, out mailError);
            if (!sent)
                return Err("We couldn't send the email right now. Please try again in a few minutes. If it keeps happening, contact info@wildfirecheck.com.");
            return new { ok = true, message = fromApp
                ? "We emailed you a 6-digit code. It expires in 15 minutes. Check your spam folder if you don't see it."
                : "We emailed you a sign-in button and a 6-digit code. Click the button in the email, or type the code here. Check your spam folder if you don't see it." };
        }

        private object VerifyCode(MySqlConnection c, string email, string code, string name)
        {
            email = (email ?? "").Trim().ToLowerInvariant();
            code = (code ?? "").Trim();
            if (!RequestGuard.Allow("chatverify-ip:" + ip, 10, TimeSpan.FromMinutes(15))) return Err("Too many attempts. Please wait 15 minutes.");

            int userId; string storedHash; DateTime? expires; int attempts; string currentName; bool banned;
            using (var cmd = new MySqlCommand("SELECT id, code_hash, code_expires, code_attempts, display_name, banned FROM chat_users WHERE email = @e LIMIT 1", c))
            {
                cmd.Parameters.AddWithValue("@e", email);
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read()) return Err("That code isn't right. Request a new one.");
                    userId = Convert.ToInt32(r["id"]);
                    storedHash = r["code_hash"] == DBNull.Value ? null : r["code_hash"].ToString();
                    expires = r["code_expires"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["code_expires"]);
                    attempts = Convert.ToInt32(r["code_attempts"]);
                    currentName = r["display_name"] == DBNull.Value ? null : r["display_name"].ToString();
                    banned = Convert.ToInt32(r["banned"]) == 1;
                }
            }
            if (banned) return Err("This account can't use Community Chat.");
            if (storedHash == null || expires == null || expires.Value < DateTime.UtcNow || attempts >= 5)
                return Err("That code has expired. Request a new one.");
            if (!string.Equals(storedHash, Community.Sha256(email + ":" + code), StringComparison.Ordinal))
            {
                Exec(c, "UPDATE chat_users SET code_attempts = code_attempts + 1 WHERE id = @id", P("@id", userId));
                return Err("That code isn't right. Check the email and try again.");
            }

            // Name: required the first time
            string cleanName = CleanName(name);
            if (string.IsNullOrEmpty(currentName))
            {
                if (cleanName == null) return new { ok = false, needsName = true, message = "Choose a display name (2–30 letters, numbers, spaces)." };
                currentName = cleanName;
            }

            Exec(c, @"UPDATE chat_users SET code_hash = NULL, code_expires = NULL, code_attempts = 0, verified_at = IFNULL(verified_at, UTC_TIMESTAMP()),
                      display_name = @n, last_ip = @ip WHERE id = @id", P("@n", currentName), P("@ip", ip), P("@id", userId));

            string token = Community.RandomToken(32);
            Exec(c, "INSERT INTO chat_sessions (token_hash, user_id, created_at, expires_at) VALUES (@h, @u, UTC_TIMESTAMP(), DATE_ADD(UTC_TIMESTAMP(), INTERVAL 90 DAY))",
                 P("@h", Community.Sha256(token)), P("@u", userId));
            Exec(c, "DELETE FROM chat_sessions WHERE expires_at < UTC_TIMESTAMP()");

            // Apps keep the token themselves (sent back as "Authorization: Bearer …"); browsers get an HttpOnly cookie
            if (Community.IsAppRequest(ctx.Request))
                return new { ok = true, token, user = new { id = userId, name = currentName, email } };

            var cookie = new HttpCookie(Community.CookieName, token)
            {
                HttpOnly = true,
                Secure = ctx.Request.IsSecureConnection,
                Expires = DateTime.UtcNow.AddDays(90),
                Path = "/"
            };
            ctx.Response.Cookies.Add(cookie);
            return new { ok = true, user = new { id = userId, name = currentName } };
        }

        private object SignOut(MySqlConnection c)
        {
            string token = Community.SessionToken(ctx);
            if (token != null)
            {
                Exec(c, "DELETE FROM app_devices WHERE session_hash = @h", P("@h", Community.Sha256(token))); // stop pushes to this phone
                Exec(c, "DELETE FROM chat_sessions WHERE token_hash = @h", P("@h", Community.Sha256(token)));
            }
            ctx.Response.Cookies.Add(new HttpCookie(Community.CookieName, "") { Expires = DateTime.UtcNow.AddDays(-1), HttpOnly = true, Path = "/" });
            return new { ok = true };
        }

        private object SetName(MySqlConnection c, Community.ChatUser me, string name)
        {
            string clean = CleanName(name);
            if (clean == null) return Err("Use 2–30 letters, numbers or spaces.");
            if (!RequestGuard.Allow("chatname:" + me.Id, 5, TimeSpan.FromHours(1))) return Err("Too many changes. Try again later.");
            Exec(c, "UPDATE chat_users SET display_name = @n WHERE id = @id", P("@n", clean), P("@id", me.Id));
            return new { ok = true, name = clean };
        }

        // ================================================================== groups
        private object Groups(MySqlConnection c, Community.ChatUser me, string latS, string lonS)
        {
            double lat, lon;
            if (!TryCoord(latS, lonS, out lat, out lon)) return Err("Location needed.");
            var dt = Table(c, @"SELECT g.id, g.slug, g.name, g.description, g.place_label, g.latitude, g.longitude, g.radius_mi, g.created_at, g.last_message_at,
                    (SELECT COUNT(*) FROM chat_members m WHERE m.group_id = g.id AND m.removed = 0) AS members,
                    (SELECT COUNT(*) FROM chat_messages x WHERE x.group_id = g.id AND x.deleted = 0 AND x.hidden = 0) AS messages,
                    " + (me == null ? "0" : "(SELECT COUNT(*) FROM chat_members m2 WHERE m2.group_id = g.id AND m2.user_id = @me AND m2.removed = 0)") + @" AS joined,
                    " + (me != null && ChatNotifier.EnsureColumns(c) ? ChatNotifier.UnreadColumnSql : "0") + @" AS unread,
                    (3958.8 * acos(LEAST(1.0, cos(radians(@lat)) * cos(radians(g.latitude)) * cos(radians(g.longitude) - radians(@lon)) + sin(radians(@lat)) * sin(radians(g.latitude))))) AS distance
                    FROM chat_groups g
                    WHERE g.deleted = 0 AND g.hidden = 0
                      AND g.latitude BETWEEN @lat - 0.5 AND @lat + 0.5 AND g.longitude BETWEEN @lon - 0.6 AND @lon + 0.6
                    HAVING distance <= @maxd
                    ORDER BY (distance <= radius_mi + 0.0001) DESC, last_message_at DESC, distance ASC
                    LIMIT 40",
                P("@lat", lat), P("@lon", lon), P("@maxd", Community.DiscoverMiles), P("@me", me == null ? 0 : me.Id));
            var list = dt.Rows.Cast<DataRow>().Select(r => GroupDto(r, lat, lon)).ToList();
            return new { ok = true, groups = list };
        }

        private object GroupDto(DataRow r, double lat, double lon)
        {
            double d = Convert.ToDouble(r["distance"]), radius = Convert.ToDouble(r["radius_mi"]);
            return new
            {
                slug = r["slug"].ToString(),
                name = r["name"].ToString(),
                description = r["description"] == DBNull.Value ? "" : r["description"].ToString(),
                place = r["place_label"] == DBNull.Value ? "" : r["place_label"].ToString(),
                lat = Math.Round(Convert.ToDouble(r["latitude"]), 4),
                lon = Math.Round(Convert.ToDouble(r["longitude"]), 4),
                radius,
                distance = Math.Round(d, 1),
                inside = d <= radius + 0.0001,
                members = Convert.ToInt32(r["members"]),
                messages = Convert.ToInt32(r["messages"]),
                joined = Convert.ToInt32(r["joined"]) > 0,
                unread = Convert.ToInt32(r["unread"]),
                lastMessageAt = Community.Iso(r["last_message_at"]),
                createdAt = Community.Iso(r["created_at"])
            };
        }

        private object Group(MySqlConnection c, Community.ChatUser me, string slug)
        {
            var g = LoadGroup(c, slug);
            if (g == null) return Err("This group doesn't exist or was removed.");
            string role = null; bool removed = false;
            if (me != null)
            {
                using (var cmd = new MySqlCommand("SELECT role, removed FROM chat_members WHERE group_id = @g AND user_id = @u", c))
                {
                    cmd.Parameters.AddWithValue("@g", g.Id); cmd.Parameters.AddWithValue("@u", me.Id);
                    using (var r = cmd.ExecuteReader()) if (r.Read()) { role = r["role"].ToString(); removed = Convert.ToInt32(r["removed"]) == 1; }
                }
            }
            bool isOwner = role == "owner" && !removed;
            object members = null;
            if (isOwner)
            {
                members = Table(c, @"SELECT u.id, u.display_name, m.role, m.joined_at FROM chat_members m JOIN chat_users u ON u.id = m.user_id
                                     WHERE m.group_id = @g AND m.removed = 0 ORDER BY m.role = 'owner' DESC, m.joined_at", P("@g", g.Id))
                    .Rows.Cast<DataRow>().Select(r => new { id = Convert.ToInt32(r["id"]), name = r["display_name"].ToString(), role = r["role"].ToString(), joinedAt = Community.Iso(r["joined_at"]) }).ToList();
            }
            int memberCount = Convert.ToInt32(Scalar(c, "SELECT COUNT(*) FROM chat_members WHERE group_id = @g AND removed = 0", P("@g", g.Id)));
            return new
            {
                ok = true,
                group = new { slug = g.Slug, name = g.Name, description = g.Description, place = g.Place, lat = Math.Round(g.Lat, 4), lon = Math.Round(g.Lon, 4), radius = g.Radius, members = memberCount, createdAt = Community.Iso(g.CreatedAt) },
                me = me == null ? null : new { joined = role != null && !removed, removed, isOwner, notify = role != null && !removed ? SafeGetNotify(c, g.Id, me.Id) : null },
                memberList = members
            };
        }

        private object CreateGroup(MySqlConnection c, Community.ChatUser me, System.Collections.Specialized.NameValueCollection f)
        {
            if (me.Banned) return Err("This account can't create groups.");
            if (string.IsNullOrEmpty(me.Name)) return Err("Choose a display name first.");
            string name = Clean(f["name"], 60), desc = Clean(f["description"], 300), place = Clean(f["place"], 80);
            double lat, lon, radius;
            if (name == null || name.Length < 3) return Err("Give the group a name (3–60 characters).");
            if (!TryCoord(f["lat"], f["lon"], out lat, out lon)) return Err("Pick the neighborhood's centre on the map.");
            if (!double.TryParse(f["radius"], NumberStyles.Float, CultureInfo.InvariantCulture, out radius)) radius = 2;
            radius = Math.Max(Community.MinRadius, Math.Min(Community.MaxRadius, radius));
            if (!RequestGuard.Allow("chatcreate:" + me.Id, 3, TimeSpan.FromDays(1)) || !RequestGuard.Allow("chatcreate-ip:" + ip, 5, TimeSpan.FromDays(1)))
                return Err("You can create up to 3 groups a day.");

            // Friendly link from the name: /community/canyon-box-park-neighbor (adds -2, -3 … if taken)
            string slug = null;
            for (int attempt = 0; attempt < 5 && slug == null; attempt++)
            {
                string s = Community.UniqueSlug(c, name);
                try
                {
                    Exec(c, @"INSERT INTO chat_groups (slug, name, description, place_label, latitude, longitude, radius_mi, created_by, created_at)
                              VALUES (@s, @n, @d, @p, @lat, @lon, @r, @u, UTC_TIMESTAMP())",
                         P("@s", s), P("@n", name), P("@d", desc), P("@p", place), P("@lat", lat), P("@lon", lon), P("@r", radius), P("@u", me.Id));
                    slug = s;
                }
                catch (MySqlException ex) when (ex.Number == 1062) { /* someone just took that link; try the next one */ }
            }
            if (slug == null) return Err("Please try again.");
            long gid = Convert.ToInt64(Scalar(c, "SELECT id FROM chat_groups WHERE slug = @s", P("@s", slug)));
            Exec(c, "INSERT INTO chat_members (group_id, user_id, role, joined_at) VALUES (@g, @u, 'owner', UTC_TIMESTAMP())", P("@g", gid), P("@u", me.Id));
            AdminAuth.Log("Community group created: '" + name + "' (" + slug + ") by user #" + me.Id);
            return new { ok = true, slug, url = Community.GroupUrl(slug) };
        }

        private object Join(MySqlConnection c, Community.ChatUser me, string slug, string latS, string lonS)
        {
            if (me.Banned) return Err("This account can't join groups.");
            if (string.IsNullOrEmpty(me.Name)) return Err("Choose a display name first.");
            var g = LoadGroup(c, slug);
            if (g == null) return Err("This group doesn't exist or was removed.");
            double lat, lon;
            if (!TryCoord(latS, lonS, out lat, out lon)) return new { ok = false, needsLocation = true, message = "Share your location or enter your ZIP code so we can check you're in this neighborhood." };
            double d = Community.Miles(lat, lon, g.Lat, g.Lon);
            if (d > g.Radius + Community.JoinToleranceMiles)
                return Err("This group is for neighbors within " + g.Radius.ToString("0.#", CultureInfo.InvariantCulture) + " mi of " + (string.IsNullOrEmpty(g.Place) ? "its area" : g.Place) +
                           ". You're about " + d.ToString("0.#", CultureInfo.InvariantCulture) + " mi away.");
            int removed = Convert.ToInt32(Scalar(c, "SELECT IFNULL(MAX(removed),0) FROM chat_members WHERE group_id = @g AND user_id = @u", P("@g", g.Id), P("@u", me.Id)));
            if (removed == 1) return Err("You were removed from this group by its organizer.");
            Exec(c, "INSERT IGNORE INTO chat_members (group_id, user_id, role, joined_at) VALUES (@g, @u, 'member', UTC_TIMESTAMP())", P("@g", g.Id), P("@u", me.Id));
            try { ChatNotifier.MarkRead(c, g.Id, me.Id); } catch (Exception ex) { AdminAuth.Log("Chat read mark: " + ex.Message); } // older messages aren't "new" for a new member
            return new { ok = true };
        }

        private object Leave(MySqlConnection c, Community.ChatUser me, string slug)
        {
            var g = LoadGroup(c, slug);
            if (g == null) return Err("Group not found.");
            Exec(c, "DELETE FROM chat_members WHERE group_id = @g AND user_id = @u AND role <> 'owner' AND removed = 0", P("@g", g.Id), P("@u", me.Id));
            return new { ok = true };
        }

        private object RemoveMember(MySqlConnection c, Community.ChatUser me, string slug, string userS)
        {
            var g = LoadGroup(c, slug);
            int uid;
            if (g == null || !int.TryParse(userS, out uid)) return Err("Not found.");
            if (!IsOwner(c, g.Id, me.Id)) return Err("Only the group organizer can remove people.");
            if (uid == me.Id) return Err("You can't remove yourself.");
            int n = Exec(c, "UPDATE chat_members SET removed = 1 WHERE group_id = @g AND user_id = @u AND role <> 'owner'", P("@g", g.Id), P("@u", uid));
            return new { ok = n > 0, message = n > 0 ? "Removed from the group." : "Not found." };
        }

        // ================================================================== messages
        private object Messages(MySqlConnection c, Community.ChatUser me, string slug, string afterS)
        {
            var g = LoadGroup(c, slug);
            if (g == null) return Err("This group doesn't exist or was removed.");
            long after; long.TryParse(afterS, out after);
            bool isOwner = me != null && IsOwner(c, g.Id, me.Id);

            var dt = Table(c, @"SELECT * FROM (
                    SELECT m.id, m.user_id, m.body, m.created_at, m.image_id, m.image_w, m.image_h, m.media_type, m.media_seconds, u.display_name FROM chat_messages m JOIN chat_users u ON u.id = m.user_id
                    WHERE m.group_id = @g AND m.id > @after AND m.deleted = 0 AND m.hidden = 0
                    ORDER BY m.id DESC LIMIT 60) t ORDER BY id ASC", P("@g", g.Id), P("@after", after));
            var msgs = dt.Rows.Cast<DataRow>().Select(r =>
            {
                int uid = Convert.ToInt32(r["user_id"]);
                bool mine = me != null && uid == me.Id;
                return new
                {
                    id = Convert.ToInt64(r["id"]),
                    name = r["display_name"].ToString(),
                    body = r["body"].ToString(),
                    at = Community.Iso(r["created_at"]),
                    mine,
                    canDelete = mine || isOwner,
                    userId = isOwner ? (int?)uid : null,
                    // kind: "photo", "gif" (full = the animation), "video" (full = the video file, thumb = its preview picture)
                    // or "voice" (full = the sound file, .m4a; thumb = a "voice message" picture for older app versions)
                    image = r["image_id"] == DBNull.Value ? null : new
                    {
                        kind = r["media_type"] == DBNull.Value ? "photo" : r["media_type"].ToString(),
                        thumb = "/CommunityImage.ashx?s=t&id=" + HttpUtility.UrlEncode(r["image_id"].ToString()),
                        full = "/CommunityImage.ashx?s=f&id=" + HttpUtility.UrlEncode(r["image_id"].ToString()),
                        w = r["image_w"] == DBNull.Value ? 0 : Convert.ToInt32(r["image_w"]),
                        h = r["image_h"] == DBNull.Value ? 0 : Convert.ToInt32(r["image_h"]),
                        seconds = r["media_seconds"] == DBNull.Value ? 0 : Convert.ToInt32(r["media_seconds"])
                    }
                };
            }).ToList();

            // The member has now seen this group's messages (Chat tab badge / no notification for them)
            if (me != null) { try { ChatNotifier.MarkRead(c, g.Id, me.Id); } catch (Exception ex) { AdminAuth.Log("Chat read mark: " + ex.Message); } }

            // ids removed recently, so open chats drop them
            var removed = Table(c, @"SELECT id FROM chat_messages WHERE group_id = @g AND (deleted = 1 OR hidden = 1)
                                     AND IFNULL(deleted_at, created_at) >= DATE_SUB(UTC_TIMESTAMP(), INTERVAL 15 MINUTE)", P("@g", g.Id))
                .Rows.Cast<DataRow>().Select(r => Convert.ToInt64(r["id"])).ToList();
            var typing = ChatTyping.Who(g.Id, me == null ? 0 : me.Id);
            return new { ok = true, messages = msgs, removed, typing };
        }

        /// <param name="kindHint">"voice" from the phone apps' microphone button (only picks the rate limit; the file decides what it is)</param>
        private object Post(MySqlConnection c, Community.ChatUser me, string slug, string body, HttpPostedFile photo, HttpPostedFile poster, string kindHint = null)
        {
            if (me.Banned) return Err("This account can't post.");
            var g = LoadGroup(c, slug);
            if (g == null) return Err("This group doesn't exist or was removed.");
            int member = Convert.ToInt32(Scalar(c, "SELECT COUNT(*) FROM chat_members WHERE group_id = @g AND user_id = @u AND removed = 0", P("@g", g.Id), P("@u", me.Id)));
            if (member == 0) return Err("Join the group to post.");

            bool hasPhoto = photo != null && photo.ContentLength > 0;
            body = ControlRx.Replace((body ?? "").Replace("\r\n", "\n"), "").Trim();
            body = Regex.Replace(body, @"\n{3,}", "\n\n");
            if (body.Length == 0 && !hasPhoto) return Err("Write a message, or add a photo, video or voice message.");
            if (body.Length > Community.MaxMessageLength) return Err("Messages can be up to " + Community.MaxMessageLength + " characters.");
            if (!RequestGuard.Allow("chatpost:" + me.Id, 8, TimeSpan.FromMinutes(1)) || !RequestGuard.Allow("chatpost-h:" + me.Id, 120, TimeSpan.FromHours(1)))
                return Err("You're sending messages very fast. Please wait a moment.");
            if (!hasPhoto)
            {
                int dupes = Convert.ToInt32(Scalar(c, @"SELECT COUNT(*) FROM chat_messages WHERE user_id = @u AND body = @b AND image_id IS NULL AND created_at >= DATE_SUB(UTC_TIMESTAMP(), INTERVAL 2 MINUTE)",
                                                  P("@u", me.Id), P("@b", body)));
                if (dupes > 0) return Err("You just posted that.");
            }

            CommunityImages.Saved img = null;
            if (hasPhoto)
            {
                // What it really is (from the file's first bytes): photo, animated GIF or video
                string kind = CommunityMedia.Sniff(photo.InputStream);
                if (kind == "gif" && !CommunityMedia.IsAnimatedGif(photo.InputStream)) kind = null; // a still GIF is a photo
                string imgError;
                if (kind == "wav" && kindHint == "voice")
                {
                    // Voice message recorded on the website
                    if (!RequestGuard.Allow("chatvoice:" + me.Id, 30, TimeSpan.FromHours(1)) || !RequestGuard.Allow("chatvoice-d:" + me.Id, 120, TimeSpan.FromDays(1)))
                        return Err("You've sent a lot of voice messages. Please try again later.");
                    img = CommunityMedia.SaveWav(photo.InputStream, photo.ContentLength, out imgError);
                }
                else if ((kind == "mp4" || kind == "webm") && kindHint == "voice")
                {
                    if (!RequestGuard.Allow("chatvoice:" + me.Id, 30, TimeSpan.FromHours(1)) || !RequestGuard.Allow("chatvoice-d:" + me.Id, 120, TimeSpan.FromDays(1)))
                        return Err("You've sent a lot of voice messages. Please try again later.");
                    if (photo.ContentLength > CommunityMedia.MaxVoiceBytes) return Err("That voice message is too large.");
                    img = CommunityMedia.SaveVideo(photo.InputStream, photo.ContentLength, kind, null, out imgError);
                    if (img != null && img.Kind != "voice") { CommunityImages.Delete(img.Id); img = null; imgError = "That isn't a voice message."; }
                }
                else if (kind == "mp4" || kind == "webm")
                {
                    if (!RequestGuard.Allow("chatvideo:" + me.Id, 6, TimeSpan.FromHours(1)) || !RequestGuard.Allow("chatvideo-d:" + me.Id, 15, TimeSpan.FromDays(1)))
                        return Err("You've shared a lot of videos. Please try again later.");
                    img = CommunityMedia.SaveVideo(photo.InputStream, photo.ContentLength, kind, poster != null && poster.ContentLength > 0 ? poster.InputStream : null, out imgError);
                }
                else
                {
                    if (!RequestGuard.Allow("chatphoto:" + me.Id, 10, TimeSpan.FromHours(1)) || !RequestGuard.Allow("chatphoto-d:" + me.Id, 30, TimeSpan.FromDays(1)))
                        return Err("You've shared a lot of photos. Please try again later.");
                    if (kind == "gif") img = CommunityMedia.SaveGif(photo.InputStream, photo.ContentLength, out imgError);
                    else
                    {
                        if (photo.ContentLength > CommunityImages.MaxUploadBytes) return Err("That photo is too large. Please choose one under 3.5 MB.");
                        img = CommunityImages.Save(photo.InputStream, out imgError);
                    }
                }
                if (img == null) return Err(imgError);
            }

            try
            {
                Exec(c, "INSERT INTO chat_messages (group_id, user_id, body, created_at, image_id, image_w, image_h, media_type, media_seconds) VALUES (@g, @u, @b, UTC_TIMESTAMP(), @i, @w, @h, @mt, @ms)",
                     P("@g", g.Id), P("@u", me.Id), P("@b", body), P("@i", img == null ? null : img.Id), P("@w", img == null ? (object)null : img.Width), P("@h", img == null ? (object)null : img.Height),
                     P("@mt", img == null || img.Kind == "photo" ? null : img.Kind), P("@ms", img == null || img.Seconds <= 0 ? (object)null : img.Seconds));
            }
            catch
            {
                if (img != null) CommunityImages.Delete(img.Id); // don't leave orphan files
                throw;
            }
            Exec(c, "UPDATE chat_groups SET last_message_at = UTC_TIMESTAMP() WHERE id = @g", P("@g", g.Id));
            ChatTyping.Clear(g.Id, me.Id); // stopped typing: the message is here
            try { ChatNotifier.MarkRead(c, g.Id, me.Id); } catch { } // your own message isn't unread for you
            ChatNotifier.QueueNewMessage(g.Id, me.Id, me.Name, body, img == null ? null : img.Kind); // phone notifications for the other members
            return new { ok = true };
        }

        /// <summary>"I'm typing" ping from a chat screen (sent at most every few seconds while typing). Members only.</summary>
        private object Typing(MySqlConnection c, Community.ChatUser me, string slug)
        {
            if (me.Banned || string.IsNullOrEmpty(me.Name)) return new { ok = true };
            if (!RequestGuard.Allow("chattyping:" + me.Id, 40, TimeSpan.FromMinutes(1))) return new { ok = true };
            var g = LoadGroup(c, slug);
            if (g == null) return Err("Group not found.");
            int member = Convert.ToInt32(Scalar(c, "SELECT COUNT(*) FROM chat_members WHERE group_id = @g AND user_id = @u AND removed = 0", P("@g", g.Id), P("@u", me.Id)));
            if (member > 0) ChatTyping.Set(g.Id, me.Id, me.Name);
            return new { ok = true };
        }

        /// <summary>The bell switch in a group: phone notifications for new messages on/off (per person, per group).</summary>
        private object SetNotify(MySqlConnection c, Community.ChatUser me, string slug, string onS)
        {
            var g = LoadGroup(c, slug);
            if (g == null) return Err("This group doesn't exist or was removed.");
            bool on = onS == "1" || "true".Equals(onS, StringComparison.OrdinalIgnoreCase);
            if (!ChatNotifier.SetNotify(c, g.Id, me.Id, on)) return Err("Join the group first.");
            return new { ok = true, notify = on, message = on ? "Notifications are on for " + g.Name + "." : "Notifications are off for " + g.Name + "." };
        }

        private static bool? SafeGetNotify(MySqlConnection c, long groupId, int userId)
        {
            try { return ChatNotifier.GetNotify(c, groupId, userId); } catch { return null; }
        }

        private object DeleteMessage(MySqlConnection c, Community.ChatUser me, string idS)
        {
            long id;
            if (!long.TryParse(idS, out id)) return Err("Not found.");
            int authorId = 0, groupId = 0; string imageId = null;
            using (var cmd = new MySqlCommand("SELECT user_id, group_id, image_id FROM chat_messages WHERE id = @id AND deleted = 0", c))
            {
                cmd.Parameters.AddWithValue("@id", id);
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read()) return Err("Not found.");
                    authorId = Convert.ToInt32(r["user_id"]); groupId = Convert.ToInt32(r["group_id"]);
                    imageId = r["image_id"] == DBNull.Value ? null : r["image_id"].ToString();
                }
            }
            string by = authorId == me.Id ? "author" : (IsOwner(c, groupId, me.Id) ? "organizer" : null);
            if (by == null) return Err("You can only delete your own messages.");
            Exec(c, "UPDATE chat_messages SET deleted = 1, deleted_at = UTC_TIMESTAMP(), deleted_by = @by WHERE id = @id", P("@by", by), P("@id", id));
            if (imageId != null) { CommunityImages.Delete(imageId); CommunityImageHandler.Forget(imageId); }
            return new { ok = true };
        }

        private object Report(MySqlConnection c, Community.ChatUser me, string idS, string reason)
        {
            long id;
            if (!long.TryParse(idS, out id)) return Err("Not found.");
            if (!RequestGuard.Allow("chatreport:" + me.Id, 20, TimeSpan.FromHours(1))) return Err("Too many reports. Try again later.");
            int added = Exec(c, "INSERT IGNORE INTO chat_reports (message_id, user_id, reason, created_at) VALUES (@m, @u, @r, UTC_TIMESTAMP())",
                             P("@m", id), P("@u", me.Id), P("@r", Clean(reason, 200)));
            if (added > 0)
            {
                Exec(c, "UPDATE chat_messages SET report_count = report_count + 1 WHERE id = @m", P("@m", id));
                int hiddenNow = Exec(c, "UPDATE chat_messages SET hidden = 1, deleted_at = UTC_TIMESTAMP() WHERE id = @m AND report_count >= @n AND hidden = 0", P("@m", id), P("@n", Community.ReportsToHide));
                if (hiddenNow > 0) CommunityImageHandler.Forget(Convert.ToString(Scalar(c, "SELECT image_id FROM chat_messages WHERE id = @m", P("@m", id))));
            }
            return new { ok = true, message = "Thanks. The organizer and site admin will review it." };
        }

        // ================================================================== helpers
        private class GroupRow { public long Id; public string Slug, Name, Description, Place; public double Lat, Lon, Radius; public object CreatedAt; }

        private GroupRow LoadGroup(MySqlConnection c, string slug)
        {
            slug = (slug ?? "").Trim().ToLowerInvariant();
            if (slug.Length == 0 || slug.Length > 80 || !Community.SlugRx.IsMatch(slug)) return null;
            using (var cmd = new MySqlCommand(@"SELECT id, slug, name, description, place_label, latitude, longitude, radius_mi, created_at FROM chat_groups
                                                WHERE (slug = @s OR slug_old = @s) AND deleted = 0 AND hidden = 0 ORDER BY (slug = @s) DESC LIMIT 1", c))
            {
                cmd.Parameters.AddWithValue("@s", slug);
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read()) return null;
                    return new GroupRow
                    {
                        Id = Convert.ToInt64(r["id"]), Slug = r["slug"].ToString(), Name = r["name"].ToString(),
                        Description = r["description"] == DBNull.Value ? "" : r["description"].ToString(),
                        Place = r["place_label"] == DBNull.Value ? "" : r["place_label"].ToString(),
                        Lat = Convert.ToDouble(r["latitude"]), Lon = Convert.ToDouble(r["longitude"]), Radius = Convert.ToDouble(r["radius_mi"]),
                        CreatedAt = r["created_at"]
                    };
                }
            }
        }

        private bool IsOwner(MySqlConnection c, long groupId, int userId)
        {
            return Convert.ToInt32(Scalar(c, "SELECT COUNT(*) FROM chat_members WHERE group_id = @g AND user_id = @u AND role = 'owner' AND removed = 0", P("@g", groupId), P("@u", userId))) > 0;
        }

        private static object NeedUser(Community.ChatUser me)
        {
            if (me == null) return new { ok = false, needsSignIn = true, message = "Please sign in first." };
            return null;
        }

        private static string CleanName(string name)
        {
            name = Regex.Replace((name ?? "").Trim(), @"\s+", " ");
            return NameRx.IsMatch(name) ? name : null;
        }

        private static string Clean(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = ControlRx.Replace(s, "").Trim();
            s = Regex.Replace(s, @"\s+", " ");
            return s.Length > max ? s.Substring(0, max) : s;
        }

        private static bool TryCoord(string latS, string lonS, out double lat, out double lon)
        {
            lon = 0;
            if (!double.TryParse(latS, NumberStyles.Float, CultureInfo.InvariantCulture, out lat)) return false;
            if (!double.TryParse(lonS, NumberStyles.Float, CultureInfo.InvariantCulture, out lon)) return false;
            return lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180 && !(lat == 0 && lon == 0);
        }

        private static object Err(string message) => new { ok = false, message };

        private void Fail(int status, string message)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.Write(JsonConvert.SerializeObject(new { ok = false, message }));
        }

        private static bool SameOrigin(HttpRequest req)
        {
            string origin = req.Headers["Origin"] ?? req.Headers["Referer"];
            if (string.IsNullOrEmpty(origin)) return false;
            Uri u;
            return Uri.TryCreate(origin, UriKind.Absolute, out u) && string.Equals(u.Host, req.Url.Host, StringComparison.OrdinalIgnoreCase);
        }

        private static MySqlParameter P(string n, object v) => new MySqlParameter(n, v ?? DBNull.Value);

        private static int Exec(MySqlConnection c, string sql, params MySqlParameter[] ps)
        {
            using (var cmd = new MySqlCommand(sql, c)) { cmd.Parameters.AddRange(ps); return cmd.ExecuteNonQuery(); }
        }

        private static object Scalar(MySqlConnection c, string sql, params MySqlParameter[] ps)
        {
            using (var cmd = new MySqlCommand(sql, c)) { cmd.Parameters.AddRange(ps); return cmd.ExecuteScalar(); }
        }

        private static DataTable Table(MySqlConnection c, string sql, params MySqlParameter[] ps)
        {
            using (var cmd = new MySqlCommand(sql, c))
            {
                cmd.Parameters.AddRange(ps);
                using (var da = new MySqlDataAdapter(cmd)) { var dt = new DataTable(); da.Fill(dt); return dt; }
            }
        }
    }
}
