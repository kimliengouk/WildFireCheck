using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace WildFireCheck
{
    /// <summary>
    /// Keeps crawlers, scrapers and scanners off the site. Only the search engines chosen in Admin → Settings →
    /// "Search engines &amp; crawlers" may crawl (Google and Bing by default).
    ///
    /// How a request is judged (runs for EVERY request, including .html pages and images, see CrawlerGuardModule):
    ///   1. "Always allow" IPs / words → let through.
    ///   2. Blocked IPs or ranges → 403.
    ///   3. An allowed search engine (Googlebot, Bingbot …) → let through, but only if its IP really belongs to
    ///      Google / Microsoft (reverse + forward DNS check), so a scraper can't pretend to be Googlebot.
    ///   4. Anything that identifies itself as a bot, crawler, script or scanner (curl, python, HeadlessChrome,
    ///      GPTBot, AhrefsBot …), or sends no user agent at all → 403.
    ///   5. Scrapers that pretend to be a normal browser: more than N pages a minute from one IP → blocked for 15 minutes.
    /// Normal visitors and the iPhone / Android apps are never affected (they don't identify as bots).
    ///
    /// robots.txt is generated from the same settings: the allowed search engines may crawl, everyone else is told "Disallow: /".
    /// </summary>
    public static class CrawlerGuard
    {
        // ------------------------------------------------------------------ catalog of crawlers people may allow
        public class BotType
        {
            public string Id, Label, Help;
            public Regex Agent;
            public string[] DnsSuffixes;    // null = can't be verified by DNS (allowed by user agent only)
            public string[] RobotsTokens;   // names used in robots.txt
        }

        private static Regex Rx(string p) => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static readonly BotType[] Catalog =
        {
            new BotType { Id = "google", Label = "Google", Help = "Google Search, Images, News, Search Console",
                Agent = Rx(@"Googlebot|Google-InspectionTool|GoogleOther|Storebot-Google|AdsBot-Google|Mediapartners-Google|APIs-Google|Google-Site-Verification|Google Favicon|FeedFetcher-Google|Google-Read-Aloud"),
                DnsSuffixes = new[] { ".googlebot.com", ".google.com" },
                RobotsTokens = new[] { "Googlebot", "Google-InspectionTool", "GoogleOther", "Storebot-Google", "AdsBot-Google", "Mediapartners-Google" } },
            new BotType { Id = "bing", Label = "Bing", Help = "Bing, also used by Yahoo, DuckDuckGo results and Copilot",
                Agent = Rx(@"bingbot|BingPreview|msnbot|adidxbot"),
                DnsSuffixes = new[] { ".search.msn.com" },
                RobotsTokens = new[] { "Bingbot", "msnbot", "BingPreview", "adidxbot" } },
            new BotType { Id = "apple", Label = "Apple", Help = "Siri and Spotlight suggestions",
                Agent = Rx(@"Applebot"), DnsSuffixes = new[] { ".applebot.apple.com" }, RobotsTokens = new[] { "Applebot" } },
            new BotType { Id = "duckduckgo", Label = "DuckDuckGo", Help = "DuckDuckBot (checked by user agent only)",
                Agent = Rx(@"DuckDuckBot|DuckAssistBot"), DnsSuffixes = null, RobotsTokens = new[] { "DuckDuckBot" } },
            new BotType { Id = "yandex", Label = "Yandex", Help = "Russian search engine",
                Agent = Rx(@"YandexBot|YandexImages|YandexMobileBot"), DnsSuffixes = new[] { ".yandex.ru", ".yandex.net", ".yandex.com" }, RobotsTokens = new[] { "Yandex" } },
            new BotType { Id = "baidu", Label = "Baidu", Help = "Chinese search engine",
                Agent = Rx(@"Baiduspider"), DnsSuffixes = new[] { ".baidu.com", ".baidu.jp" }, RobotsTokens = new[] { "Baiduspider" } },
            new BotType { Id = "previews", Label = "Link previews", Help = "The title and picture shown when someone shares a link in Facebook, iMessage, WhatsApp, X, LinkedIn, Slack, Discord, Telegram",
                Agent = Rx(@"facebookexternalhit|Facebot|meta-externalfetcher|Twitterbot|LinkedInBot|Slackbot|WhatsApp|TelegramBot|Discordbot|Pinterestbot|redditbot|SkypeUriPreview|Iframely|Embedly|vkShare|Viber"),
                DnsSuffixes = null, RobotsTokens = new[] { "facebookexternalhit", "Twitterbot", "LinkedInBot", "Slackbot", "WhatsApp", "TelegramBot", "Discordbot" } },
            new BotType { Id = "uptime", Label = "Uptime monitors", Help = "UptimeRobot, Pingdom, StatusCake, Better Stack, Site24x7",
                Agent = Rx(@"UptimeRobot|Pingdom|StatusCake|Better ?Uptime|Better ?Stack|Site24x7|Uptime-Kuma|Freshping|HetrixTools"),
                DnsSuffixes = null, RobotsTokens = new string[0] },
        };

        /// <summary>
        /// Anything that says it is a bot, crawler, script, scanner or headless browser.
        /// Real browsers never put a web address, "bot", "crawler" or a programming library in their user agent.
        /// </summary>
        private static readonly Regex BotAgentRx = Rx(
            @"[a-z]bot\b|\bbot\b|bot[/_\-;)]|robot|crawl|spider|slurp|scrap|https?://|www\.|@|" +
            @"curl|wget|python|httpx|aiohttp|scrapy|requests/|urllib|libwww|lwp-|perl|php/|ruby|java/|jakarta|apache-httpclient|" +
            @"go-http|\bgo/|node-fetch|node\.js|axios|undici|got \(|deno/|postman|insomnia|httpie|powershell|winhttp|" +
            @"headless|phantomjs|puppeteer|playwright|selenium|webdriver|chrome-lighthouse|lighthouse|pagespeed|gtmetrix|" +
            @"httrack|nutch|heritrix|wget|zgrab|masscan|nmap|nikto|sqlmap|nuclei|acunetix|netsparker|burp|wpscan|dirbuster|gobuster|ffuf|" +
            @"censys|shodan|expanse|internet-measurement|leakix|netcraft|" +
            @"semrush|ahrefs|mj12|dotbot|petalbot|bytespider|seznam|sogou|screaming frog|seokicks|serpstat|dataforseo|megaindex|blexbot|" +
            @"gptbot|chatgpt|oai-searchbot|claude|anthropic|ccbot|perplexity|cohere|diffbot|amazonbot|meta-externalagent|youbot|" +
            @"facebookexternalhit|ia_archiver|archive\.org|preview|fetch|monitor|uptime|statuscake|pingdom|check_http|zabbix|nagios");

        /// <summary>Phone models with "bot" in the name (Cubot) are real browsers.</summary>
        private static readonly Regex FalsePositiveRx = Rx(@"\bCUBOT\b");

        private static readonly Regex PageRx = new Regex(@"(\.(html?|aspx)$)|(/[^./]*$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Always let through: SSL certificate checks, email open/click tracking (Gmail's image proxy etc.)
        // and unsubscribe links (mail providers' one-click Unsubscribe button posts to it from their servers)
        private static readonly string[] ExemptPrefixes = { "/.well-known/", "/EmailTrack.ashx", "/Unsubscribe" };

        // ------------------------------------------------------------------ settings (Admin → Settings)
        public const string KEnabled = "Bots:Enabled", KAllowed = "Bots:Allowed", KVerify = "Bots:Verify", KEmpty = "Bots:BlockEmpty",
                            KPages = "Bots:PagesPerMinute", KBlock = "Bots:BlockList", KAllow = "Bots:AllowList";
        public const string DefaultAllowed = "google,bing";
        public const int DefaultPagesPerMinute = 60;

        public class Config
        {
            public bool Enabled = true, Verify = true, BlockEmpty = true;
            public HashSet<string> Allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public int PagesPerMinute = DefaultPagesPerMinute;
            public List<string> BlockWords = new List<string>(), AllowWords = new List<string>();
            public List<IpRule> BlockIps = new List<IpRule>(), AllowIps = new List<IpRule>();
            public string BlockListText = "", AllowListText = "";
        }

        private static Config _config;
        private static DateTime _configAt = DateTime.MinValue;
        private static readonly object ConfigLock = new object();

        public static Config Current
        {
            get
            {
                var c = _config;
                if (c != null && (DateTime.UtcNow - _configAt).TotalSeconds < 30) return c;
                lock (ConfigLock)
                {
                    if (_config != null && (DateTime.UtcNow - _configAt).TotalSeconds < 30) return _config;
                    try { _config = Build(); }
                    catch { if (_config == null) _config = new Config { Allowed = { "google", "bing" } }; }
                    _configAt = DateTime.UtcNow;
                    return _config;
                }
            }
        }

        /// <summary>Called after the admin saves, so the new rules apply right away.</summary>
        public static void Reload() { lock (ConfigLock) { _config = null; _configAt = DateTime.MinValue; } }

        private static Config Build()
        {
            var c = new Config();
            c.Enabled = !"false".Equals(SiteSettings.GetOrConfig(KEnabled, "true"), StringComparison.OrdinalIgnoreCase);
            c.Verify = !"false".Equals(SiteSettings.GetOrConfig(KVerify, "true"), StringComparison.OrdinalIgnoreCase);
            c.BlockEmpty = !"false".Equals(SiteSettings.GetOrConfig(KEmpty, "true"), StringComparison.OrdinalIgnoreCase);
            foreach (var id in SiteSettings.GetOrConfig(KAllowed, DefaultAllowed).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (Catalog.Any(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) c.Allowed.Add(id.Trim());
            int n;
            c.PagesPerMinute = int.TryParse(SiteSettings.GetOrConfig(KPages, DefaultPagesPerMinute.ToString()), out n) ? Math.Max(0, n) : DefaultPagesPerMinute;
            c.BlockListText = SiteSettings.Get(KBlock) ?? "";
            c.AllowListText = SiteSettings.Get(KAllow) ?? "";
            ParseList(c.BlockListText, c.BlockWords, c.BlockIps);
            ParseList(c.AllowListText, c.AllowWords, c.AllowIps);
            return c;
        }

        /// <summary>One entry per line: an IP (1.2.3.4), a range (1.2.3.0/24) or words found in the user agent.</summary>
        public static void ParseList(string text, List<string> words, List<IpRule> ips)
        {
            foreach (var raw in (text ?? "").Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash).Trim(); // "# comment"
                if (line.Length == 0) continue;
                var rule = IpRule.TryParse(line);
                if (rule != null) ips.Add(rule);
                else if (line.Length >= 3) words.Add(line);
            }
        }

        // ------------------------------------------------------------------ the check
        public static void OnBeginRequest(HttpContext ctx)
        {
            var req = ctx.Request;
            string path = req.Path ?? "/";

            if (path.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase))
            {
                var cfg0 = Current;
                if (cfg0.Enabled) WriteRobots(ctx, cfg0);
                return; // protection off: the robots.txt file on disk is served
            }

            var cfg = Current;
            if (!cfg.Enabled || req.IsLocal) return;
            foreach (var p in ExemptPrefixes) if (path.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return;
            // Admins (and the admin sign-in page) are never blocked: the admin area has its own sign-in lockout
            if (RequestGuard.IsAdminPath(path) || RequestGuard.IsSignedInAdmin(ctx)) return;

            string ip = RequestGuard.ClientIp(req);
            string ua = (req.UserAgent ?? "").Trim();
            IPAddress addr;
            IPAddress.TryParse(ip, out addr);

            // 1. Always allow
            if (addr != null && cfg.AllowIps.Any(r => r.Contains(addr))) return;
            if (ua.Length > 0 && cfg.AllowWords.Any(w => ua.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) return;

            // 2. Blocked by the admin
            if (addr != null && cfg.BlockIps.Any(r => r.Contains(addr))) { Block(ctx, ip, ua, path, "blocked IP"); return; }
            string word = cfg.BlockWords.FirstOrDefault(w => ua.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            if (word != null) { Block(ctx, ip, ua, path, "blocked word \"" + word + "\""); return; }

            // 3. Allowed search engines (verified)
            if (ua.Length > 0)
            {
                foreach (var bot in Catalog)
                {
                    if (!bot.Agent.IsMatch(ua)) continue;
                    if (!cfg.Allowed.Contains(bot.Id)) { Block(ctx, ip, ua, path, bot.Label + " is not allowed"); return; }
                    if (cfg.Verify && bot.DnsSuffixes != null && !IsVerified(ip, addr, bot))
                    {
                        Block(ctx, ip, ua, path, "fake " + bot.Label + " (IP isn't " + bot.Label + "'s)");
                        return;
                    }
                    CountVisit(bot.Id);
                    return;
                }
            }

            // 4. Bots, scripts, scanners, no user agent
            if (ua.Length == 0)
            {
                if (cfg.BlockEmpty) Block(ctx, ip, ua, path, "no user agent");
                return;
            }
            if (BotAgentRx.IsMatch(FalsePositiveRx.Replace(ua, "")))
            {
                Block(ctx, ip, ua, path, "crawler / script");
                return;
            }

            // 5. Too many pages from one IP (scrapers posing as a browser)
            if (cfg.PagesPerMinute > 0 && addr != null && PageRx.IsMatch(path))
            {
                if (!PageBudget(ip, cfg.PagesPerMinute))
                {
                    Block(ctx, ip, ua, path, "too many pages (over " + cfg.PagesPerMinute + "/min)", 429);
                    return;
                }
            }
        }

        // ------------------------------------------------------------------ page rate (per IP)
        private class PageWindow { public long Start; public int Count; public long BlockedUntil; }
        private static readonly ConcurrentDictionary<string, PageWindow> _pages = new ConcurrentDictionary<string, PageWindow>();
        private static long _pagesSweep;

        private static bool PageBudget(string ip, int perMinute)
        {
            long now = DateTime.UtcNow.Ticks;
            if (now - Interlocked.Read(ref _pagesSweep) > TimeSpan.FromMinutes(5).Ticks)
            {
                Interlocked.Exchange(ref _pagesSweep, now);
                long stale = now - TimeSpan.FromMinutes(20).Ticks;
                foreach (var kv in _pages) if (kv.Value.Start < stale && kv.Value.BlockedUntil < now) { PageWindow g; _pages.TryRemove(kv.Key, out g); }
                if (_pages.Count > 100000) _pages.Clear();
            }
            var w = _pages.GetOrAdd(ip, k => new PageWindow { Start = now });
            lock (w)
            {
                if (w.BlockedUntil > now) return false;
                if (now - w.Start > TimeSpan.FromMinutes(1).Ticks) { w.Start = now; w.Count = 0; }
                w.Count++;
                if (w.Count > perMinute) { w.BlockedUntil = now + TimeSpan.FromMinutes(15).Ticks; return false; }
                return true;
            }
        }

        // ------------------------------------------------------------------ DNS check for Google / Bing / Apple …
        private class Verdict { public bool Ok; public DateTime Until; }
        private static readonly ConcurrentDictionary<string, Verdict> _verified = new ConcurrentDictionary<string, Verdict>();

        /// <summary>Reverse DNS must end in the search engine's domain, and that name must point back to the same IP.</summary>
        private static bool IsVerified(string ip, IPAddress addr, BotType bot)
        {
            if (addr == null) return false;
            string key = bot.Id + "|" + ip;
            Verdict v;
            if (_verified.TryGetValue(key, out v) && v.Until > DateTime.UtcNow) return v.Ok;

            bool ok; TimeSpan keep = TimeSpan.FromHours(24);
            try
            {
                string host = Timed(() => Dns.GetHostEntry(addr).HostName, 2500);
                host = (host ?? "").TrimEnd('.').ToLowerInvariant();
                ok = bot.DnsSuffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal));
                if (ok)
                {
                    var back = Timed(() => Dns.GetHostAddresses(host), 2500);
                    ok = back != null && back.Any(a => a.Equals(addr));
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.HostNotFound || ex.SocketErrorCode == SocketError.NoData)
            {
                ok = false; // no DNS name for this IP: not the real search engine
            }
            catch (Exception ex)
            {
                // DNS is down or slow: don't lock the real Googlebot out; check again in 10 minutes
                ok = true; keep = TimeSpan.FromMinutes(10);
                RequestGuard.Log("Crawler check: DNS lookup failed for " + ip + " (" + bot.Label + "), allowed for now: " + ex.Message);
            }
            if (_verified.Count > 50000) _verified.Clear();
            _verified[key] = new Verdict { Ok = ok, Until = DateTime.UtcNow + keep };
            return ok;
        }

        private static T Timed<T>(Func<T> f, int ms)
        {
            var t = Task.Run(f);
            if (!t.Wait(ms)) throw new TimeoutException("DNS lookup took too long");
            return t.Result;
        }

        // ------------------------------------------------------------------ blocking + statistics for the admin page
        public class BlockedHit { public DateTime At; public string Ip, Agent, Path, Reason; }

        private static readonly ConcurrentQueue<BlockedHit> _recent = new ConcurrentQueue<BlockedHit>();
        private static readonly ConcurrentDictionary<string, long> _visits = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, long> _reasons = new ConcurrentDictionary<string, long>();
        private static long _blocked;
        public static readonly DateTime StartedUtc = DateTime.UtcNow;

        public static long BlockedTotal => Interlocked.Read(ref _blocked);
        public static IEnumerable<BlockedHit> Recent => _recent.Reverse();
        public static IDictionary<string, long> Visits => new Dictionary<string, long>(_visits);
        public static IDictionary<string, long> Reasons => new Dictionary<string, long>(_reasons);

        private static void CountVisit(string botId) => _visits.AddOrUpdate(botId, 1, (k, n) => n + 1);

        private static void Block(HttpContext ctx, string ip, string ua, string path, string reason, int status = 403)
        {
            Interlocked.Increment(ref _blocked);
            string kind = reason.StartsWith("blocked word", StringComparison.Ordinal) ? "blocked word" : reason.StartsWith("fake ", StringComparison.Ordinal) ? "fake search engine" :
                          reason.StartsWith("too many", StringComparison.Ordinal) ? "too many pages" : reason.EndsWith("is not allowed", StringComparison.Ordinal) ? "crawler not allowed" : reason;
            _reasons.AddOrUpdate(kind, 1, (k, n) => n + 1);
            _recent.Enqueue(new BlockedHit { At = DateTime.UtcNow, Ip = ip, Agent = ua.Length > 300 ? ua.Substring(0, 300) : ua, Path = path.Length > 200 ? path.Substring(0, 200) : path, Reason = reason });
            BlockedHit drop;
            while (_recent.Count > 200 && _recent.TryDequeue(out drop)) { }
            RequestGuard.Log("Crawler blocked (" + reason + "): " + ip + " " + path + " UA=" + (ua.Length > 160 ? ua.Substring(0, 160) : ua));

            var res = ctx.Response;
            try
            {
                res.Clear();
                res.StatusCode = status;
                res.TrySkipIisCustomErrors = true;
                res.ContentType = "text/plain";
                res.Cache.SetCacheability(HttpCacheability.NoCache);
                res.AddHeader("X-Robots-Tag", "noindex, nofollow");
                if (status == 429) res.AddHeader("Retry-After", "900");
                res.Write(status == 429 ? "Too many requests. Please try again later." : "Access denied. Automated access to this site is not allowed.");
            }
            catch { }
            ctx.ApplicationInstance.CompleteRequest();
        }

        // ------------------------------------------------------------------ robots.txt
        private static readonly string[] PrivatePaths =
        {
            "/*?action=", "/Verify", "/App_Data/", "/Admin/", "/Track.ashx", "/InstallRequest.ashx", "/CommunityApi.ashx", "/CommunityImage.ashx",
            "/MobileApi.ashx", "/EmailTrack.ashx", "/Unsubscribe", "/community.html?g=", "/community.html?group=", "/community/"
        };

        public static string RobotsText(Config cfg)
        {
            var sb = new StringBuilder();
            sb.Append("# WildFireCheck robots.txt\n# Generated from Admin > Settings > Search engines & crawlers.\n");
            sb.Append("# Only the search engines below may crawl this site. Everything else is blocked by the server.\n\n");
            var tokens = Catalog.Where(b => cfg.Allowed.Contains(b.Id)).SelectMany(b => b.RobotsTokens).Distinct().ToList();
            if (tokens.Count > 0)
            {
                foreach (var t in tokens) sb.Append("User-agent: ").Append(t).Append('\n');
                sb.Append("Allow: /\n");
                foreach (var p in PrivatePaths) sb.Append("Disallow: ").Append(p).Append('\n');
                sb.Append('\n');
            }
            sb.Append("User-agent: *\nDisallow: /\n\n");
            sb.Append("Sitemap: https://www.wildfirecheck.com/sitemap/sitemap.xml\n");
            return sb.ToString();
        }

        private static void WriteRobots(HttpContext ctx, Config cfg)
        {
            var res = ctx.Response;
            try
            {
                res.Clear();
                res.StatusCode = 200;
                res.ContentType = "text/plain";
                res.Charset = "utf-8";
                res.Cache.SetCacheability(HttpCacheability.Public);
                res.Cache.SetMaxAge(TimeSpan.FromHours(1));
                res.Write(RobotsText(cfg));
            }
            catch { }
            ctx.ApplicationInstance.CompleteRequest();
        }
    }

    /// <summary>An IP address or an IPv4/IPv6 range in CIDR form (203.0.113.0/24).</summary>
    public class IpRule
    {
        private byte[] _net; private int _bits;
        public string Text;

        public static IpRule TryParse(string s)
        {
            s = (s ?? "").Trim();
            string ipPart = s; int bits = -1;
            int slash = s.IndexOf('/');
            if (slash > 0)
            {
                ipPart = s.Substring(0, slash);
                if (!int.TryParse(s.Substring(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out bits)) return null;
            }
            IPAddress a;
            if (!IPAddress.TryParse(ipPart, out a)) return null;
            if (ipPart.IndexOf('.') < 0 && ipPart.IndexOf(':') < 0) return null; // "123" is not an IP for this list
            byte[] b = Normalize(a).GetAddressBytes();
            int max = b.Length * 8;
            if (bits < 0) bits = max;
            if (bits > max || (b.Length == 4 && bits < 8) || (b.Length == 16 && bits < 16)) return null; // no huge ranges by accident
            return new IpRule { _net = b, _bits = bits, Text = s };
        }

        private static IPAddress Normalize(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

        public bool Contains(IPAddress addr)
        {
            byte[] b = Normalize(addr).GetAddressBytes();
            if (b.Length != _net.Length) return false;
            int full = _bits / 8, rest = _bits % 8;
            for (int i = 0; i < full; i++) if (b[i] != _net[i]) return false;
            if (rest == 0) return true;
            int mask = 0xFF << (8 - rest) & 0xFF;
            return (b[full] & mask) == (_net[full] & mask);
        }
    }

    /// <summary>
    /// Runs CrawlerGuard for every request, also .html pages, images and robots.txt (registered in Web.config
    /// under system.webServer/modules without the managedHandler precondition).
    /// </summary>
    public class CrawlerGuardModule : IHttpModule
    {
        public void Init(HttpApplication app)
        {
            app.BeginRequest += (s, e) =>
            {
                try { CrawlerGuard.OnBeginRequest(((HttpApplication)s).Context); }
                catch (Exception ex) { RequestGuard.Log("CrawlerGuard error: " + ex.Message); } // never take the site down
            };
        }

        public void Dispose() { }
    }
}
