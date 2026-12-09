using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using System.Web.Hosting;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;

namespace WildFireCheck
{
    /// <summary>Storage + labels for installation requests (table install_requests, created automatically).</summary>
    public static class InstallRequests
    {
        public static readonly string[] Statuses = { "New", "Contacted", "Scheduled", "Done", "Not a fit" };

        public static readonly Dictionary<string, string> Needs = new Dictionary<string, string>
        {
            { "evaluation", "Free site evaluation" },
            { "install", "Full installation" },
            { "existing", "Help with a system I already have" },
            { "question", "A question" }
        };

        public static readonly Dictionary<string, string> Times = new Dictionary<string, string>
        {
            { "any", "Any time" }, { "morning", "Morning" }, { "afternoon", "Afternoon" }, { "evening", "Evening" }
        };

        public static readonly Dictionary<string, string> Contacts = new Dictionary<string, string>
        {
            { "phone", "Phone call" }, { "text", "Text message" }, { "email", "Email" }
        };

        private static int _ready = 0;
        public static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        public static void EnsureTable(MySqlConnection openConn)
        {
            if (_ready == 1) return;
            const string sql = @"CREATE TABLE IF NOT EXISTS install_requests (
                id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                created_at DATETIME NOT NULL,
                name VARCHAR(100) NOT NULL,
                phone VARCHAR(40) NULL,
                email VARCHAR(190) NULL,
                contact_pref VARCHAR(20) NULL,
                zip VARCHAR(10) NULL,
                need VARCHAR(40) NULL,
                best_time VARCHAR(20) NULL,
                message TEXT NULL,
                status VARCHAR(20) NOT NULL DEFAULT 'New',
                updated_at DATETIME NULL,
                ip VARCHAR(64) NULL,
                source_page VARCHAR(255) NULL,
                INDEX ix_install_requests_created (created_at),
                INDEX ix_install_requests_status (status)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";
            using (var cmd = new MySqlCommand(sql, openConn)) cmd.ExecuteNonQuery();
            _ready = 1;
        }

        public static DateTime NowPacific()
        {
            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time")); }
            catch { return DateTime.Now; }
        }

        public static string Label(Dictionary<string, string> map, string key)
        {
            string v;
            return key != null && map.TryGetValue(key, out v) ? v : key;
        }
    }

