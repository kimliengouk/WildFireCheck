using System;
using System.Web;

namespace WildFireCheck
{
    /// <summary>
    /// Open and click counter for emails (see EmailTracker).
    ///   GET /EmailTrack.ashx?o=TOKEN           → records an open, returns a 1×1 transparent GIF
    ///   GET /EmailTrack.ashx?c=TOKEN&amp;u=URL     → records a click, redirects to URL (wildfirecheck.com only)
    /// Always answers quickly and never shows an error to the reader.
    /// </summary>
    public class EmailTrack : IHttpHandler
    {
        private static readonly byte[] Gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

        public bool IsReusable => true;

        public void ProcessRequest(HttpContext ctx)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            res.Cache.SetCacheability(HttpCacheability.NoCache);
            res.Cache.SetNoStore();
            res.AppendHeader("X-Robots-Tag", "noindex, nofollow");
            res.AppendHeader("Referrer-Policy", "no-referrer");

            string ip = RequestGuard.ClientIp(req);
            bool allowed = RequestGuard.Allow("emailtrack:" + ip, 2000, TimeSpan.FromMinutes(10));

            string click = req.QueryString["c"];
            if (click != null)
            {
                Uri target;
                string url = req.QueryString["u"];
                if (!EmailTracker.IsOwnUrl(url, out target)) target = new Uri("https://www.wildfirecheck.com/");
                if (allowed && EmailTracker.ValidToken(click)) EmailTracker.RecordClick(click);
                res.StatusCode = 302;
                res.RedirectLocation = target.AbsoluteUri;
                return;
            }

            string open = req.QueryString["o"];
            if (allowed && EmailTracker.ValidToken(open)) EmailTracker.RecordOpen(open);
            res.ContentType = "image/gif";
            res.BinaryWrite(Gif);
        }
    }
}
