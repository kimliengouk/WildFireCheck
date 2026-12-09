using System;
using System.Collections.Concurrent;
using System.Configuration;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web;

namespace WildFireCheck
{
    /// <summary>
    /// Application-level protection against floods, scrapers and vulnerability scanners.
    ///
    ///  • Per-IP rate limits for dynamic requests (pages, postbacks, handlers). Static files are skipped.
    ///      - burst:   Guard:BurstPer10s   requests per 10 seconds   (default 40)
    ///      - minute:  Guard:PerMinute     requests per minute       (default 150)
    ///      - POSTs:   Guard:PostsPerMinute POST requests per minute (default 60)
    ///    Over the limit → HTTP 429 + Retry-After. Sustained offenders (over the limit in 5 separate 10-second
    ///    periods within 10 minutes) are banned for Guard:BanMinutes (default 15). A person briefly over the limit is not banned.
    ///  • Known scanner paths (wp-login.php, .env, .git, phpmyadmin, …) get an instant 404 and count as a strike.
    ///  • Signed-in admins and local requests (Visual Studio) are never limited.
    ///  • Allow(key, limit, window) gives fine-grained limits for forms (subscribe, verify, comments…).
    ///
    /// Everything is in memory (per server), costs microseconds per request, and resets on app restart.
    /// This protects the application and database; for large network floods, put Cloudflare (free plan) in front.
    /// </summary>
    public static class RequestGuard
    {
        // ------------------------------------------------------------------ settings
        private static int Setting(string key, int fallback)
        {
            int v;
            return int.TryParse(ConfigurationManager.AppSettings[key], out v) && v > 0 ? v : fallback;
        }
        private static readonly bool Enabled = !"false".Equals(ConfigurationManager.AppSettings["Guard:Enabled"], StringComparison.OrdinalIgnoreCase);
        private static readonly int BurstPer10s = Setting("Guard:BurstPer10s", 40);
        private static readonly int PerMinute = Setting("Guard:PerMinute", 150);
        private static readonly int PostsPerMinute = Setting("Guard:PostsPerMinute", 60);
        private static readonly int BanMinutes = Setting("Guard:BanMinutes", 15);
        private const int StrikesForBan = 5;
        private const int MaxTrackedKeys = 100000;

        /// <summary>
        /// "false" (default): use the direct connection IP only — forwarded headers can be faked.
        /// "cloudflare": trust CF-Connecting-IP.  "true": trust the first X-Forwarded-For entry (behind your own proxy/load balancer).
        /// </summary>
        private static readonly string TrustProxy = (ConfigurationManager.AppSettings["TrustProxyHeaders"] ?? "false").Trim().ToLowerInvariant();

        private static readonly Regex StaticRx = new Regex(@"\.(css|js|map|png|jpe?g|gif|svg|ico|webp|avif|woff2?|ttf|eot|txt|xml|webmanifest|json)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ScannerRx = new Regex(
            @"(wp-(admin|login|content|includes)|xmlrpc\.php|\.php\d?(\b|$)|/\.env|/\.git|/\.svn|/\.aws|/\.ds_store|phpmyadmin|pma/|cgi-bin|/vendor/|/actuator|server-status|/owa/|/boaform|/HNAP1|\.(sql|bak|old|swp|tar|gz|7z|rar)(\?|$)|/config\.json|/(backup|db|database)\.zip)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // ------------------------------------------------------------------ state
        private class Window { public long Start; public int Count; }
        private class Client
        {
            public Window Burst = new Window(), Minute = new Window(), Posts = new Window();
            public int Strikes; public long StrikeWindowStart; public long LastStrike; public long BannedUntil; public long LastSeen;
        }
        private static readonly ConcurrentDictionary<string, Client> _clients = new ConcurrentDictionary<string, Client>();
        private static readonly ConcurrentDictionary<string, Window> _keys = new ConcurrentDictionary<string, Window>();
        private static long _lastSweep = 0;

        private static long Now => DateTime.UtcNow.Ticks;

        // ------------------------------------------------------------------ client IP (single source of truth)
        public static string ClientIp(HttpRequest req)
        {
            string ip = null;
            if (TrustProxy == "cloudflare") ip = req.Headers["CF-Connecting-IP"];
            else if (TrustProxy == "true")
            {
                string xff = req.Headers["X-Forwarded-For"];
                if (!string.IsNullOrWhiteSpace(xff)) ip = xff.Split(',')[0].Trim();
            }
            if (string.IsNullOrWhiteSpace(ip)) ip = req.UserHostAddress;
            ip = (ip ?? "").Trim();
            return ip.Length > 64 ? ip.Substring(0, 64) : ip;
        }

        /// <summary>
        /// True when the request carries a valid admin sign-in (the .WFCADMIN cookie). Works before ASP.NET has read the
        /// sign-in (BeginRequest), so a signed-in admin is never blocked by a ban or by the crawler protection.
        /// </summary>
        public static bool IsSignedInAdmin(HttpContext ctx)
        {
            object cached = ctx.Items["wfc:isAdmin"];
            if (cached is bool) return (bool)cached;
            bool ok = false;
            try
            {
                var ck = ctx.Request.Cookies[System.Web.Security.FormsAuthentication.FormsCookieName];
                if (ck != null && !string.IsNullOrEmpty(ck.Value))
                {
                    var t = System.Web.Security.FormsAuthentication.Decrypt(ck.Value);
                    ok = t != null && !t.Expired;
                }
            }
            catch { ok = false; } // tampered or old cookie
            ctx.Items["wfc:isAdmin"] = ok;
            return ok;
        }

        /// <summary>The admin area: its own sign-in lockout protects it, and admins must always be able to reach it.</summary>
        public static bool IsAdminPath(string path) => (path ?? "").StartsWith("/Admin/", StringComparison.OrdinalIgnoreCase) || string.Equals(path, "/Admin", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Who the rate limits count: the IP address, plus the chat sign-in (website cookie or phone-app token) when there is one.
        /// So people behind one internet connection (a household, office or school, the phone app on home Wi-Fi) each get their own
        /// allowance instead of sharing one. The IP as a whole still has a ceiling (IpTotalFactor × the limits).
        /// </summary>
        public static string RateKey(HttpRequest req)
        {
            string ip = ClientIp(req);
            string who = null;
            string h = req.Headers["Authorization"];
            if (!string.IsNullOrEmpty(h) && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) who = h.Substring(7).Trim();
            if (string.IsNullOrEmpty(who)) { var ck = req.Cookies["wfc_chat"]; if (ck != null) who = ck.Value; }
            if (string.IsNullOrEmpty(who) || who.Length < 16 || who.Length > 200) return ip;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(who));
                return ip + "|" + BitConverter.ToString(hash, 0, 6).Replace("-", "");
            }
        }