    /// <summary>
    /// POST /InstallRequest.ashx — installation request form (installation-service.html#request).
    /// Returns JSON for the page script; plain form posts (no JavaScript) are redirected back to the page.
    /// Spam protection: hidden honeypot field, minimum fill time, per-IP rate limit, duplicate suppression.
    /// </summary>
    public class InstallRequestHandler : IHttpHandler
    {
        private static readonly Regex EmailRx = new Regex(@"^[^@\s]{1,64}@[^@\s]+\.[^@\s]{2,}$", RegexOptions.Compiled);
        private static readonly Regex ZipRx = new Regex(@"^\d{5}$", RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<string, List<DateTime>> _recent = new ConcurrentDictionary<string, List<DateTime>>();
        private const int MaxPerHour = 5;

        public bool IsReusable => true;

        public void ProcessRequest(HttpContext ctx)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            res.Cache.SetCacheability(HttpCacheability.NoCache);
            res.Cache.SetNoStore();
            res.AddHeader("X-Robots-Tag", "noindex");
            bool wantsJson = req.Headers["X-Requested-With"] == "fetch" || (req.AcceptTypes ?? new string[0]).Any(a => a.Contains("json"));

            if (req.HttpMethod != "POST")
            {
                res.Redirect("/installation-service.html#request", false);
                return;
            }

            var f = req.Form;
            string name = Trim(f["name"], 100);
            string phone = Trim(f["phone"], 40);
            string email = Trim(f["email"], 190);
            string contact = Trim(f["contact"], 20) ?? "phone";
            string zip = Trim(f["zip"], 10);
            string need = Trim(f["need"], 40) ?? "evaluation";
            string best = Trim(f["best_time"], 20) ?? "any";
            string message = Trim(f["message"], 1000);
            string page = Trim(f["page"], 255);
            string ip = VisitorTracker.ClientIp(req);

            // ---- Bots: honeypot filled or form submitted impossibly fast -> pretend success, store nothing
            long ts;
            bool tooFast = long.TryParse(f["ts"], out ts) && ts > 0 && ts < 2500;
            if (!string.IsNullOrEmpty(f["website"]) || tooFast)
            {
                Reply(ctx, wantsJson, true, "Thanks! We received your request.", null);
                return;
            }

            // ---- Validation
            var errors = new Dictionary<string, string>();
            string phoneDigits = Regex.Replace(phone ?? "", @"\D", "");
            if (string.IsNullOrEmpty(name)) errors["name"] = "Please enter your name.";
            if (string.IsNullOrEmpty(phone) && string.IsNullOrEmpty(email)) errors["phone"] = "Enter a phone number or an email so we can reach you.";
            if (!string.IsNullOrEmpty(phone) && (phoneDigits.Length < 10 || phoneDigits.Length > 15)) errors["phone"] = "Enter a valid phone number, including area code.";
            if (!string.IsNullOrEmpty(email) && !EmailRx.IsMatch(email)) errors["email"] = "Enter a valid email address.";
            if (!InstallRequests.Contacts.ContainsKey(contact)) contact = "phone";
            if ((contact == "phone" || contact == "text") && string.IsNullOrEmpty(phone) && !errors.ContainsKey("phone")) errors["phone"] = "Add a phone number, or choose email as your contact method.";
            if (contact == "email" && string.IsNullOrEmpty(email) && !errors.ContainsKey("email")) errors["email"] = "Add an email, or choose phone as your contact method.";
            if (string.IsNullOrEmpty(zip) || !ZipRx.IsMatch(zip)) errors["zip"] = "Enter your 5-digit ZIP code.";
            if (!InstallRequests.Needs.ContainsKey(need)) need = "evaluation";
            if (!InstallRequests.Times.ContainsKey(best)) best = "any";
            if (errors.Count > 0)
            {
                Reply(ctx, wantsJson, false, "Please check the highlighted fields.", errors);
                return;
            }

            // ---- Rate limit per IP
            var now = DateTime.UtcNow;
            var list = _recent.GetOrAdd(ip ?? "", k => new List<DateTime>());
            lock (list)
            {
                list.RemoveAll(t => (now - t).TotalHours > 1);
                if (list.Count >= MaxPerHour)
                {
                    Reply(ctx, wantsJson, false, "We've already received several requests from this connection. Please call or text 714-800-9246.", null);
                    return;
                }
                list.Add(now);
            }

            try
            {
                using (var conn = new MySqlConnection(InstallRequests.ConnStr))
                {
                    conn.Open();
                    InstallRequests.EnsureTable(conn);

                    // Same person re-submitting within 10 minutes: don't store twice
                    using (var dup = new MySqlCommand(@"SELECT COUNT(*) FROM install_requests
                            WHERE created_at >= @since AND ((@email IS NOT NULL AND email = @email) OR (@phone IS NOT NULL AND phone = @phone))", conn))
                    {
                        dup.Parameters.AddWithValue("@since", InstallRequests.NowPacific().AddMinutes(-10));
                        dup.Parameters.AddWithValue("@email", (object)email ?? DBNull.Value);
                        dup.Parameters.AddWithValue("@phone", (object)phone ?? DBNull.Value);
                        if (Convert.ToInt32(dup.ExecuteScalar()) > 0)
                        {
                            Reply(ctx, wantsJson, true, "Thanks! We already have your request and will be in touch.", null);
                            return;
                        }
                    }

                    using (var cmd = new MySqlCommand(@"INSERT INTO install_requests
                            (created_at, name, phone, email, contact_pref, zip, need, best_time, message, status, ip, source_page)
                            VALUES (@created, @name, @phone, @email, @contact, @zip, @need, @best, @msg, 'New', @ip, @page)", conn))
                    {
                        cmd.Parameters.AddWithValue("@created", InstallRequests.NowPacific());
                        cmd.Parameters.AddWithValue("@name", name);
                        cmd.Parameters.AddWithValue("@phone", (object)phone ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@email", (object)email ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@contact", contact);
                        cmd.Parameters.AddWithValue("@zip", zip);
                        cmd.Parameters.AddWithValue("@need", need);
                        cmd.Parameters.AddWithValue("@best", best);
                        cmd.Parameters.AddWithValue("@msg", (object)message ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ip", (object)ip ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@page", (object)page ?? DBNull.Value);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                AdminAuth.Log("Install request save failed: " + ex.Message);
                Reply(ctx, wantsJson, false, "Sorry, something went wrong on our side. Please call or text 714-800-9246, or email info@wildfirecheck.com.", null);
                return;
            }

            // ---- Emails in the background so the visitor isn't kept waiting
            var r = new { name, phone, email, contact, zip, need, best, message };
            HostingEnvironment.QueueBackgroundWorkItem(ct =>
            {
                SendOwnerEmail(r.name, r.phone, r.email, r.contact, r.zip, r.need, r.best, r.message);
                if (!string.IsNullOrEmpty(r.email)) SendCustomerEmail(r.name, r.email, r.contact, r.need, r.best, r.zip);
            });

            Reply(ctx, wantsJson, true, "Thanks, " + FirstName(name) + "! We received your request and will contact you by " +
                  InstallRequests.Label(InstallRequests.Contacts, contact).ToLowerInvariant() + ".", null);
        }

        // ------------------------------------------------------------------ emails
        private static void SendOwnerEmail(string name, string phone, string email, string contact, string zip, string need, string best, string message)
        {
            var rows = new StringBuilder();
            rows.Append(SiteMailer.Row("Name", name));
            rows.Append(SiteMailer.Row("Phone", phone));
            rows.Append(SiteMailer.Row("Email", email));
            rows.Append(SiteMailer.Row("Preferred contact", InstallRequests.Label(InstallRequests.Contacts, contact)));
            rows.Append(SiteMailer.Row("ZIP code", zip));
            rows.Append(SiteMailer.Row("Needs", InstallRequests.Label(InstallRequests.Needs, need)));
            rows.Append(SiteMailer.Row("Best time", InstallRequests.Label(InstallRequests.Times, best)));
            rows.Append(SiteMailer.Row("Message", message));
            string actions = (string.IsNullOrEmpty(phone) ? "" :
                    "<a href=\"tel:" + HttpUtility.HtmlAttributeEncode(Regex.Replace(phone, @"[^\d+]", "")) + "\" style=\"display:inline-block;background:#ee5a2b;color:#fff;font:bold 14px Arial,sans-serif;text-decoration:none;padding:11px 18px;border-radius:999px;margin:0 8px 8px 0;\">Call " + HttpUtility.HtmlEncode(phone) + "</a>") +
                "<a href=\"https://www.wildfirecheck.com/Admin/#requests\" style=\"display:inline-block;background:#1c1f23;color:#fff;font:bold 14px Arial,sans-serif;text-decoration:none;padding:11px 18px;border-radius:999px;\">Open in admin</a>";
            string inner = "<p style=\"margin:0 0 12px;font:15px/1.5 Arial,Helvetica,sans-serif;color:#474d55;\">A new installation request came in from the website.</p>" +
                           "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\">" + rows + "</table><p style=\"margin:18px 0 6px;\">" + actions + "</p>";
            string text = "New installation request\n\nName: " + name + "\nPhone: " + phone + "\nEmail: " + email + "\nPreferred contact: " + InstallRequests.Label(InstallRequests.Contacts, contact) +
                          "\nZIP: " + zip + "\nNeeds: " + InstallRequests.Label(InstallRequests.Needs, need) + "\nBest time: " + InstallRequests.Label(InstallRequests.Times, best) +
                          "\nMessage: " + message + "\n\nAdmin: https://www.wildfirecheck.com/Admin/#requests";
            SiteMailer.Send(SiteMailer.OwnerAddress, "New installation request – " + name + " (" + zip + ")",
                SiteMailer.Wrap("New installation request", inner, name + " · " + zip), text, email, "WildFireCheck Website");
        }

        private static void SendCustomerEmail(string name, string email, string contact, string need, string best, string zip)
        {
            string how = InstallRequests.Label(InstallRequests.Contacts, contact).ToLowerInvariant();
            string inner =
                "<p style=\"margin:0 0 14px;font:15px/1.55 Arial,Helvetica,sans-serif;color:#474d55;\">Hi " + HttpUtility.HtmlEncode(FirstName(name)) +
                ", thanks for reaching out about wildfire pre-soak sprinklers. We received your request and will contact you by <b>" + HttpUtility.HtmlEncode(how) + "</b>.</p>" +
                "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\">" +
                SiteMailer.Row("Request", InstallRequests.Label(InstallRequests.Needs, need)) +
                SiteMailer.Row("ZIP code", zip) +
                SiteMailer.Row("Best time", InstallRequests.Label(InstallRequests.Times, best)) + "</table>" +
                "<p style=\"margin:18px 0 0;font:14px/1.55 Arial,Helvetica,sans-serif;color:#474d55;\">In a hurry? Call or text <a href=\"tel:+17148009246\" style=\"color:#d4461a;font-weight:bold;\">714-800-9246</a>. " +
                "While you wait, you can <a href=\"https://www.wildfirecheck.com/#subscribe\" style=\"color:#d4461a;\">sign up for free wildfire alerts</a> for your address.</p>";
            string text = "Hi " + FirstName(name) + ",\n\nThanks for reaching out about wildfire pre-soak sprinklers. We received your request (" +
                          InstallRequests.Label(InstallRequests.Needs, need) + ", ZIP " + zip + ") and will contact you by " + how +
                          ".\n\nIn a hurry? Call or text 714-800-9246.\n\nWildFireCheck · info@wildfirecheck.com";
            string error;
            EmailTracker.SendTracked(email, "install", "We received your installation request – WildFireCheck",
                SiteMailer.Wrap("We received your request", inner, "We'll contact you by " + how + "."), text, out error, SiteMailer.OwnerAddress);
        }

        // ------------------------------------------------------------------ helpers
        private static void Reply(HttpContext ctx, bool json, bool ok, string message, Dictionary<string, string> errors)
        {
            var res = ctx.Response;
            if (json)
            {
                res.ContentType = "application/json";
                res.StatusCode = ok ? 200 : 400;
                res.Write(JsonConvert.SerializeObject(new { ok, message, errors }));
                return;
            }
            // No-JavaScript fallback: go back to the page with a status flag
            res.Redirect("/installation-service.html?request=" + (ok ? "sent" : "error") + "#request", false);
        }

        private static string Trim(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length > max ? s.Substring(0, max) : s;
        }

        private static string FirstName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "there";
            var first = name.Trim().Split(' ')[0];
            return first.Length > 40 ? first.Substring(0, 40) : first;
        }
    }
}
