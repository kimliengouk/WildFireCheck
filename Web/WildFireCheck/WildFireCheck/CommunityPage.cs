using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Web;
using System.Web.Caching;
using System.Web.Routing;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Friendly community links (registered in Global.asax RoutingData):
    ///   /community                              -> community.html (group list)
    ///   /community/canyon-box-park-neighbor     -> community.html, opened on that group
    /// For a group link, the page title and link-preview tags (shown when the link is texted or posted)
    /// use the group's name. Old links (/community/xnmx8dze) redirect permanently to the new name-based link.
    /// Group pages are marked noindex: neighborhood chats stay out of search engines.
    /// </summary>
    public class CommunityPageHandler : IRouteHandler, IHttpHandler
    {
        private const string Site = "https://www.wildfirecheck.com";
        private string _slug;

        public IHttpHandler GetHttpHandler(RequestContext rc)
        {
            return new CommunityPageHandler { _slug = rc.RouteData.Values["slug"] as string };
        }

        public bool IsReusable => false;

        public void ProcessRequest(HttpContext ctx)
        {
            var res = ctx.Response;
            res.ContentType = "text/html";
            res.Charset = "utf-8";
            res.Cache.SetCacheability(HttpCacheability.NoCache);

            string html = Template();
            if (html == null) { res.StatusCode = 404; return; }

            if (string.IsNullOrEmpty(_slug)) { res.Write(html); return; } // /community = the list page

            string slug = _slug.Trim();
            string lower = slug.ToLowerInvariant().TrimEnd('/');
            if (lower != slug) { Redirect(ctx, lower); return; }

            string canonical = null, name = null, place = null, desc = null;
            if (lower.Length <= 80 && Community.SlugRx.IsMatch(lower))
            {
                try
                {
                    using (var c = Community.Open())
                    using (var cmd = new MySqlCommand(@"SELECT slug, name, place_label, description FROM chat_groups
                                                        WHERE (slug = @s OR slug_old = @s) AND deleted = 0 AND hidden = 0
                                                        ORDER BY (slug = @s) DESC LIMIT 1", c))
                    {
                        cmd.Parameters.AddWithValue("@s", lower);
                        using (var r = cmd.ExecuteReader())
                        {
                            if (r.Read())
                            {
                                canonical = r["slug"].ToString();
                                name = r["name"].ToString();
                                place = r["place_label"] == DBNull.Value ? "" : r["place_label"].ToString();
                                desc = r["description"] == DBNull.Value ? "" : r["description"].ToString();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Database hiccup: still serve the page; the script loads the group itself.
                    AdminAuth.Log("Community page lookup failed: " + ex.Message);
                    res.Write(Personalize(html, null, null, null, lower));
                    return;
                }
            }

            if (canonical == null)
            {
                res.StatusCode = 404;
                res.TrySkipIisCustomErrors = true; // show our page (it says "group not found"), not IIS's
                res.Write(Personalize(html, null, null, null, lower));
                return;
            }
            if (canonical != lower) { Redirect(ctx, canonical); return; } // old random link -> name link

            res.Write(Personalize(html, name, place, desc, canonical));
        }

        private static void Redirect(HttpContext ctx, string slug)
        {
            ctx.Response.RedirectPermanent(Community.GroupUrl(slug), false);
            ctx.ApplicationInstance.CompleteRequest();
        }

        private static string Personalize(string html, string name, string place, string desc, string slug)
        {
            string url = Site + Community.GroupUrl(slug);
            html = Set(html, @"<meta name=""robots"" content=""[^""]*"" />", @"<meta name=""robots"" content=""noindex, follow"" />");
            html = Set(html, @"<link rel=""canonical"" href=""[^""]*"" />", @"<link rel=""canonical"" href=""" + url + @""" />");
            html = Set(html, @"<meta property=""og:url"" content=""[^""]*"" />", @"<meta property=""og:url"" content=""" + url + @""" />");
            if (name == null) return html;

            string title = name + " · Neighborhood wildfire chat | WildFireCheck";
            string text = "Wildfire chat for " + (string.IsNullOrWhiteSpace(place) ? "neighbors" : "neighbors near " + place) +
                          ". " + (string.IsNullOrWhiteSpace(desc) ? "Share fire updates, road closures and check on each other." : desc);
            if (text.Length > 200) text = text.Substring(0, 197).TrimEnd() + "…";
            string t = HttpUtility.HtmlAttributeEncode(title), d = HttpUtility.HtmlAttributeEncode(text);

            html = Set(html, @"<title>[^<]*</title>", "<title>" + HttpUtility.HtmlEncode(title) + "</title>");
            html = Set(html, @"<meta name=""description"" content=""[^""]*"" />", @"<meta name=""description"" content=""" + d + @""" />");
            html = Set(html, @"<meta property=""og:title"" content=""[^""]*"" />", @"<meta property=""og:title"" content=""" + t + @""" />");
            html = Set(html, @"<meta property=""og:description"" content=""[^""]*"" />", @"<meta property=""og:description"" content=""" + d + @""" />");
            return html;
        }

        private static string Set(string html, string pattern, string replacement)
        {
            return new Regex(pattern).Replace(html, replacement.Replace("$", "$$"), 1);
        }

        /// <summary>community.html, cached in memory until the file changes.</summary>
        private static string Template()
        {
            const string key = "wfc.communityTemplate";
            var cached = HttpRuntime.Cache[key] as string;
            if (cached != null) return cached;
            string path = HttpRuntime.AppDomainAppPath + "community.html";
            if (!File.Exists(path)) return null;
            string html = File.ReadAllText(path);
            HttpRuntime.Cache.Insert(key, html, new CacheDependency(path));
            return html;
        }
    }
}