        private const int IpTotalFactor = 4;

        // ------------------------------------------------------------------ pipeline hooks (called from Global.asax)
        /// <summary>Very early, cheap check: block scanner paths and banned IPs. Returns true if the request was ended.</summary>
        public static bool OnBeginRequest(HttpContext ctx)
        {
            if (!Enabled) return false;
            var req = ctx.Request;
            string path = req.Path ?? "";

            if (ScannerRx.IsMatch(path))
            {
                if (!req.IsLocal) Strike(ClientIp(req), "scanner path " + path);
                End(ctx, 404, null, "Not found");
                return true;
            }
            if (req.IsLocal) return false;
            if (IsAdminPath(path) || IsSignedInAdmin(ctx)) return false; // admins are never locked out of the admin panel

            Client c;
            string key = RateKey(req), ip = ClientIp(req);
            if ((_clients.TryGetValue(key, out c) && c.BannedUntil > Now) || (key != ip && _clients.TryGetValue(ip, out c) && c.BannedUntil > Now))
            {
                End(ctx, 429, (int)Math.Ceiling(TimeSpan.FromTicks(c.BannedUntil - Now).TotalSeconds), "Too many requests. Please try again later.");
                return true;
            }
            return false;
        }

        /// <summary>Rate limit dynamic requests (after authentication so admins can be exempted). Returns true if blocked.</summary>
        public static bool OnPostAuthenticate(HttpContext ctx)
        {
            if (!Enabled) return false;
            var req = ctx.Request;
            if (req.IsLocal) return false;
            if (StaticRx.IsMatch(req.Path ?? "")) return false;
            if (ctx.User != null && ctx.User.Identity.IsAuthenticated) return false; // signed-in admin
            if (IsAdminPath(req.Path)) return false; // admin sign-in page has its own lockout

            string ip = ClientIp(req), key = RateKey(req);
            long now = Now;
            Sweep(now);
            if (_clients.Count > MaxTrackedKeys) _clients.Clear(); // memory safety valve under massive spoofed floods

            bool isPost = req.HttpMethod == "POST";
            int retry = 0;
            string struck = key;
            // This person / device
            var c = _clients.GetOrAdd(key, k => new Client());
            lock (c)
            {
                c.LastSeen = now;
                if (c.BannedUntil > now) retry = (int)Math.Ceiling(TimeSpan.FromTicks(c.BannedUntil - now).TotalSeconds);
                else if (!Hit(c.Burst, now, TimeSpan.FromSeconds(10), BurstPer10s)) retry = 10;
                else if (!Hit(c.Minute, now, TimeSpan.FromMinutes(1), PerMinute)) retry = 60;
                else if (isPost && !Hit(c.Posts, now, TimeSpan.FromMinutes(1), PostsPerMinute)) retry = 60;
            }
            // The whole internet connection (several signed-in people share it): a higher ceiling
            if (retry == 0 && key != ip)
            {
                var all = _clients.GetOrAdd(ip, k => new Client());
                lock (all)
                {
                    all.LastSeen = now;
                    if (all.BannedUntil > now) retry = (int)Math.Ceiling(TimeSpan.FromTicks(all.BannedUntil - now).TotalSeconds);
                    else if (!Hit(all.Burst, now, TimeSpan.FromSeconds(10), BurstPer10s * IpTotalFactor)) retry = 10;
                    else if (!Hit(all.Minute, now, TimeSpan.FromMinutes(1), PerMinute * IpTotalFactor)) retry = 60;
                }
                if (retry > 0) struck = ip;
            }
            if (retry > 0)
            {
                Strike(struck, "rate limit " + req.HttpMethod + " " + req.Path, true);
                End(ctx, 429, retry, "Too many requests. Please slow down and try again in a minute.");
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ fine-grained limits for forms / actions
        /// <summary>
        /// Returns false when <paramref name="key"/> has been used more than <paramref name="limit"/> times within <paramref name="window"/>.
        /// Example: RequestGuard.Allow("subscribe:" + ip, 3, TimeSpan.FromHours(1))
        /// </summary>
        public static bool Allow(string key, int limit, TimeSpan window)
        {
            if (!Enabled) return true;
            long now = Now;
            Sweep(now);
            if (_keys.Count > MaxTrackedKeys) _keys.Clear();
            var w = _keys.GetOrAdd(key, k => new Window());
            lock (w) return Hit(w, now, window, limit);
        }

        // ------------------------------------------------------------------ helpers
        // Fixed window counter: cheap and good enough for abuse protection.
        private static bool Hit(Window w, long now, TimeSpan size, int limit)
        {
            if (now - w.Start >= size.Ticks) { w.Start = now; w.Count = 0; }
            w.Count++;
            return w.Count <= limit;
        }

        /// <param name="throttled">true for rate-limit hits: count at most one strike per 10 seconds, so only
        /// sustained abuse leads to a ban. Scanner probes count every time.</param>
        private static void Strike(string ip, string reason, bool throttled = false)
        {
            if (string.IsNullOrEmpty(ip)) return;
            long now = Now;
            var c = _clients.GetOrAdd(ip, k => new Client());
            bool banned = false;
            lock (c)
            {
                if (now - c.StrikeWindowStart > TimeSpan.FromMinutes(10).Ticks) { c.StrikeWindowStart = now; c.Strikes = 0; }
                if (throttled && now - c.LastStrike < TimeSpan.FromSeconds(10).Ticks) return;
                c.LastStrike = now;
                c.Strikes++;
                if (c.Strikes >= StrikesForBan && c.BannedUntil <= now)
                {
                    c.BannedUntil = now + TimeSpan.FromMinutes(BanMinutes).Ticks;
                    banned = true;
                }
            }
            if (banned) Log("BANNED " + ip + " for " + BanMinutes + " min (" + reason + ")");
        }

        private static void Sweep(long now)
        {
            long last = Interlocked.Read(ref _lastSweep);
            if (now - last < TimeSpan.FromMinutes(2).Ticks) return;
            if (Interlocked.CompareExchange(ref _lastSweep, now, last) != last) return;
            long staleClient = now - TimeSpan.FromMinutes(30).Ticks;
            foreach (var kv in _clients)
                if (kv.Value.LastSeen < staleClient && kv.Value.BannedUntil < now) { Client gone; _clients.TryRemove(kv.Key, out gone); }
            long staleKey = now - TimeSpan.FromHours(25).Ticks;
            foreach (var kv in _keys)
                if (kv.Value.Start < staleKey) { Window gone; _keys.TryRemove(kv.Key, out gone); }
        }

        private static void End(HttpContext ctx, int status, int? retryAfter, string message)
        {
            var res = ctx.Response;
            try
            {
                res.Clear();
                res.StatusCode = status;
                res.TrySkipIisCustomErrors = true;
                res.ContentType = "text/plain";
                res.Cache.SetCacheability(HttpCacheability.NoCache);
                if (retryAfter.HasValue) res.AddHeader("Retry-After", retryAfter.Value.ToString());
                res.Write(message);
            }
            catch { }
            ctx.ApplicationInstance.CompleteRequest();
        }

        private static long _lastLogTicks = 0;
        private static int _logCount = 0;
        public static void Log(string message)
        {
            try
            {
                // never let logging itself become a disk-filling attack: max ~200 lines per hour
                long now = Now;
                if (now - Interlocked.Read(ref _lastLogTicks) > TimeSpan.FromHours(1).Ticks) { Interlocked.Exchange(ref _lastLogTicks, now); Interlocked.Exchange(ref _logCount, 0); }
                if (Interlocked.Increment(ref _logCount) > 200) return;
                string path = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "security_log.txt");
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
            }
            catch { }
        }
    }
}
