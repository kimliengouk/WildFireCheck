using System;
using System.Text.RegularExpressions;
using System.Web;

namespace WildFireCheck
{
    /// <summary>
    /// Visitor beacon endpoint used by /style/js/wfc-track.js.
    /// POST v=visitorId&t=view|ping|leave&p=/path&ti=title&r=referrer&z=zip&pl=place
    /// Always answers 204 (no content) so it never affects the page.
    /// </summary>
    public class Track : IHttpHandler
    {
        private static readonly Regex IdRx = new Regex("^[a-z0-9]{8,40}$", RegexOptions.Compiled);
        private static readonly Regex ZipRx = new Regex("^[0-9]{5}$", RegexOptions.Compiled);

        public bool IsReusable => true;

        public void ProcessRequest(HttpContext context)
        {
            var req = context.Request;
            var res = context.Response;
            res.StatusCode = 204;
            res.Cache.SetCacheability(HttpCacheability.NoCache);
            res.Cache.SetNoStore();
            res.AddHeader("X-Robots-Tag", "noindex");

            try
            {
                if (req.HttpMethod != "POST" || req.ContentLength > 4096) return;
                if (VisitorTracker.IsBot(req.UserAgent)) return;

                string id = (req.Form["v"] ?? "").ToLowerInvariant();
                string type = req.Form["t"] ?? "ping";
                if (!IdRx.IsMatch(id)) return;
                if (type != "view" && type != "ping" && type != "leave") return;

                // Flood protection: real browsers send ~2-4 beacons a minute
                string ip = RequestGuard.ClientIp(req);
                if (!RequestGuard.Allow("track:" + ip, 40, TimeSpan.FromMinutes(1))) return;
                if (type == "view" && !RequestGuard.Allow("trackview:" + id, 20, TimeSpan.FromMinutes(1))) return;

                string zip = req.Form["z"];
                if (!string.IsNullOrEmpty(zip) && !ZipRx.IsMatch(zip)) zip = null;

                VisitorTracker.Record(req, id, type, req.Form["p"], req.Form["ti"], req.Form["r"], zip, req.Form["pl"]);
            }
            catch
            {
                // Tracking must never break anything.
            }
        }
    }
}
