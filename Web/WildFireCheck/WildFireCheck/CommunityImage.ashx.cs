using System;
using System.IO;
using System.Web;
using System.Web.Caching;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// GET /CommunityImage.ashx?id=yyyyMM/token&amp;s=t|f
    /// Serves a community chat photo, animated GIF or video (s=f) or its small preview picture (s=t),
    /// only while its message and group are visible. Videos support byte ranges (seeking, iPhone playback).
    /// Signed-in admins can also see hidden/reported photos (for moderation).
    /// </summary>
    public class CommunityImageHandler : IHttpHandler
    {
        public bool IsReusable => true;

        public void ProcessRequest(HttpContext ctx)
        {
            var res = ctx.Response;
            string id = ctx.Request.QueryString["id"];
            string size = ctx.Request.QueryString["s"] == "f" ? "f" : "t";
            bool isAdmin = ctx.User != null && ctx.User.Identity.IsAuthenticated;

            string ext = ".jpg";
            string path = size == "t" ? CommunityImages.PathFor(id, "t") : CommunityImages.FullFile(id, out ext);
            if (size == "t" && path != null && !File.Exists(path))
            {
                // A video shared without a preview picture: show a play button
                string fullExt;
                if (CommunityImages.FullFile(id, out fullExt) != null && fullExt != ".jpg" && fullExt != ".gif" && (isAdmin || IsVisible(id)))
                {
                    res.ContentType = "image/jpeg";
                    res.Cache.SetCacheability(HttpCacheability.Private);
                    res.Cache.SetMaxAge(TimeSpan.FromHours(12));
                    res.BinaryWrite(fullExt == ".m4a" || fullExt == ".wav" ? CommunityMedia.VoicePlaceholderJpeg() : CommunityMedia.PlaceholderJpeg());
                    return;
                }
            }
            if (path == null || !File.Exists(path) || (!isAdmin && !IsVisible(id)))
            {
                res.StatusCode = 404;
                res.ContentType = "text/plain";
                res.Write("Not found");
                return;
            }

            var info = new FileInfo(path);
            string etag = "\"" + id.Replace("/", "-") + size + info.Length.ToString("x") + "\"";
            string type = CommunityMedia.ContentType(ext);
            bool video = type.StartsWith("video/", StringComparison.Ordinal);

            res.Cache.SetCacheability(HttpCacheability.Private); // private: a photo can be hidden later
            res.Cache.SetMaxAge(TimeSpan.FromHours(12));
            res.Cache.SetETag(etag);
            res.AddHeader("X-Robots-Tag", "noindex");
            res.AddHeader("Accept-Ranges", "bytes");
            if (ctx.Request.Headers["If-None-Match"] == etag && ctx.Request.Headers["Range"] == null)
            {
                res.StatusCode = 304;
                return;
            }
            res.ContentType = type;
            res.AddHeader("Content-Disposition", "inline; filename=\"" + (video ? "video" + ext : ext == ".gif" ? "animation.gif" : "photo.jpg") + "\"");

            // Byte ranges: Safari / iPhone only plays video when the server answers "Range: bytes=0-1" requests
            long total = info.Length, from = 0, to = total - 1;
            string range = ctx.Request.Headers["Range"];
            if (!string.IsNullOrEmpty(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && range.IndexOf(',') < 0)
            {
                string[] r = range.Substring(6).Split('-');
                long a = 0, b = 0;
                bool hasA = long.TryParse(r[0].Trim(), out a), hasB = r.Length > 1 && long.TryParse(r[1].Trim(), out b);
                if (!hasB) b = total - 1;
                if (!hasA) { a = Math.Max(0, total - b); b = total - 1; } // "bytes=-500" = the last 500 bytes
                if (a >= total || a > b)
                {
                    res.StatusCode = 416;
                    res.AddHeader("Content-Range", "bytes */" + total);
                    return;
                }
                from = a; to = Math.Min(b, total - 1);
                res.StatusCode = 206;
                res.AddHeader("Content-Range", "bytes " + from + "-" + to + "/" + total);
            }
            res.AddHeader("Content-Length", (to - from + 1).ToString());
            if (ctx.Request.HttpMethod == "HEAD") return;
            res.TransmitFile(path, from, to - from + 1);
        }

        // Visibility is cached for 60 seconds so a busy chat doesn't query the database for every photo
        private static bool IsVisible(string id)
        {
            string key = "wfc:img:" + id;
            object cached = HttpRuntime.Cache[key];
            if (cached is bool) return (bool)cached;
            bool ok = false;
            try
            {
                using (var c = Community.Open())
                using (var cmd = new MySqlCommand(@"SELECT COUNT(*) FROM chat_messages m JOIN chat_groups g ON g.id = m.group_id
                                                   WHERE m.image_id = @id AND m.deleted = 0 AND m.hidden = 0 AND g.deleted = 0 AND g.hidden = 0", c))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    ok = Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }
            }
            catch { ok = false; }
            HttpRuntime.Cache.Insert(key, ok, null, DateTime.UtcNow.AddSeconds(60), Cache.NoSlidingExpiration);
            return ok;
        }

        public static void Forget(string id)
        {
            if (!string.IsNullOrEmpty(id)) HttpRuntime.Cache.Remove("wfc:img:" + id);
        }
    }
}
