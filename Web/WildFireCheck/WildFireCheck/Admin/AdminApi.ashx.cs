using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;

namespace WildFireCheck
{
    /// <summary>
    /// JSON API for the admin dashboard (/Admin/AdminApi.ashx?action=...).
    /// Protected twice: Web.config denies anonymous users for /Admin, and every request re-checks the login here.
    /// State-changing actions require POST + the X-WFC-Admin header + a same-origin request (blocks CSRF).
    /// </summary>
    public class AdminApi : HttpTaskAsyncHandler
    {
        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;
        private static DateTime _lastFireRefreshUtc = DateTime.MinValue;
        private static readonly TimeZoneInfo Pacific = FindPacific();

        public override bool IsReusable => false;
        private AdminAccount _me; // signed-in admin for this request

        public override async Task ProcessRequestAsync(HttpContext ctx)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            res.Cache.SetCacheability(HttpCacheability.NoCache);
            res.Cache.SetNoStore();
            res.AddHeader("X-Robots-Tag", "noindex, nofollow");
            res.ContentType = "application/json";

            _me = AdminAuth.Current(ctx);
            if (_me == null)
            {
                res.StatusCode = 401;
                res.Write("{\"error\":\"auth\"}");
                return;
            }

            string action = (req.QueryString["action"] ?? "").ToLowerInvariant();
            try
            {
                if (req.HttpMethod == "POST")
                {
                    if (req.Headers["X-WFC-Admin"] != "1" || !SameOrigin(req))
                    {
                        res.StatusCode = 403;
                        res.Write("{\"error\":\"forbidden\"}");
                        return;
                    }
                    object result;
                    switch (action)
                    {
                        case "refreshfires": result = await RefreshFires(ctx); break;
                        case "deletesubscriber": result = DeleteSubscriber(ctx, req.Form["email"], req.Form["notify"] == "1"); break;
                        case "policyemail": result = OwnerOnly(res) ?? PolicyEmail(req.Form["subject"], req.Form["message"], req.Form["pending"] == "1"); break;
                        case "remindsubscriber": result = RemindSubscriber(req.Form["email"]); break;
                        case "remindallpending": result = RemindAllPending(); break;
                        case "savesubrules": result = OwnerOnly(res) ?? SaveSubRules(req.Form); break;
                        case "runsubrules": result = OwnerOnly(res) ?? RunSubRules(); break;
                        case "saveschedule": result = OwnerOnly(res) ?? SaveSchedule(req.Form); break;
                        case "runschedule": result = OwnerOnly(res) ?? RunScheduleNow(); break;
                        case "moveunconfirmed": result = MoveUnconfirmed(req.Form["emails"], req.Form["to"]); break;
                        case "emailhistory": result = EmailHistory(req.Form["email"]); break;
                        case "deleteupdate": result = DeleteUpdate(ctx, req.Form["fire"], req.Form["text"], req.Form["posted"]); break;
                        case "setrequeststatus": result = SetRequestStatus(ctx, req.Form["id"], req.Form["status"]); break;
                        case "deleterequest": result = DeleteRequest(ctx, req.Form["id"]); break;
                        case "cmhidegroup": result = CmExec(ctx, "UPDATE chat_groups SET hidden = @v WHERE id = @id", req.Form["id"], req.Form["hidden"] == "1" ? 1 : 0, req.Form["hidden"] == "1" ? "Group hidden." : "Group visible again."); break;
                        case "cmdeletegroup": result = CmExec(ctx, "UPDATE chat_groups SET deleted = 1 WHERE id = @id", req.Form["id"], 0, "Group deleted."); break;
                        case "cmdeletemessage": result = CmDeleteMessage(ctx, req.Form["id"]); break;
                        case "cmrestoremessage": result = CmExec(ctx, "UPDATE chat_messages SET hidden = 0, report_count = 0 WHERE id = @id", req.Form["id"], 0, "Message restored and reports cleared."); break;
                        case "cmbanuser": result = CmBan(ctx, req.Form["id"], req.Form["banned"] == "1"); break;
                        case "testemail": result = TestEmail(ctx, req.Form["to"]); break;
                        case "testpush": result = TestPush(req.Form["to"]); break;
                        case "sendappmessage": result = SendAppMessage(req.Form["to"], req.Form["title"], req.Form["message"], req.Form["channel"]); break;
                        case "savesettings": result = OwnerOnly(res) ?? SaveSettings(req.Form); break;
                        case "dbresetpool": result = OwnerOnly(res) ?? DbResetPool(); break;
                        case "savebots": result = OwnerOnly(res) ?? SaveBots(req.Form); break;
                        case "blockip": result = OwnerOnly(res) ?? BlockIp(req.Form["ip"]); break;
                        // ---- my account (any admin)
                        case "changepassword": result = ChangePassword(ctx, req.Form["current"], req.Form["password"]); break;
                        case "setmyemail": result = SetMyEmail(req.Form["email"]); break;
                        // ---- admin users (owners only)
                        case "admincreate": result = OwnerOnly(res) ?? AdminCreate(ctx, req.Form["username"], req.Form["email"], req.Form["role"]); break;
                        case "adminupdate": result = OwnerOnly(res) ?? AdminUpdate(req.Form["id"], req.Form["email"], req.Form["role"], req.Form["disabled"]); break;
                        case "adminreset": result = OwnerOnly(res) ?? AdminReset(ctx, req.Form["id"]); break;
                        case "admindelete": result = OwnerOnly(res) ?? AdminDelete(req.Form["id"]); break;
                        default: res.StatusCode = 400; result = new { error = "unknown action" }; break;
                    }
                    Write(res, result);
                    return;
                }

                switch (action)
                {
                    case "overview": Write(res, Overview()); break;
                    case "live": Write(res, Live()); break;
                    case "wildfires": Write(res, Rows(@"SELECT w.*,
                            (SELECT COUNT(*) FROM fire_comments c WHERE c.fire_name = w.fire_name) AS comments,
                            (SELECT COUNT(*) FROM wildfire_user_distance d WHERE d.fire_name = w.fire_name AND d.sent = 1) AS alerts_sent
                            FROM wildfire_alerts w ORDER BY w.discovery_time DESC LIMIT 2000")); break;
                    case "subscribers":
                        var subs = Subscribers();
                        if (req.QueryString["format"] == "csv") { WriteCsv(res, subs, req.QueryString["cols"]); return; }
                        Write(res, subs); break;
                    case "alerts": Write(res, AlertsSent()); break;
                    case "settings": Write(res, OwnerOnly(res) ?? GetSettings()); break;
                    case "dbstatus": Write(res, OwnerOnly(res) ?? DbStatus()); break;
                    case "bots": Write(res, OwnerOnly(res) ?? GetBots()); break;
                    case "cmgroup": Write(res, CmGroup(req.QueryString["id"], req.QueryString["after"])); break;
                    case "updates": Write(res, Rows(@"SELECT fire_name, comment_text, user_ip, post_date FROM fire_comments ORDER BY post_date DESC LIMIT 500")); break;
                    case "requests": Write(res, Requests()); break;
                    case "community": Write(res, CommunityData()); break;
                    case "reminderstatus": Write(res, ReminderJob.Status()); break;
                    case "subscriber": Write(res, await SubscriberDetail(req.QueryString["email"])); break;
                    case "removed": using (var c = Open()) Write(res, SubscriberRemovals.List(c)); break;
                    case "subrules": Write(res, SubRules()); break;
                    case "schedule": Write(res, ScheduleStatus()); break;
                    case "policystatus": Write(res, PolicyStatus()); break;
                    case "me": Write(res, Me()); break;
                    case "admins": Write(res, OwnerOnly(res) ?? AdminList()); break;
                    default: res.StatusCode = 400; Write(res, new { error = "unknown action" }); break;
                }
            }
            catch (Exception ex)
            {
                res.StatusCode = 500;
                AdminAuth.Log("API error (" + action + "): " + ex.Message);
                Write(res, new { error = "Server error. Details were written to App_Data/admin_log.txt." });
            }
        }

        // ------------------------------------------------------------------ GET
        private object Overview()
        {
            var o = new Dictionary<string, object>();
            o["live"] = VisitorTracker.LiveCount();
            o["generated"] = NowPacific().ToString("MMM d, h:mm:ss tt", CultureInfo.InvariantCulture);
            o["mailHost"] = SiteMailer.Host + ":" + SiteMailer.Port;
            o["mailLast"] = SiteMailer.LastLogLine();
            o["pushEnabled"] = PushNotifier.Enabled;

            using (var conn = Open())
            {
                // Visits per Pacific day, last 14 days
                Safe(o, "visits", () =>
                {
                    VisitorTracker.EnsureTable(conn);
                    int offset = (int)Math.Round(Pacific.GetUtcOffset(DateTime.UtcNow).TotalHours); // -7 or -8
                    var since = DateTime.UtcNow.AddDays(-14);
                    var dt = Table(conn, @"SELECT DATE(DATE_ADD(visit_time, INTERVAL @off HOUR)) AS d, COUNT(*) AS views, COUNT(DISTINCT visitor_id) AS visitors
                                           FROM site_visits WHERE visit_time >= @since GROUP BY d ORDER BY d",
                                           P("@off", offset), P("@since", since));
                    var map = dt.Rows.Cast<DataRow>().ToDictionary(r => Convert.ToDateTime(r["d"]).Date, r => r);
                    var today = NowPacific().Date;
                    var days = new List<object>();
                    for (int i = 13; i >= 0; i--)
                    {
                        var day = today.AddDays(-i);
                        DataRow r;
                        map.TryGetValue(day, out r);
                        days.Add(new
                        {
                            date = day.ToString("yyyy-MM-dd"),
                            label = day.ToString("MMM d", CultureInfo.InvariantCulture),
                            views = r == null ? 0 : Convert.ToInt32(r["views"]),
                            visitors = r == null ? 0 : Convert.ToInt32(r["visitors"])
                        });
                    }
                    return days;
                });
                Safe(o, "topZips", () => Top(conn, @"SELECT zip AS name, COUNT(DISTINCT visitor_id) AS n FROM site_visits
                                                      WHERE zip IS NOT NULL AND zip <> '' AND visit_time >= @since GROUP BY zip ORDER BY n DESC LIMIT 8",
                                                      P("@since", DateTime.UtcNow.AddDays(-7))));
                Safe(o, "topReferrers", () => Top(conn, @"SELECT referrer AS name, COUNT(DISTINCT visitor_id) AS n FROM site_visits
                                                      WHERE referrer IS NOT NULL AND referrer <> '' AND visit_time >= @since GROUP BY referrer ORDER BY n DESC LIMIT 8",
                                                      P("@since", DateTime.UtcNow.AddDays(-7))));
                Safe(o, "topPages", () => Top(conn, @"SELECT page AS name, COUNT(*) AS n FROM site_visits
                                                      WHERE visit_time >= @since GROUP BY page ORDER BY n DESC LIMIT 8",
                                                      P("@since", DateTime.UtcNow.AddDays(-7))));
                Safe(o, "fires", () => FirstRow(conn, @"SELECT COUNT(*) AS total,
                                                        SUM(CASE WHEN discovery_time >= DATE_SUB(NOW(), INTERVAL 1 DAY) THEN 1 ELSE 0 END) AS last24h,
                                                        MAX(discovery_time) AS newest FROM wildfire_alerts"));
                Safe(o, "subscribers", () => FirstRow(conn, @"SELECT COUNT(*) AS total,
                                                        SUM(CASE WHEN confirm_email = 1 THEN 1 ELSE 0 END) AS verified,
                                                        SUM(CASE WHEN date_subscribe >= DATE_SUB(NOW(), INTERVAL 7 DAY) THEN 1 ELSE 0 END) AS last7d
                                                        FROM users_subscribe"));
                Safe(o, "alerts", () => FirstRow(conn, @"SELECT SUM(CASE WHEN sent = 1 THEN 1 ELSE 0 END) AS sent,
                                                        SUM(CASE WHEN sent = 0 AND distance_miles <= 50 THEN 1 ELSE 0 END) AS pending,
                                                        SUM(CASE WHEN sent = 1 AND date_checked >= DATE_SUB(NOW(), INTERVAL 7 DAY) THEN 1 ELSE 0 END) AS sent7d
                                                        FROM wildfire_user_distance"));
                Safe(o, "requests", () =>
                {
                    InstallRequests.EnsureTable(conn);
                    return FirstRow(conn, @"SELECT COUNT(*) AS total,
                                            SUM(CASE WHEN status = 'New' THEN 1 ELSE 0 END) AS newCount,
                                            SUM(CASE WHEN created_at >= DATE_SUB(@now, INTERVAL 7 DAY) THEN 1 ELSE 0 END) AS last7d
                                            FROM install_requests", P("@now", InstallRequests.NowPacific()));
                });
                Safe(o, "recentAlerts", () => RowsOn(conn, @"SELECT email_address, fire_name, distance_miles, risk_level, sent, date_checked
                                                        FROM wildfire_user_distance ORDER BY date_checked DESC LIMIT 6"));
            }
            return o;
        }

        private object Live()
        {
            var now = DateTime.UtcNow;
            return new
            {
                count = VisitorTracker.LiveCount(),
                windowSeconds = (int)VisitorTracker.LiveWindow.TotalSeconds,
                visitors = VisitorTracker.GetLive().Select(v => new
                {
                    v.Page, v.Title, v.Zip, v.Place, v.Device, v.Browser, v.Referrer, v.Ip, v.PageViews,
                    onSiteSeconds = (int)(now - v.FirstSeenUtc).TotalSeconds,
                    lastSeenSeconds = (int)(now - v.LastSeenUtc).TotalSeconds
                })
            };
        }

        private List<Dictionary<string, object>> Subscribers()
        {
            using (var c = Open())
            {
                EnsureReminderColumns(c); SubscriberLocation.EnsureColumns(c);
                try { SubscriberRules.ResetReturning(c); } catch (Exception ex) { AdminAuth.Log("Subscriber rule reset: " + ex.Message); }
            }
            var rule = SubscriberRules.Load();
            var rows = Rows(@"SELECT s.*,
                    (SELECT COUNT(*) FROM wildfire_user_distance d WHERE d.email_address = s.email_address AND d.sent = 1) AS alerts_sent
                    FROM users_subscribe s ORDER BY s.date_subscribe DESC LIMIT 10000");
            foreach (var r in rows)
            {
                // Unconfirmed category (Subscribers → Rules): still the same sign-up that was moved
                object ua, uc, vc;
                r.TryGetValue("unconfirmed_at", out ua); r.TryGetValue("unconfirmed_code", out uc); r.TryGetValue("verify_email", out vc);
                string ce = Convert.ToString(r.ContainsKey("confirm_email") ? r["confirm_email"] : null);
                bool confirmed = ce == "1" || string.Equals(ce, "True", StringComparison.OrdinalIgnoreCase);
                bool unconf = !confirmed && ua != null && string.Equals(Convert.ToString(uc), Convert.ToString(vc), StringComparison.Ordinal);
                r["unconfirmed"] = unconf;
                DateTime movedAt; // dates arrive as "yyyy-MM-dd HH:mm:ss" (UTC) from Rows()
                if (unconf && rule.DeleteMonths > 0 &&
                    DateTime.TryParseExact(Convert.ToString(ua), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out movedAt))
                    r["delete_on"] = movedAt.AddMonths(rule.DeleteMonths).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                r.Remove("verify_email"); // never expose verification codes
                r.Remove("unconfirmed_code");
            }

            // Email tracking (EmailTracker): totals + the latest email for each subscriber
            try
            {
                Dictionary<string, Dictionary<string, object>> track;
                using (var c = Open()) track = EmailTracker.Summary(c);
                foreach (var r in rows)
                {
                    Dictionary<string, object> t;
                    if (!track.TryGetValue(Convert.ToString(r["email_address"]) ?? "", out t)) continue;
                    foreach (var kv in t) if (kv.Key != "email") r[kv.Key] = kv.Value;
                }
            }
            catch (Exception ex) { AdminAuth.Log("Email tracking summary: " + ex.Message); }
            return rows;
        }

        private object EmailHistory(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return new { ok = false, message = "Missing email." };
            using (var c = Open()) return new { ok = true, email, rows = EmailTracker.History(c, email) };
        }

        private object Requests()
        {
            using (var conn = Open())
            {
                InstallRequests.EnsureTable(conn);
                var rows = RowsOn(conn, @"SELECT id, created_at, name, phone, email, contact_pref, zip, need, best_time, message, status, updated_at
                                          FROM install_requests ORDER BY created_at DESC LIMIT 2000");
                foreach (var r in rows)
                {
                    r["need_label"] = InstallRequests.Label(InstallRequests.Needs, r["need"] as string);
                    r["time_label"] = InstallRequests.Label(InstallRequests.Times, r["best_time"] as string);
                    r["contact_label"] = InstallRequests.Label(InstallRequests.Contacts, r["contact_pref"] as string);
                }
                return new { statuses = InstallRequests.Statuses, rows };
            }
        }

        // ------------------------------------------------------------------ POST
        private async Task<object> RefreshFires(HttpContext ctx)
        {
            if ((DateTime.UtcNow - _lastFireRefreshUtc).TotalSeconds < 60)
                return new { ok = false, message = "A refresh just ran. Try again in a minute." };
            _lastFireRefreshUtc = DateTime.UtcNow;
            await new AddWildFire().SaveWildfiresAsync();
            AdminAuth.Log("Fire data refreshed by " + ctx.User.Identity.Name);
            return new { ok = true, message = "Wildfire data refreshed from ArcGIS." };
        }

        /// <param name="notify">Pending (never confirmed) sign-ups only: email them that they were removed and can sign up again.</param>
        private object DeleteSubscriber(HttpContext ctx, string email, bool notify = false)
        {
            if (string.IsNullOrWhiteSpace(email)) return new { ok = false, message = "Missing email." };
            email = email.Trim();
            int removed;
            string noticeMsg = "";
            using (var conn = Open())
            {
                var row = FirstRow(conn, "SELECT confirm_email FROM users_subscribe WHERE email_address = @e LIMIT 1", P("@e", email));
                if (row.Count == 0) return new { ok = false, message = "Subscriber not found." };
                string ce = Convert.ToString(row["confirm_email"]);
                bool pending = !(ce == "1" || string.Equals(ce, "True", StringComparison.OrdinalIgnoreCase));

                string notice = null;
                if (notify && pending)
                {
                    string err;
                    bool sent = SubscriberRemovals.SendRemovedNotice(email, out err);
                    notice = sent ? "sent" : "failed";
                    noticeMsg = sent ? " They were emailed that they've been removed." : " The removal email couldn't be sent: " + err;
                }
                // Onto the removal list first (it copies ZIP / status / sign-up date from the row)
                SubscriberRemovals.Record(conn, email, pending ? SubscriberRemovals.ReasonUnconfirmed : SubscriberRemovals.ReasonAdmin, _me.Username, notice);

                removed = Exec(conn, "DELETE FROM users_subscribe WHERE email_address = @e", P("@e", email));
                // drop alerts still waiting to be sent so they don't go out after unsubscribing
                Exec(conn, "DELETE FROM wildfire_user_distance WHERE email_address = @e AND sent = 0", P("@e", email));
                // and their email delivery records (privacy policy: kept until unsubscribe or 13 months)
                try { Exec(conn, "DELETE FROM email_log WHERE email = @e", P("@e", email.Trim().ToLowerInvariant())); }
                catch (MySqlException ex) when (ex.Number == 1146) { /* table not created yet */ }
            }
            AdminAuth.Log("Subscriber removed by " + ctx.User.Identity.Name + ": " + email + (noticeMsg.Length > 0 ? " (" + noticeMsg.Trim() + ")" : ""));
            return new { ok = removed > 0, message = removed > 0 ? email + " removed and added to the removal list." + noticeMsg : "Subscriber not found." };
        }

        // ------------------------------------------------------------------ subscriber details (pop-up)
        private async Task<object> SubscriberDetail(string email)
        {
            email = (email ?? "").Trim();
            if (email.Length == 0) return new { ok = false, message = "Missing email." };
            Dictionary<string, object> sub, alertTotals, app = null;
            List<Dictionary<string, object>> alerts, emails = new List<Dictionary<string, object>>();
            bool suppressed;
            using (var c = Open())
            {
                EnsureReminderColumns(c);
                SubscriberLocation.EnsureColumns(c);
                sub = FirstRow(c, "SELECT * FROM users_subscribe WHERE email_address = @e LIMIT 1", P("@e", email));
                if (sub.Count == 0) return new { ok = false, message = "Subscriber not found. They may have been removed." };
                sub.Remove("verify_email"); // never shown
                sub.Remove("unconfirmed_code");

                alertTotals = FirstRow(c, @"SELECT COUNT(*) AS total, SUM(CASE WHEN sent = 1 THEN 1 ELSE 0 END) AS sent
                                           FROM wildfire_user_distance WHERE email_address = @e", P("@e", email));
                alerts = RowsOn(c, @"SELECT fire_name, distance_miles, risk_level, home_location, sent, date_checked
                                    FROM wildfire_user_distance WHERE email_address = @e ORDER BY date_checked DESC LIMIT 8", P("@e", email));
                try { emails = EmailTracker.History(c, email); if (emails.Count > 10) emails = emails.GetRange(0, 10); }
                catch (Exception ex) { AdminAuth.Log("Subscriber details, email history: " + ex.Message); }
                try
                {
                    // Phone app / chat account with the same email
                    var a = FirstRow(c, @"SELECT u.display_name, u.created_at, u.banned,
                            (SELECT COUNT(*) FROM app_devices d WHERE d.user_id = u.id) AS phones,
                            (SELECT GROUP_CONCAT(DISTINCT d.platform) FROM app_devices d WHERE d.user_id = u.id) AS platforms,
                            (SELECT MAX(d.last_seen_at) FROM app_devices d WHERE d.user_id = u.id) AS app_last_seen,
                            (SELECT COUNT(*) FROM chat_members m WHERE m.user_id = u.id AND m.removed = 0) AS chat_groups
                            FROM chat_users u WHERE u.email = @e LIMIT 1", P("@e", email.ToLowerInvariant()));
                    if (a.Count > 0) app = a;
                }
                catch (MySqlException) { /* community tables not created yet */ }
            }
            suppressed = Unsubscribe.IsSuppressed(email);

            string place = null;
            string zip = SubscriberLocation.FiveDigit(Convert.ToString(sub.ContainsKey("zipcode") ? sub["zipcode"] : null));
            if (zip != null)
            {
                var zp = await SubscriberLocation.LookupZipAsync(zip); // cached for 30 days
                if (zp != null) place = zp.Place;
            }
            return new { ok = true, sub, place, alerts, alertTotals, emails, app, suppressed };
        }

        // ------------------------------------------------------------------ privacy policy update email (owners)
        private object PolicyStatus()
        {
            int verified = 0, pending = 0;
            try
            {
                using (var c = Open())
                {
                    verified = PolicyMailJob.Recipients(c, false).Count;
                    pending = PolicyMailJob.Recipients(c, true).Count - verified;
                }
            }
            catch (Exception ex) { AdminAuth.Log("Policy email count: " + ex.Message); }
            return new { job = PolicyMailJob.Status(), verified, pending, subject = PolicyMailJob.DefaultSubject, message = PolicyMailJob.DefaultMessage };
        }

        private object PolicyEmail(string subject, string message, bool includePending)
        {
            subject = (subject ?? "").Trim();
            message = (message ?? "").Trim();
            if (subject.Length < 5 || subject.Length > 150) return new { ok = false, message = "Write a subject (5 to 150 characters)." };
            if (message.Length < 20 || message.Length > 5000) return new { ok = false, message = "Write the message (20 to 5,000 characters)." };
            if (PolicyMailJob.Running) return new { ok = false, message = "The policy email is already being sent. Check the progress bar." };
            List<string> to;
            using (var c = Open()) to = PolicyMailJob.Recipients(c, includePending);
            if (to.Count == 0) return new { ok = false, message = "Nobody to email: no subscribers who accept emails." };
            PolicyMailJob.Start(to, subject, message, _me.Username);
            AdminAuth.Log("Privacy policy email started by " + _me.Username + " to " + to.Count + (includePending ? " (including pending)" : ""));
            return new { ok = true, count = to.Count, message = "Sending to " + to.Count + " subscriber" + (to.Count == 1 ? "" : "s") + " in the background (about " + Math.Max(1, to.Count * 2 / 60) + " min)." };
        }

        // ------------------------------------------------------------------ subscriber rules (Unconfirmed category)
        private object SubRules()
        {
            var cfg = SubscriberRules.Load();
            Dictionary<string, object> preview;
            using (var c = Open()) preview = SubscriberRules.Preview(c, cfg);
            string last = SiteSettings.Get(SubscriberRules.KeyLastRun);
            string[] lp = (last ?? "").Split(new[] { '|' }, 3);
            return new
            {
                ok = true,
                enabled = cfg.Enabled, reminders = cfg.Reminders, graceDays = cfg.GraceDays, deleteMonths = cfg.DeleteMonths, notify = cfg.Notify,
                canEdit = _me.IsOwner,
                preview,
                lastRun = lp.Length == 3 ? new { at = lp[0], by = lp[1], result = lp[2] } : null
            };
        }

        private object SaveSubRules(System.Collections.Specialized.NameValueCollection f)
        {
            var cfg = new SubscriberRules.Config
            {
                Enabled = f["enabled"] == "1",
                Reminders = SubscriberRules.Int(f["reminders"], 3, 1, 10),
                GraceDays = SubscriberRules.Int(f["graceDays"], 7, 0, 90),
                DeleteMonths = SubscriberRules.Int(f["deleteMonths"], 12, 0, 60),
                Notify = f["notify"] == "1"
            };
            SubscriberRules.Save(cfg, _me.Username);
            AdminAuth.Log("Subscriber rule saved by " + _me.Username + ": " + (cfg.Enabled ? "on" : "off") + ", after " + cfg.Reminders + " reminders + " + cfg.GraceDays +
                          " days, delete after " + (cfg.DeleteMonths == 0 ? "never" : cfg.DeleteMonths + " months") + ", notify " + (cfg.Notify ? "yes" : "no"));
            return new { ok = true, message = "Rule saved." + (cfg.Enabled ? " It runs automatically once a day." : " It's switched off.") };
        }

        // ------------------------------------------------------------------ Schedule tab (ReminderSchedule.cs)
        private object ScheduleStatus()
        {
            var c = ReminderSchedule.Load();
            var rule = SubscriberRules.Load();
            var now = ReminderSchedule.NowLocal;
            var next = c.Enabled ? ReminderSchedule.NextSlot(c, now) : null;
            var counts = new List<object>();
            int unconfirmed = 0, dueNow = 0, readyToMove = 0;
            using (var conn = Open())
            {
                if (EnsureReminderColumns(conn) && SubscriberRules.EnsureColumns(conn))
                {
                    SubscriberRules.ResetReturning(conn);
                    // Pending (not Unconfirmed) by number of reminders received; everything at or above the maximum is one group
                    using (var cmd = new MySqlCommand(@"SELECT LEAST(reminder_count, @max) AS n, COUNT(*) AS c FROM users_subscribe
                            WHERE (confirm_email IS NULL OR confirm_email = 0) AND unconfirmed_at IS NULL GROUP BY LEAST(reminder_count, @max) ORDER BY n", conn))
                    {
                        cmd.Parameters.AddWithValue("@max", rule.Reminders);
                        using (var rd = cmd.ExecuteReader())
                            while (rd.Read()) counts.Add(new { reminders = Convert.ToInt32(rd["n"]), count = Convert.ToInt32(rd["c"]) });
                    }
                    using (var cmd = new MySqlCommand("SELECT COUNT(*) FROM users_subscribe WHERE (confirm_email IS NULL OR confirm_email = 0) AND unconfirmed_at IS NOT NULL", conn))
                        unconfirmed = Convert.ToInt32(cmd.ExecuteScalar());
                    dueNow = ReminderJob.Pending(conn, rule.Reminders, ReminderSchedule.GapHours(c), ReminderMaxAgeDays, ReminderBatchMax).Count;
                    var pv = SubscriberRules.Preview(conn, rule);
                    object tm; if (pv.TryGetValue("toMove", out tm)) readyToMove = Convert.ToInt32(tm);
                }
            }
            return new
            {
                ok = true,
                canEdit = _me.IsOwner,
                enabled = c.Enabled, mode = c.Mode, everyDays = c.EveryDays, time = c.Time, start = c.Start, dates = c.Dates,
                maxReminders = rule.Reminders, graceDays = rule.GraceDays,
                zone = ReminderSchedule.ZoneName,
                now = now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                next = next.HasValue ? next.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null,
                lastSlot = SiteSettings.Get(ReminderSchedule.KeyLastSlot),
                counts, unconfirmed, dueNow, readyToMove,
                job = ReminderJob.Status(),
                history = ReminderSchedule.History()
            };
        }

        private object SaveSchedule(System.Collections.Specialized.NameValueCollection f)
        {
            var c = new ReminderSchedule.Config
            {
                Enabled = f["enabled"] == "1",
                Mode = f["mode"] == "dates" ? "dates" : "interval",
                EveryDays = SubscriberRules.Int(f["everyDays"], 3, 1, 60),
                Time = ReminderSchedule.CleanTime(f["time"]),
                Start = ReminderSchedule.CleanDate(f["start"]),
                Dates = ReminderSchedule.ParseDates(f["dates"])
            };
            if (c.Time == null) return new { ok = false, message = "Enter a time like 09:00." };
            if (c.Mode == "interval" && c.Start == null) return new { ok = false, message = "Pick a start date." };
            if (c.Mode == "dates" && c.Dates.Count == 0) return new { ok = false, message = "Add at least one date." };
            ReminderSchedule.Save(c, _me.Username);

            // Maximum reminders / days before moving: same settings as Subscribers → Rules
            var rule = SubscriberRules.Load();
            rule.Reminders = SubscriberRules.Int(f["maxReminders"], rule.Reminders, 1, 10);
            rule.GraceDays = SubscriberRules.Int(f["graceDays"], rule.GraceDays, 0, 90);
            SubscriberRules.Save(rule, _me.Username);

            // Start counting from now: a time slot that has already passed doesn't fire the moment the schedule is saved
            var latest = ReminderSchedule.LatestSlot(ReminderSchedule.Load(), ReminderSchedule.NowLocal);
            if (latest.HasValue)
            {
                string key = latest.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                if (string.Compare(SiteSettings.Get(ReminderSchedule.KeyLastSlot) ?? "", key, StringComparison.Ordinal) < 0)
                    SiteSettings.Save(new Dictionary<string, string> { { ReminderSchedule.KeyLastSlot, key } }, _me.Username);
            }
            AdminAuth.Log("Reminder schedule saved by " + _me.Username + ": " + (c.Enabled ? "on" : "off") + ", " +
                          (c.Mode == "dates" ? "dates " + string.Join(",", c.Dates) : "every " + c.EveryDays + " days from " + c.Start) + " at " + c.Time +
                          ", max " + rule.Reminders + " reminders, move after " + rule.GraceDays + " days");
            return new { ok = true, message = c.Enabled ? "Schedule saved and on." : "Schedule saved (off)." };
        }

        private object RunScheduleNow()
        {
            if (ReminderJob.Running) return new { ok = false, message = "Reminders are already being sent. Check the progress below." };
            var r = ReminderSchedule.RunNow(_me.Username, null);
            if (r.Note != null && r.Note.StartsWith("Failed")) return new { ok = false, message = r.Note };
            return new { ok = true, message = r.Moved + " moved to Unconfirmed. " + (r.Queued > 0 ? "Sending " + r.Queued + " reminder" + (r.Queued == 1 ? "" : "s") + " in the background." : "Nobody due for a reminder.") };
        }

        private object MoveUnconfirmed(string emails, string to)
        {
            var list = (emails ?? "").Split(new[] { '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Trim()).Where(e => e.Length > 0 && e.Length <= 255).Distinct(StringComparer.OrdinalIgnoreCase).Take(1000).ToList();
            if (list.Count == 0) return new { ok = false, message = "Select at least one pending subscriber." };
            bool toUnc = to != "pending";
            int n;
            using (var c = Open()) n = SubscriberRules.MoveManual(c, list, toUnc);
            AdminAuth.Log(_me.Username + " moved " + n + " of " + list.Count + " selected subscriber(s) " + (toUnc ? "to Unconfirmed" : "back to Pending"));
            int skipped = list.Count - n;
            string msg = n + " moved " + (toUnc ? "to Unconfirmed." : "back to Pending (fresh reminder count).") +
                         (skipped > 0 ? " " + skipped + " skipped (" + (toUnc ? "verified or already Unconfirmed" : "not Unconfirmed") + ")." : "");
            return new { ok = n > 0, message = msg };
        }

        private object RunSubRules()
        {
            SubscriberRules.Result r;
            using (var c = Open()) r = SubscriberRules.Run(c, SubscriberRules.Load(), _me.Username);
            AdminAuth.Log("Subscriber rule run by " + _me.Username + ": " + r);
            return new { ok = r.Error == null, message = r.Error == null ? "Done: " + r + "." : r.ToString() };
        }

        // ------------------------------------------------------------------ verification reminders
        // Limits (so nobody gets spammed and the mail server isn't flagged):
        //   • one reminder per person per 24 hours (button), 7 days apart for "Remind all pending"
        //   • "Remind all" skips people already reminded 3 times or who signed up more than a year ago
        //   • "Send all reminders" sends to everyone eligible in one go, one every 3 seconds, in the background
        public const int ReminderBatchMax = 5000, ReminderMaxCount = 3, ReminderBulkGapDays = 7, ReminderMaxAgeDays = 365;
        private static volatile bool _reminderColsReady;

        /// <summary>Adds reminder_count / reminder_sent_at to users_subscribe once (needs ALTER permission).</summary>
        public static bool EnsureReminderColumns(MySqlConnection c)
        {
            if (_reminderColsReady) return true;
            try
            {
                using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                                                   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users_subscribe' AND COLUMN_NAME = 'reminder_count'", c))
                {
                    if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                        using (var alter = new MySqlCommand("ALTER TABLE users_subscribe ADD COLUMN reminder_count INT NOT NULL DEFAULT 0, ADD COLUMN reminder_sent_at DATETIME NULL", c))
                            alter.ExecuteNonQuery();
                }
                _reminderColsReady = true;
            }
            catch (MySqlException ex) when (ex.Number == 1060) { _reminderColsReady = true; } // added by another request
            catch (Exception ex) { AdminAuth.Log("Reminder columns: " + ex.Message); }
            return _reminderColsReady;
        }

        private object RemindSubscriber(string email)
        {
            email = (email ?? "").Trim();
            if (email.Length == 0) return new { ok = false, message = "Missing email." };
            if (!RequestGuard.Allow("admremind", 30, TimeSpan.FromMinutes(10))) return new { ok = false, message = "Too many reminders at once. Wait a few minutes." };
            using (var c = Open())
            {
                if (!EnsureReminderColumns(c)) return new { ok = false, message = "Couldn't prepare the subscribers table (see App_Data/admin_log.txt)." };
                var r = FirstRow(c, "SELECT email_address, confirm_email, verify_email, date_subscribe, reminder_count, reminder_sent_at FROM users_subscribe WHERE email_address = @e LIMIT 1", P("@e", email));
                if (r.Count == 0) return new { ok = false, message = "Subscriber not found." };
                if (Convert.ToString(r["confirm_email"]) == "1" || string.Equals(Convert.ToString(r["confirm_email"]), "True", StringComparison.OrdinalIgnoreCase))
                    return new { ok = false, message = email + " is already verified." };
                DateTime last;
                if (r["reminder_sent_at"] != null && DateTime.TryParse(Convert.ToString(r["reminder_sent_at"], CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out last)
                    && DateTime.UtcNow - last < TimeSpan.FromHours(24))
                    return new { ok = false, message = "A reminder already went to " + email + " in the last 24 hours." };

                string error;
                bool sent = ReminderJob.SendOne(c, email, Convert.ToString(r["verify_email"]), r["date_subscribe"], out error);
                AdminAuth.Log("Verification reminder to " + email + " by " + _me.Username + ": " + (sent ? "sent" : "FAILED " + error));
                return new { ok = sent, message = sent ? "Reminder sent to " + email + "." : "Couldn't send: " + error };
            }
        }

        private object RemindAllPending()
        {
            if (ReminderJob.Running) return new { ok = false, message = "Reminders are already being sent. Check the progress bar." };
            List<ReminderJob.Item> list;
            int max = SubscriberRules.Load().Reminders;
            using (var c = Open())
            {
                if (!EnsureReminderColumns(c) || !SubscriberRules.EnsureColumns(c)) return new { ok = false, message = "Couldn't prepare the subscribers table (see App_Data/admin_log.txt)." };
                list = ReminderJob.Pending(c, max, ReminderBulkGapDays * 24, ReminderMaxAgeDays, ReminderBatchMax);
            }
            if (list.Count == 0) return new { ok = false, message = "Nobody to remind right now. Everyone pending was reminded in the last " + ReminderBulkGapDays + " days, already got " + max + " reminders, or signed up over a year ago." };
            ReminderJob.Start(list, _me.Username);
            return new { ok = true, count = list.Count, message = "Sending " + list.Count + " reminder" + (list.Count == 1 ? "" : "s") + " in the background (about " + Math.Max(1, list.Count * 3 / 60) + " min)." };
        }

        private object DeleteUpdate(HttpContext ctx, string fire, string text, string posted)
        {
            DateTime when;
            if (string.IsNullOrEmpty(fire) || text == null || !DateTime.TryParseExact(posted, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out when))
                return new { ok = false, message = "Missing data." };
            int removed;
            using (var conn = Open())
                removed = Exec(conn, "DELETE FROM fire_comments WHERE fire_name = @f AND comment_text = @t AND post_date = @d LIMIT 1",
                               P("@f", fire), P("@t", text), P("@d", when));
            if (removed > 0) WildFireAlert.BumpCommentsVersion();
            AdminAuth.Log("Community update deleted by " + ctx.User.Identity.Name + " on '" + fire + "'");
            return new { ok = removed > 0, message = removed > 0 ? "Update deleted." : "Update not found." };
        }

        private object TestEmail(HttpContext ctx, string to)
        {
            to = string.IsNullOrWhiteSpace(to) ? SiteMailer.OwnerAddress : to.Trim();
            if (!RequestGuard.Allow("admintestmail", 10, TimeSpan.FromMinutes(10))) return new { ok = false, message = "Too many test emails. Wait a few minutes." };
            string error;
            bool ok = SiteMailer.TrySend(to, "WildFireCheck test email",
                SiteMailer.Wrap("Email is working", "<p style=\"font:15px/1.5 Arial,sans-serif;color:#474d55;\">This test was sent from the admin panel at " +
                    HttpUtility.HtmlEncode(NowPacific().ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture)) + " (Pacific).</p>", "Test email"),
                "This is a test email from the WildFireCheck admin panel.", out error);
            AdminAuth.Log("Test email to " + to + " by " + ctx.User.Identity.Name + ": " + (ok ? "sent" : error));
            return new { ok, message = ok ? "Sent to " + to + " via " + SiteMailer.Host + ". Check the inbox (and spam folder)." : "Failed: " + error };
        }

        // ------------------------------------------------------------------ my account
        private object Me()
        {
            return new
            {
                username = _me.Username,
                email = _me.Email,
                role = _me.Role,
                builtIn = _me.IsBuiltIn,
                owner = _me.IsOwner
            };
        }

        private object ChangePassword(HttpContext ctx, string current, string password)
        {
            if (_me.IsBuiltIn)
                return new { ok = false, message = "The built-in account's password lives in Web.config. Clear AdminPasswordHash there and publish to set a new one." };
            string ip = RequestGuard.ClientIp(ctx.Request);
            if (!RequestGuard.Allow("admchpw:" + _me.Username, 5, TimeSpan.FromMinutes(15))) return new { ok = false, message = "Too many attempts. Wait 15 minutes." };

            var fresh = AdminUsers.FindById(_me.Id);
            if (fresh == null || !AdminAuth.VerifyPassword(current, fresh.PasswordHash))
                return new { ok = false, message = "Your current password is incorrect." };
            string problem = AdminAuth.CheckPolicy(password, _me.Username);
            if (problem != null) return new { ok = false, message = problem };
            if (AdminAuth.VerifyPassword(password, fresh.PasswordHash)) return new { ok = false, message = "Choose a password different from your current one." };

            fresh.Stamp = AdminUsers.SetPassword(_me.Id, password);
            AdminAuth.SignIn(ctx, fresh); // new cookie for this browser; other devices are signed out
            AdminAuth.Log("Password changed by " + _me.Username + " from " + ip);
            return new { ok = true, message = "Password changed. Any other devices were signed out." };
        }

        private object SetMyEmail(string email)
        {
            if (_me.IsBuiltIn) return new { ok = false, message = "The built-in account uses Smtp:Owner from Web.config as its email." };
            email = (email ?? "").Trim();
            if (email.Length > 0 && !AdminUsers.ValidEmail(email)) return new { ok = false, message = "That email address doesn't look right." };
            AdminUsers.SetEmail(_me.Id, email);
            AdminAuth.Forget(_me.Username);
            AdminAuth.Log("Email changed by " + _me.Username);
            return new { ok = true, message = email.Length > 0 ? "Email saved. Password reset links will go there." : "Email removed. You won't be able to reset your password by email." };
        }

        // ------------------------------------------------------------------ admin users (owners only)
        private object OwnerOnly(HttpResponse res)
        {
            if (_me.IsOwner) return null;
            res.StatusCode = 403;
            return new { ok = false, error = "Only owners can manage admin users.", message = "Only owners can manage admin users." };
        }

        private object AdminList()
        {
            var rows = AdminUsers.List();
            return new
            {
                builtIn = new { username = AdminAuth.Username, email = SiteMailer.OwnerAddress },
                me = _me.Username,
                rows
            };
        }

        private object AdminCreate(HttpContext ctx, string username, string email, string role)
        {
            username = (username ?? "").Trim();
            email = (email ?? "").Trim();
            string problem = AdminUsers.CheckUsername(username);
            if (problem != null) return new { ok = false, message = problem };
            if (email.Length > 0 && !AdminUsers.ValidEmail(email)) return new { ok = false, message = "That email address doesn't look right." };
            if (Array.IndexOf(AdminUsers.Roles, role) < 0) role = "admin";
            if (AdminUsers.Find(username) != null) return new { ok = false, message = "That username is already taken." };

            int id;
            string token = AdminUsers.Create(username, email, role, _me.Username, out id);
            string url = AdminUsers.SetPasswordUrl(ctx.Request, token);
            string err = null;
            bool sent = email.Length > 0 && AdminUsers.SendLink(new AdminAccount { Id = id, Username = username, Email = email, Role = role }, url, "invite", out err);
            AdminAuth.Log("Admin user '" + username + "' (" + role + ") created by " + _me.Username + (email.Length == 0 ? "" : sent ? ", invite emailed" : ", invite email FAILED: " + err));
            return new
            {
                ok = true,
                link = url,
                emailed = sent,
                hours = AdminUsers.InviteHours,
                message = sent ? "Admin added. We emailed " + email + " a link to set their password."
                               : "Admin added. " + (email.Length == 0 ? "" : "The email couldn't be sent (" + err + "). ") + "Send them the link below."
            };
        }

        private object AdminUpdate(string idS, string email, string role, string disabledS)
        {
            int id;
            if (!int.TryParse(idS, out id)) return new { ok = false, message = "Invalid request." };
            var a = AdminUsers.FindById(id);
            if (a == null) return new { ok = false, message = "That admin no longer exists." };

            email = email == null ? a.Email : email.Trim();
            if (email.Length > 0 && !AdminUsers.ValidEmail(email)) return new { ok = false, message = "That email address doesn't look right." };
            role = string.IsNullOrEmpty(role) ? a.Role : role;
            if (Array.IndexOf(AdminUsers.Roles, role) < 0) return new { ok = false, message = "Invalid role." };
            bool disabled = disabledS == null ? a.Disabled : disabledS == "1";

            if (a.Id == _me.Id && !_me.IsBuiltIn && (role != a.Role || disabled))
                return new { ok = false, message = "You can't change your own role or disable yourself. Ask another owner." };

            bool rotate = role != a.Role || disabled != a.Disabled;
            AdminUsers.Update(id, email, role, disabled, rotate);
            AdminAuth.Forget(a.Username);
            AdminAuth.Log("Admin user '" + a.Username + "' updated by " + _me.Username + ": role=" + role + ", disabled=" + disabled + ", email=" + email);
            string msg = disabled != a.Disabled ? (disabled ? a.Username + " is disabled and was signed out." : a.Username + " can sign in again.")
                       : role != a.Role ? a.Username + " is now " + (role == "owner" ? "an owner" : "an admin") + "."
                       : "Saved.";
            return new { ok = true, message = msg };
        }

        private object AdminReset(HttpContext ctx, string idS)
        {
            int id;
            if (!int.TryParse(idS, out id)) return new { ok = false, message = "Invalid request." };
            var a = AdminUsers.FindById(id);
            if (a == null) return new { ok = false, message = "That admin no longer exists." };
            if (a.Id == _me.Id && !_me.IsBuiltIn) return new { ok = false, message = "Use My account to change your own password." };

            string token = AdminUsers.IssueReset(a.Id, AdminUsers.InviteHours, true);
            AdminAuth.Forget(a.Username);
            string url = AdminUsers.SetPasswordUrl(ctx.Request, token);
            string err = null;
            bool sent = AdminUsers.ValidEmail(a.Email) && AdminUsers.SendLink(a, url, "reset", out err);
            AdminAuth.Log("Password reset for '" + a.Username + "' by " + _me.Username + (sent ? ", link emailed" : ", link not emailed" + (err == null ? "" : ": " + err)));
            return new
            {
                ok = true,
                link = url,
                emailed = sent,
                hours = AdminUsers.InviteHours,
                message = "Password reset. " + a.Username + " was signed out and their old password no longer works. " +
                          (sent ? "We emailed them a link to choose a new one." : "Send them the link below.")
            };
        }

        private object AdminDelete(string idS)
        {
            int id;
            if (!int.TryParse(idS, out id)) return new { ok = false, message = "Invalid request." };
            var a = AdminUsers.FindById(id);
            if (a == null) return new { ok = false, message = "That admin no longer exists." };
            if (a.Id == _me.Id && !_me.IsBuiltIn) return new { ok = false, message = "You can't delete your own account." };
            AdminUsers.Delete(id);
            AdminAuth.Forget(a.Username);
            AdminAuth.Log("Admin user '" + a.Username + "' deleted by " + _me.Username);
            return new { ok = true, message = a.Username + " was removed and signed out." };
        }

        private object TestPush(string to)
        {
            to = (to ?? "").Trim();
            if (to.Length == 0) return new { ok = false, message = "Enter the email the person signed in to the app with." };
            if (!PushNotifier.Enabled) return new { ok = false, message = "Push isn't set up yet: add App_Data/firebase-service-account.json and set Push:Enabled to true in Web.config (see Docs/MOBILE-SETUP.md)." };
            if (!RequestGuard.Allow("admtestpush", 10, TimeSpan.FromMinutes(10))) return new { ok = false, message = "Too many test notifications. Wait a few minutes." };
            int sent;
            try
            {
                sent = PushNotifier.SendToEmail(to, "🔥 WildFireCheck test notification", "Notifications are working on this phone. Real alerts look like this.",
                                                new Dictionary<string, string> { { "type", "test" } });
            }
            catch (Exception ex) { return new { ok = false, message = "Failed: " + ex.Message }; }
            AdminAuth.Log("Test push to " + to + " by " + _me.Username + ": " + sent + " phone(s)");
            return sent > 0
                ? new { ok = true, message = "Sent to " + sent + " phone(s) signed in as " + to + "." }
                : new { ok = false, message = "No phone is registered for " + to + ". Sign in to the app with that email and allow notifications. Details: App_Data/push_log.txt" };
        }

        /// <summary>
        /// Admin → Overview → "Send a message to the app". Saves the text to the person's bell list in the app
        /// (so it shows even if notifications are blocked) and sends it as a phone notification when push is on.
        /// </summary>
        /// <summary>
        /// Admin → Overview → "Send a message to the app/web users".
        ///   channel "app":  saved to the person's bell in the iPhone/Android app + phone notification (needs an app account)
        ///   channel "web":  sent as an email (tracked: sent / opened / clicked)
        ///   channel "both": both of the above
        /// </summary>
        private object SendAppMessage(string to, string title, string message, string channel)
        {
            to = (to ?? "").Trim().ToLowerInvariant();
            title = (title ?? "").Trim();
            message = (message ?? "").Trim();
            channel = (channel ?? "app").Trim().ToLowerInvariant();
            if (channel != "web" && channel != "both") channel = "app";
            bool toApp = channel != "web", toWeb = channel != "app";
            if (to.Length == 0 || to.IndexOf('@') < 1) return new { ok = false, message = "Enter the person's email address." };
            if (message.Length == 0) return new { ok = false, message = "Type a message." };
            if (title.Length == 0) title = "WildFireCheck";
            if (title.Length > 100) title = title.Substring(0, 100);
            if (message.Length > 600) return new { ok = false, message = "Keep the message under 600 characters." };
            if (!RequestGuard.Allow("admappmsg", 30, TimeSpan.FromMinutes(10))) return new { ok = false, message = "Too many messages. Wait a few minutes." };

            var parts = new List<string>();
            bool anyOk = false, pushed = false, emailed = false;

            if (toApp)
            {
                bool hasAccount;
                using (var c = Community.Open())
                using (var cmd = new MySqlCommand("SELECT COUNT(*) FROM chat_users WHERE email = @e", c))
                {
                    cmd.Parameters.AddWithValue("@e", to);
                    hasAccount = Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }
                if (!hasAccount)
                {
                    if (!toWeb) return new { ok = false, message = "No app account uses " + to + ". Choose \"Web (email)\", or sign in to the app with that email first." };
                    parts.Add("Phone app: no app account uses this email, so nothing was sent to the app.");
                }
                else
                {
                    PushNotifier.SaveMessage(to, title, message, _me.Username);
                    anyOk = true;
                    if (!PushNotifier.Enabled)
                        parts.Add("Phone app: saved to the bell. Phone notifications are off (Push:Enabled or the Firebase key), so nothing popped up.");
                    else
                    {
                        int n;
                        try { n = PushNotifier.SendToEmail(to, title, message, new Dictionary<string, string> { { "type", "message" } }); }
                        catch (Exception ex) { n = 0; PushNotifier.Log("ERROR message to " + to + ": " + ex.Message); }
                        pushed = n > 0;
                        parts.Add(pushed
                            ? "Phone app: saved to the bell and sent to " + n + " phone" + (n == 1 ? "" : "s") + "."
                            : "Phone app: saved to the bell, but no phone received a notification (none registered, or Firebase refused it; see App_Data/push_log.txt).");
                    }
                }
            }

            if (toWeb && Unsubscribe.IsSuppressed(to))
            {
                parts.Add("Email: not sent, " + to + " unsubscribed from WildFireCheck emails.");
                toWeb = false;
            }
            if (toWeb)
            {
                string body = HttpUtility.HtmlEncode(message).Replace("\r\n", "\n").Replace("\n", "<br>");
                string inner =
                    "<p style=\"margin:0 0 16px;font:15px/1.6 Arial,Helvetica,sans-serif;color:#474d55;\">" + body + "</p>" +
                    "<p style=\"margin:20px 0 6px;\"><a href=\"https://www.wildfirecheck.com/\" style=\"display:inline-block;background:#ee5a2b;color:#fff;font:bold 14px Arial,sans-serif;text-decoration:none;padding:12px 22px;border-radius:999px;\">Open WildFireCheck</a></p>";
                string error;
                string tok;
                emailed = EmailTracker.SendTracked(to, "message", title, SiteMailer.Wrap(title, inner, message.Length > 90 ? message.Substring(0, 90) + "…" : message, to),
                                                   message + "\n\nhttps://www.wildfirecheck.com/\n\n" + Unsubscribe.FooterText(to), out error, out tok, null, "WildFireCheck", Unsubscribe.Link(to));
                if (emailed) anyOk = true;
                parts.Add(emailed ? "Email: sent to " + to + " (see Subscribers → History for opened / clicked)." : "Email: failed – " + error);
            }

            AdminAuth.Log("Message (" + channel + ") to " + to + " by " + _me.Username + (pushed ? ", pushed" : "") + (emailed ? ", emailed" : ""));
            return new { ok = anyOk, pushed, emailed, message = string.Join(" ", parts) };
        }

        // ------------------------------------------------------------------ alerts sent (report)
        private object AlertsSent()
        {
            using (var conn = Open())
            {
                bool cols = SendEmailAlert.EnsureDeliveryColumns(conn);
                try { EmailTracker.EnsureTable(conn); } catch { cols = false; }
                return RowsOn(conn, cols
                    ? @"SELECT d.*, l.status AS email_log_status, l.error AS email_error, l.opened_at, l.open_count, l.clicked_at, l.click_count
                        FROM wildfire_user_distance d LEFT JOIN email_log l ON l.token = d.email_token
                        ORDER BY d.date_checked DESC LIMIT 1000"
                    : "SELECT * FROM wildfire_user_distance ORDER BY date_checked DESC LIMIT 1000");
            }
        }

        // ------------------------------------------------------------------ settings (owners only)
        // Email sending: Admin → Settings. Saved values win over Web.config; an empty field means "use Web.config".
        private static readonly string[] MailKeys = { "Smtp:Host", "Smtp:Port", "Smtp:EnableSsl", "Smtp:User", "Smtp:Password", "Smtp:From", "Smtp:FromName", "Smtp:Owner", "Smtp:AllowCertNameMismatch" };

        // ------------------------------------------------------------------ database connection (Settings, owners)
        /// <summary>
        /// Opens a fresh connection to the database and reports what happened: how long it took, the MySQL version and
        /// server time, the main tables with their row counts, and, when it fails, the error in plain English with what to check.
        /// The password is never sent back.
        /// </summary>
        private object DbStatus()
        {
            var cs = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"];
            if (cs == null || string.IsNullOrWhiteSpace(cs.ConnectionString))
                return new { ok = false, configured = false, message = "There is no database connection string named usersearch_on_site_data_wildfirecon in Web.config." };

            MySqlConnectionStringBuilder b;
            try { b = new MySqlConnectionStringBuilder(cs.ConnectionString); }
            catch (Exception ex) { return new { ok = false, configured = true, message = "The connection string in Web.config can't be read: " + ex.Message }; }
            var target = new { server = b.Server, port = b.Port, database = b.Database, user = b.UserID, ssl = b.SslMode.ToString(), timeout = b.ConnectionTimeout };

            // A separate test connection: short timeout, and not taken from the pool (so it really connects)
            var tb = new MySqlConnectionStringBuilder(cs.ConnectionString) { ConnectionTimeout = 10, Pooling = false };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long openMs = 0, queryMs = 0;
            string version = null, serverTime = null, serverUtc = null, threads = null, maxConn = null;
            var tables = new List<object>();
            try
            {
                using (var c = new MySqlConnection(tb.ConnectionString))
                {
                    c.Open();
                    openMs = sw.ElapsedMilliseconds;
                    sw.Restart();
                    using (var cmd = new MySqlCommand("SELECT VERSION(), NOW(), UTC_TIMESTAMP()", c) { CommandTimeout = 15 })
                    using (var r = cmd.ExecuteReader())
                        if (r.Read())
                        {
                            version = r.GetString(0);
                            serverTime = Convert.ToDateTime(r.GetValue(1)).ToString("yyyy-MM-dd HH:mm:ss");
                            serverUtc = Convert.ToDateTime(r.GetValue(2)).ToString("yyyy-MM-dd HH:mm:ss");
                        }
                    queryMs = sw.ElapsedMilliseconds;
                    try
                    {
                        using (var cmd = new MySqlCommand("SHOW STATUS WHERE Variable_name = 'Threads_connected'", c) { CommandTimeout = 10 })
                        using (var r = cmd.ExecuteReader()) if (r.Read()) threads = r.GetString(1);
                        using (var cmd = new MySqlCommand("SELECT @@max_connections", c) { CommandTimeout = 10 })
                            maxConn = Convert.ToString(cmd.ExecuteScalar());
                    }
                    catch { /* not allowed on some shared hosts */ }

                    // The main tables (row counts are estimates from MySQL, except subscribers which is exact)
                    string[] main = { "users_subscribe", "wildfire_alerts", "wildfire_user_distance", "email_log", "subscriber_removals", "site_settings",
                                      "admin_users", "chat_users", "chat_groups", "chat_messages", "app_devices" };
                    var found = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    using (var cmd = new MySqlCommand("SELECT TABLE_NAME, IFNULL(TABLE_ROWS, 0) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE()", c) { CommandTimeout = 15 })
                    using (var r = cmd.ExecuteReader()) while (r.Read()) found[r.GetString(0)] = Convert.ToInt64(r.GetValue(1));
                    long subs = -1;
                    try { using (var cmd = new MySqlCommand("SELECT COUNT(*) FROM users_subscribe", c) { CommandTimeout = 15 }) subs = Convert.ToInt64(cmd.ExecuteScalar()); } catch { }
                    foreach (var t in main)
                    {
                        long rows;
                        bool exists = found.TryGetValue(t, out rows);
                        if (t == "users_subscribe" && subs >= 0) rows = subs;
                        tables.Add(new { name = t, exists, rows = exists ? rows : 0 });
                    }
                }
            }
            catch (Exception ex)
            {
                int code = 0;
                for (var e2 = ex; e2 != null && code == 0; e2 = e2.InnerException)
                {
                    var my = e2 as MySqlException;
                    if (my != null) code = my.Number;
                }
                AdminAuth.Log("Database test by " + _me.Username + " FAILED (" + code + "): " + ex.Message);
                return new
                {
                    ok = false, configured = true, target, ms = sw.ElapsedMilliseconds, code,
                    message = ex.Message,
                    help = DbHelp(code, ex.Message, b),
                    recent = RecentDbErrors()
                };
            }
            AdminAuth.Log("Database test by " + _me.Username + ": OK in " + (openMs + queryMs) + " ms");
            return new
            {
                ok = true, configured = true, target, openMs, queryMs, version, serverTime, serverUtc, threads, maxConn, tables,
                webTimeUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"),
                recent = RecentDbErrors()
            };
        }

        /// <summary>What a MySQL error usually means on shared hosting, and what to check.</summary>
        private static string DbHelp(int code, string message, MySqlConnectionStringBuilder b)
        {
            string m = (message ?? "").ToLowerInvariant();
            if (code == 1045 || m.Contains("access denied"))
                return "The database refused the username or password, or doesn't accept connections from this web server. Check the user and password in Web.config, " +
                       "and in your hosting control panel (MySQL Databases) that the user is added to the database with all privileges. If the database is on a different server, " +
                       "add the web server's IP address under \"Remote MySQL\".";
            if (code == 1049 || m.Contains("unknown database"))
                return "The database \"" + b.Database + "\" doesn't exist on that server. Check the database name in Web.config against your hosting control panel.";
            if (code == 1040 || m.Contains("too many connections"))
                return "The database server has reached its connection limit. It usually clears within a few minutes. Try \"Reset connection pool\", and if it keeps happening, ask your host to raise the limit.";
            if (code == 1203 || m.Contains("max_user_connections"))
                return "This database user has too many open connections (shared hosting often allows 15 to 25). Try \"Reset connection pool\"; if it keeps happening, ask your host what the limit is.";
            if (m.Contains("unable to connect") || m.Contains("connect timeout") || m.Contains("timed out") || m.Contains("timeout expired") || code == 1042)
                return "The web server couldn't reach the database server at " + b.Server + ":" + b.Port + ". The database server may be down or restarting, the address may have changed, " +
                       "or a firewall is blocking it. Check your hosting control panel or status page, and ask your host whether the MySQL server address (" + b.Server + ") is still correct.";
            if (m.Contains("ssl") || m.Contains("certificate"))
                return "The secure (SSL) connection to the database failed. Try adding \"SslMode=Preferred;\" (or \"SslMode=None;\" if your host doesn't support SSL for MySQL) to the connection string in Web.config.";
            return "Check that the database server is running, and that the server, database, user and password in Web.config match your hosting control panel.";
        }

        /// <summary>The last few database-related lines from App_Data/error_log.txt (newest first).</summary>
        private static List<string> RecentDbErrors()
        {
            var list = new List<string>();
            try
            {
                string path = System.IO.Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "error_log.txt");
                if (!System.IO.File.Exists(path)) return list;
                string text;
                using (var f = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
                {
                    long start = Math.Max(0, f.Length - 200000); // the end of the file is enough
                    f.Position = start;
                    using (var rd = new System.IO.StreamReader(f)) text = rd.ReadToEnd();
                }
                var lines = text.Replace("\r", "").Split('\n');
                for (int i = lines.Length - 1; i >= 0 && list.Count < 5; i--)
                {
                    string l = lines[i];
                    if (l.IndexOf("MySql", StringComparison.OrdinalIgnoreCase) < 0 && l.IndexOf("Unable to connect", StringComparison.OrdinalIgnoreCase) < 0 &&
                        l.IndexOf("database", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!System.Text.RegularExpressions.Regex.IsMatch(l, @"^\d{4}-\d\d-\d\d")) continue; // only the first line of each error
                    list.Add(l.Length > 300 ? l.Substring(0, 300) + "…" : l);
                }
            }
            catch { }
            return list;
        }

        /// <summary>Closes the pooled database connections, so the next request opens fresh ones (helps after the database restarted).</summary>
        private object DbResetPool()
        {
            try { MySqlConnection.ClearAllPools(); }
            catch (Exception ex) { return new { ok = false, message = "Couldn't reset: " + ex.Message }; }
            AdminAuth.Log("Database connection pool reset by " + _me.Username);
            return new { ok = true, message = "Connection pool reset. The site opens fresh database connections from now on." };
        }

        private object GetSettings()
        {
            var values = new Dictionary<string, object>();
            foreach (var k in MailKeys)
            {
                if (SiteSettings.SecretKeys.Contains(k)) continue;
                values[k] = new { value = SiteSettings.Get(k) ?? "", config = ConfigurationManager.AppSettings[k] ?? "", saved = SiteSettings.IsSet(k) };
            }
            return new
            {
                ok = true,
                values,
                passwordSaved = SiteSettings.IsSet("Smtp:Password"),
                passwordInConfig = !string.IsNullOrEmpty(ConfigurationManager.AppSettings["Smtp:Password"]),
                effective = new { host = SiteMailer.Host, port = SiteMailer.Port, from = SiteMailer.FromAddress, fromName = SiteMailer.FromName, owner = SiteMailer.OwnerAddress, user = SiteMailer.UserName },
                lastLog = SiteMailer.LastLogLine()
            };
        }

        private object SaveSettings(System.Collections.Specialized.NameValueCollection f)
        {
            var save = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string Tv(string v) => (v ?? "").Trim();

            string host = Tv(f["Smtp:Host"]), port = Tv(f["Smtp:Port"]), from = Tv(f["Smtp:From"]), owner = Tv(f["Smtp:Owner"]),
                   user = Tv(f["Smtp:User"]), fromName = Tv(f["Smtp:FromName"]);
            int p;
            if (port.Length > 0 && (!int.TryParse(port, out p) || p < 1 || p > 65535)) return new { ok = false, message = "The port must be a number such as 587 or 465." };
            if (host.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(host, @"^[A-Za-z0-9.-]{3,190}$")) return new { ok = false, message = "Enter a valid mail server name, e.g. mail.wildfirecheck.com." };
            foreach (var e in new[] { from, owner, user })
                if (e.Length > 0 && e.Length > 190) return new { ok = false, message = "One of the values is too long." };
            if (from.Length > 0 && !IsEmail(from)) return new { ok = false, message = "\"Send from\" must be an email address." };
            if (owner.Length > 0 && !IsEmail(owner)) return new { ok = false, message = "\"Notify me at\" must be an email address." };
            if (fromName.Length > 60) fromName = fromName.Substring(0, 60);

            save["Smtp:Host"] = host;
            save["Smtp:Port"] = port;
            save["Smtp:User"] = user;
            save["Smtp:From"] = from;
            save["Smtp:FromName"] = fromName;
            save["Smtp:Owner"] = owner;
            string ssl = Tv(f["Smtp:EnableSsl"]), mismatch = Tv(f["Smtp:AllowCertNameMismatch"]);
            save["Smtp:EnableSsl"] = ssl == "true" || ssl == "false" ? ssl : "";
            save["Smtp:AllowCertNameMismatch"] = mismatch == "true" || mismatch == "false" ? mismatch : "";
            // Password: blank = keep what is saved; "clear" checkbox = go back to Web.config
            string pw = f["Smtp:Password"];
            if (f["clearPassword"] == "1") save["Smtp:Password"] = "";
            else if (!string.IsNullOrEmpty(pw)) save["Smtp:Password"] = pw;

            SiteSettings.Save(save, _me.Username);
            AdminAuth.Log("Email settings changed by " + _me.Username + " (server " + SiteMailer.Host + ":" + SiteMailer.Port + ", from " + SiteMailer.FromAddress + ")");
            return new { ok = true, message = "Saved. Emails now go out from " + SiteMailer.FromAddress + " via " + SiteMailer.Host + ":" + SiteMailer.Port + ". Send a test email to check." };
        }

        // ------------------------------------------------------------------ search engines & crawlers (owners only)
        private object GetBots()
        {
            var cfg = CrawlerGuard.Current;
            var visits = CrawlerGuard.Visits;
            return new
            {
                ok = true,
                enabled = cfg.Enabled,
                verify = cfg.Verify,
                blockEmpty = cfg.BlockEmpty,
                pagesPerMinute = cfg.PagesPerMinute,
                blockList = cfg.BlockListText,
                allowList = cfg.AllowListText,
                catalog = CrawlerGuard.Catalog.Select(b => new
                {
                    id = b.Id, label = b.Label, help = b.Help, allowed = cfg.Allowed.Contains(b.Id), verifiable = b.DnsSuffixes != null,
                    visits = visits.ContainsKey(b.Id) ? visits[b.Id] : 0
                }),
                stats = new
                {
                    since = CrawlerGuard.StartedUtc.ToString("o"),
                    blocked = CrawlerGuard.BlockedTotal,
                    reasons = CrawlerGuard.Reasons.OrderByDescending(kv => kv.Value).Select(kv => new { reason = kv.Key, count = kv.Value })
                },
                recent = CrawlerGuard.Recent.Take(100).Select(h => new { at = h.At.ToString("o"), ip = h.Ip, agent = h.Agent, path = h.Path, reason = h.Reason }),
                robots = CrawlerGuard.RobotsText(cfg)
            };
        }

        private object SaveBots(System.Collections.Specialized.NameValueCollection f)
        {
            var allowed = (f["allowed"] ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => CrawlerGuard.Catalog.Any(b => b.Id == x)).Distinct().ToList();
            int pages;
            if (!int.TryParse((f["pagesPerMinute"] ?? "").Trim(), out pages) || pages < 0 || pages > 10000)
                return new { ok = false, message = "Pages per minute must be a number from 0 (off) to 10000." };
            if (pages > 0 && pages < 15) return new { ok = false, message = "Use at least 15 pages per minute (or 0 to turn this off) so normal visitors aren't blocked." };

            string blockList = CleanList(f["blockList"]), allowList = CleanList(f["allowList"]);
            if (blockList.Length > 20000 || allowList.Length > 20000) return new { ok = false, message = "The lists are too long." };
            // Don't let the admin lock themselves out
            string myIp = RequestGuard.ClientIp(HttpContext.Current.Request);
            System.Net.IPAddress mine;
            if (System.Net.IPAddress.TryParse(myIp, out mine))
            {
                var words = new List<string>(); var ips = new List<IpRule>();
                CrawlerGuard.ParseList(blockList, words, ips);
                var hit = ips.FirstOrDefault(r => r.Contains(mine));
                if (hit != null) return new { ok = false, message = "\"" + hit.Text + "\" would block your own IP address (" + myIp + "). Remove it from the block list." };
            }

            bool on = f["enabled"] == "1";
            SiteSettings.Save(new Dictionary<string, string>
            {
                { CrawlerGuard.KEnabled, on ? "true" : "false" },
                { CrawlerGuard.KAllowed, allowed.Count == 0 ? "none" : string.Join(",", allowed) },
                { CrawlerGuard.KVerify, f["verify"] == "1" ? "true" : "false" },
                { CrawlerGuard.KEmpty, f["blockEmpty"] == "1" ? "true" : "false" },
                { CrawlerGuard.KPages, pages.ToString() },
                { CrawlerGuard.KBlock, blockList },
                { CrawlerGuard.KAllow, allowList },
            }, _me.Username);
            CrawlerGuard.Reload();
            AdminAuth.Log("Crawler settings changed by " + _me.Username + ": " + (on ? "on" : "OFF") + ", allowed " + (allowed.Count == 0 ? "none" : string.Join(",", allowed)));
            string who = allowed.Count == 0 ? "no search engines" : string.Join(", ", CrawlerGuard.Catalog.Where(b => allowed.Contains(b.Id)).Select(b => b.Label));
            return new { ok = true, message = on ? "Saved. Only " + who + " may crawl the site now." : "Saved. Crawler protection is OFF: any crawler can read the site." };
        }

        /// <summary>"Block" button next to a blocked request: adds the IP to the block list.</summary>
        private object BlockIp(string ip)
        {
            ip = (ip ?? "").Trim();
            var rule = IpRule.TryParse(ip);
            if (rule == null) return new { ok = false, message = "That isn't an IP address." };
            System.Net.IPAddress mine;
            if (System.Net.IPAddress.TryParse(RequestGuard.ClientIp(HttpContext.Current.Request), out mine) && rule.Contains(mine))
                return new { ok = false, message = "That's your own IP address." };
            string list = SiteSettings.Get(CrawlerGuard.KBlock) ?? "";
            if (list.Split('\n').Any(l => l.Trim() == ip)) return new { ok = true, message = ip + " is already blocked." };
            list = (list.TrimEnd() + "\n" + ip).Trim();
            SiteSettings.Save(new Dictionary<string, string> { { CrawlerGuard.KBlock, list } }, _me.Username);
            CrawlerGuard.Reload();
            AdminAuth.Log("IP " + ip + " blocked by " + _me.Username);
            return new { ok = true, message = ip + " is blocked." };
        }

        private static string CleanList(string text) =>
            string.Join("\n", (text ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l.Length <= 200).Distinct().Take(500));

        private static bool IsEmail(string s)
        {
            try { return new System.Net.Mail.MailAddress(s).Address.Equals(s, StringComparison.OrdinalIgnoreCase); } catch { return false; }
        }

        // ------------------------------------------------------------------ community: one group (members + live chat)
        private object CmGroup(string idS, string afterS)
        {
            long id, after;
            if (!long.TryParse(idS, out id)) return new { ok = false, message = "Invalid group." };
            long.TryParse(afterS, out after);
            using (var conn = Community.Open())
            {
                bool notifyCols = ChatNotifier.EnsureColumns(conn);
                var msgs = RowsOn(conn, @"SELECT * FROM (
                        SELECT m.id, m.user_id, m.body, m.created_at, m.image_id, m.media_type, m.deleted, m.deleted_by, m.hidden, m.report_count, u.display_name, u.email, u.banned
                        FROM chat_messages m JOIN chat_users u ON u.id = m.user_id
                        WHERE m.group_id = @g AND m.id > @after ORDER BY m.id DESC LIMIT 300) t ORDER BY id ASC", P("@g", id), P("@after", after));
                if (after > 0) return new { ok = true, messages = msgs };

                var group = FirstRow(conn, @"SELECT g.id, g.slug, g.name, g.description, g.place_label, g.radius_mi, g.latitude, g.longitude, g.created_at, g.last_message_at, g.hidden,
                        u.display_name AS creator, u.email AS creator_email
                        FROM chat_groups g JOIN chat_users u ON u.id = g.created_by WHERE g.id = @g AND g.deleted = 0", P("@g", id));
                if (group.Count == 0) return new { ok = false, message = "This group doesn't exist or was deleted." };
                var members = RowsOn(conn, @"SELECT u.id, u.display_name, u.email, u.banned, m.role, m.joined_at, m.removed" +
                        (notifyCols ? ", m.notify, m.last_read_at" : "") + @",
                        (SELECT COUNT(*) FROM chat_messages x WHERE x.group_id = m.group_id AND x.user_id = m.user_id AND x.deleted = 0) AS messages,
                        (SELECT MAX(x.created_at) FROM chat_messages x WHERE x.group_id = m.group_id AND x.user_id = m.user_id) AS last_post_at,
                        (SELECT COUNT(*) FROM app_devices d WHERE d.user_id = u.id) AS phones
                        FROM chat_members m JOIN chat_users u ON u.id = m.user_id WHERE m.group_id = @g
                        ORDER BY m.removed, m.role = 'owner' DESC, m.joined_at", P("@g", id));
                return new { ok = true, group, members, messages = msgs };
            }
        }

        // ------------------------------------------------------------------ community moderation
        private object CommunityData()
        {
            using (var conn = Community.Open())
            {
                var reports = RowsOn(conn, @"SELECT m.id, m.body, m.created_at, m.report_count, m.hidden, m.image_id, m.media_type, g.name AS group_name, g.slug,
                        u.id AS user_id, u.display_name, u.email, u.banned,
                        (SELECT GROUP_CONCAT(r.reason SEPARATOR ' | ') FROM chat_reports r WHERE r.message_id = m.id AND r.reason IS NOT NULL AND r.reason <> '') AS reasons
                        FROM chat_messages m JOIN chat_groups g ON g.id = m.group_id JOIN chat_users u ON u.id = m.user_id
                        WHERE m.report_count > 0 AND m.deleted = 0 ORDER BY m.hidden DESC, m.report_count DESC, m.created_at DESC LIMIT 500");
                var groups = RowsOn(conn, @"SELECT g.id, g.slug, g.name, g.place_label, g.radius_mi, g.created_at, g.last_message_at, g.hidden,
                        u.display_name AS creator, u.email AS creator_email, u.id AS creator_id, u.banned AS creator_banned,
                        (SELECT COUNT(*) FROM chat_members m WHERE m.group_id = g.id AND m.removed = 0) AS members,
                        (SELECT COUNT(*) FROM chat_messages x WHERE x.group_id = g.id AND x.deleted = 0) AS messages
                        FROM chat_groups g JOIN chat_users u ON u.id = g.created_by WHERE g.deleted = 0 ORDER BY g.created_at DESC LIMIT 2000");
                var stats = FirstRow(conn, @"SELECT (SELECT COUNT(*) FROM chat_groups WHERE deleted = 0) AS groups_count,
                        (SELECT COUNT(*) FROM chat_users WHERE verified_at IS NOT NULL) AS users_count,
                        (SELECT COUNT(*) FROM chat_messages WHERE deleted = 0 AND created_at >= DATE_SUB(UTC_TIMESTAMP(), INTERVAL 1 DAY)) AS messages_24h,
                        (SELECT COUNT(*) FROM chat_messages WHERE report_count > 0 AND deleted = 0) AS reported");
                return new { stats, reports, groups };
            }
        }

        private object CmExec(HttpContext ctx, string sql, string idS, int v, string okMessage)
        {
            long id;
            if (!long.TryParse(idS, out id)) return new { ok = false, message = "Invalid request." };
            int n;
            using (var conn = Community.Open()) n = Exec(conn, sql, P("@id", id), P("@v", v));
            AdminAuth.Log("Community moderation by " + ctx.User.Identity.Name + ": " + okMessage + " (#" + id + ")");
            return new { ok = n > 0, message = n > 0 ? okMessage : "Not found." };
        }

        private object CmDeleteMessage(HttpContext ctx, string idS)
        {
            long id;
            if (!long.TryParse(idS, out id)) return new { ok = false, message = "Invalid request." };
            string imageId;
            int n;
            using (var conn = Community.Open())
            {
                using (var q = new MySqlCommand("SELECT image_id FROM chat_messages WHERE id = @id", conn))
                {
                    q.Parameters.AddWithValue("@id", id);
                    imageId = Convert.ToString(q.ExecuteScalar());
                }
                n = Exec(conn, "UPDATE chat_messages SET deleted = 1, deleted_at = UTC_TIMESTAMP(), deleted_by = 'admin' WHERE id = @id", P("@id", id));
            }
            if (!string.IsNullOrEmpty(imageId)) { CommunityImages.Delete(imageId); CommunityImageHandler.Forget(imageId); }
            AdminAuth.Log("Community message #" + id + " deleted by " + ctx.User.Identity.Name + (string.IsNullOrEmpty(imageId) ? "" : " (with photo)"));
            return new { ok = n > 0, message = n > 0 ? "Message deleted." : "Not found." };
        }

        private object CmBan(HttpContext ctx, string idS, bool banned)
        {
            int id;
            if (!int.TryParse(idS, out id)) return new { ok = false, message = "Invalid request." };
            using (var conn = Community.Open())
            {
                Exec(conn, "UPDATE chat_users SET banned = @b WHERE id = @id", P("@b", banned ? 1 : 0), P("@id", id));
                if (banned)
                {
                    Exec(conn, "DELETE FROM chat_sessions WHERE user_id = @id", P("@id", id));
                    Exec(conn, "UPDATE chat_messages SET hidden = 1, deleted_at = UTC_TIMESTAMP() WHERE user_id = @id AND deleted = 0", P("@id", id));
                }
            }
            AdminAuth.Log("Community user #" + id + (banned ? " banned" : " unbanned") + " by " + ctx.User.Identity.Name);
            return new { ok = true, message = banned ? "User banned and their messages hidden." : "User unbanned." };
        }

        private object SetRequestStatus(HttpContext ctx, string id, string status)
        {
            int n;
            if (!int.TryParse(id, out n) || Array.IndexOf(InstallRequests.Statuses, status) < 0)
                return new { ok = false, message = "Invalid request." };
            int changed;
            using (var conn = Open())
                changed = Exec(conn, "UPDATE install_requests SET status = @s, updated_at = @now WHERE id = @id",
                               P("@s", status), P("@now", InstallRequests.NowPacific()), P("@id", n));
            AdminAuth.Log("Install request #" + n + " -> " + status + " by " + ctx.User.Identity.Name);
            return new { ok = changed > 0, message = changed > 0 ? "Marked as " + status + "." : "Request not found." };
        }

        private object DeleteRequest(HttpContext ctx, string id)
        {
            int n;
            if (!int.TryParse(id, out n)) return new { ok = false, message = "Invalid request." };
            int removed;
            using (var conn = Open()) removed = Exec(conn, "DELETE FROM install_requests WHERE id = @id", P("@id", n));
            AdminAuth.Log("Install request #" + n + " deleted by " + ctx.User.Identity.Name);
            return new { ok = removed > 0, message = removed > 0 ? "Request deleted." : "Request not found." };
        }

        // ------------------------------------------------------------------ helpers
        private static MySqlConnection Open()
        {
            var c = new MySqlConnection(ConnStr);
            c.Open();
            return c;
        }

        private static MySqlParameter P(string name, object value) => new MySqlParameter(name, value ?? DBNull.Value);

        private static DataTable Table(MySqlConnection conn, string sql, params MySqlParameter[] ps)
        {
            using (var cmd = new MySqlCommand(sql, conn))
            {
                cmd.Parameters.AddRange(ps);
                using (var da = new MySqlDataAdapter(cmd)) { var dt = new DataTable(); da.Fill(dt); return dt; }
            }
        }

        private static int Exec(MySqlConnection conn, string sql, params MySqlParameter[] ps)
        {
            using (var cmd = new MySqlCommand(sql, conn)) { cmd.Parameters.AddRange(ps); return cmd.ExecuteNonQuery(); }
        }

        private static List<Dictionary<string, object>> Rows(string sql, params MySqlParameter[] ps)
        {
            using (var conn = Open()) return RowsOn(conn, sql, ps);
        }

        private static List<Dictionary<string, object>> RowsOn(MySqlConnection conn, string sql, params MySqlParameter[] ps)
        {
            var dt = Table(conn, sql, ps);
            var list = new List<Dictionary<string, object>>(dt.Rows.Count);
            foreach (DataRow r in dt.Rows)
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (DataColumn c in dt.Columns) d[c.ColumnName] = Val(r[c]);
                list.Add(d);
            }
            return list;
        }

        private static Dictionary<string, object> FirstRow(MySqlConnection conn, string sql, params MySqlParameter[] ps)
        {
            return RowsOn(conn, sql, ps).FirstOrDefault() ?? new Dictionary<string, object>();
        }

        private static List<Dictionary<string, object>> Top(MySqlConnection conn, string sql, params MySqlParameter[] ps) => RowsOn(conn, sql, ps);

        private static object Val(object v)
        {
            if (v == null || v == DBNull.Value) return null;
            if (v is DateTime) return ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (v is byte[]) return null;
            return v;
        }

        private static void Safe(Dictionary<string, object> o, string key, Func<object> f)
        {
            try { o[key] = f(); }
            catch (Exception ex) { o[key] = null; o[key + "Error"] = ex.Message; }
        }

        private static bool SameOrigin(HttpRequest req)
        {
            string origin = req.Headers["Origin"] ?? req.Headers["Referer"];
            if (string.IsNullOrEmpty(origin)) return false;
            Uri u;
            return Uri.TryCreate(origin, UriKind.Absolute, out u) && string.Equals(u.Host, req.Url.Host, StringComparison.OrdinalIgnoreCase);
        }

        private static void Write(HttpResponse res, object o)
        {
            res.Write(JsonConvert.SerializeObject(o));
        }

        // Columns the subscriber CSV may contain (in default order). ?cols=a,b,c exports only those, in that order
        // (the admin page sends the columns that are currently shown).
        private static readonly string[] CsvCols = { "email_address", "home_address", "zipcode", "confirm_email", "date_subscribe", "alerts_sent",
            "reminder_count", "alert_radius", "location_source", "latitude", "longitude", "last_kind", "last_sent_at", "last_status", "last_opened_at", "last_clicked_at", "emails_sent", "emails_opened", "emails_clicked" };

        private static void WriteCsv(HttpResponse res, List<Dictionary<string, object>> rows, string only)
        {
            res.ContentType = "text/csv";
            res.AddHeader("Content-Disposition", "attachment; filename=wildfirecheck-subscribers-" + DateTime.Now.ToString("yyyy-MM-dd") + ".csv");
            string[] cols = CsvCols;
            if (!string.IsNullOrWhiteSpace(only))
            {
                var pick = only.Split(',').Select(x => x.Trim()).Where(x => CsvCols.Contains(x)).Distinct().ToArray();
                if (pick.Length > 0) cols = pick;
            }
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", cols));
            foreach (var r in rows)
                sb.AppendLine(string.Join(",", cols.Select(c => Csv(r.ContainsKey(c) ? r[c] : null))));
            res.Write("" + sb); // BOM so Excel opens UTF-8 correctly
        }

        private static string Csv(object v)
        {
            string s = v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
            if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s; // block spreadsheet formula injection
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private static DateTime NowPacific() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Pacific);

        private static TimeZoneInfo FindPacific()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time"); }
            catch { try { return TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"); } catch { return TimeZoneInfo.Utc; } }
        }
    }

    /// <summary>Background sender for "Remind all pending" (one email every 3 seconds, progress visible in the admin).</summary>
    public static class ReminderJob
    {
        public class Item { public string Email, Code; public object Subscribed; }

        private static readonly object _lock = new object();
        private static int _total, _sent, _failed;
        private static bool _running;
        private static DateTime _startedUtc, _finishedUtc;
        private static string _by = "", _lastError = "";

        public static bool Running { get { lock (_lock) return _running; } }

        public static object Status()
        {
            lock (_lock)
                return new { running = _running, total = _total, sent = _sent, failed = _failed, by = _by, lastError = _lastError,
                             finishedAgoSec = _finishedUtc == DateTime.MinValue ? -1 : (int)(DateTime.UtcNow - _finishedUtc).TotalSeconds };
        }

        /// <summary>Pending sign-ups due for a reminder: not Unconfirmed, below the maximum, none in the last <paramref name="gapHours"/>.</summary>
        public static List<Item> Pending(MySqlConnection c, int maxCount, int gapHours, int maxAgeDays, int limit)
        {
            var list = new List<Item>();
            if (!AdminApi.EnsureReminderColumns(c) || !SubscriberRules.EnsureColumns(c)) throw new InvalidOperationException("Couldn't prepare the subscribers table (see App_Data/admin_log.txt).");
            using (var cmd = new MySqlCommand(@"SELECT email_address, verify_email, date_subscribe FROM users_subscribe
                    WHERE (confirm_email IS NULL OR confirm_email = 0) AND unconfirmed_at IS NULL
                      AND reminder_count < @max
                      AND (reminder_sent_at IS NULL OR reminder_sent_at < DATE_SUB(UTC_TIMESTAMP(), INTERVAL @gap HOUR))
                      AND (date_subscribe IS NULL OR date_subscribe >= DATE_SUB(UTC_TIMESTAMP(), INTERVAL @age DAY))
                    ORDER BY date_subscribe DESC LIMIT @lim", c))
            {
                cmd.Parameters.AddWithValue("@max", maxCount);
                cmd.Parameters.AddWithValue("@gap", gapHours);
                cmd.Parameters.AddWithValue("@age", maxAgeDays);
                cmd.Parameters.AddWithValue("@lim", limit);
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                        list.Add(new Item
                        {
                            Email = rd["email_address"].ToString(),
                            Code = rd["verify_email"] == DBNull.Value ? "" : rd["verify_email"].ToString(),
                            Subscribed = rd["date_subscribe"] == DBNull.Value ? null : rd["date_subscribe"]
                        });
            }
            return list;
        }

        public static void Start(List<Item> items, string by) { Start(items, by, null); }

        /// <param name="onDone">Called with (sent, failed) when the batch finishes (used by the schedule history).</param>
        public static void Start(List<Item> items, string by, Action<int, int> onDone)
        {
            lock (_lock)
            {
                if (_running) return;
                _running = true; _total = items.Count; _sent = 0; _failed = 0; _by = by; _lastError = "";
                _startedUtc = DateTime.UtcNow; _finishedUtc = DateTime.MinValue;
            }
            System.Web.Hosting.HostingEnvironment.QueueBackgroundWorkItem(async ct =>
            {
                try
                {
                    using (var c = new MySqlConnection(ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString))
                    {
                        c.Open();
                        foreach (var it in items)
                        {
                            if (ct.IsCancellationRequested) break;
                            string err;
                            bool ok = SendOne(c, it.Email, it.Code, it.Subscribed, out err);
                            lock (_lock) { if (ok) _sent++; else { _failed++; _lastError = err; } }
                            await Task.Delay(3000, ct).ContinueWith(_ => { });
                        }
                    }
                }
                catch (Exception ex) { lock (_lock) _lastError = ex.Message; AdminAuth.Log("Reminder batch error: " + ex.Message); }
                finally
                {
                    int s, f;
                    lock (_lock) { _running = false; _finishedUtc = DateTime.UtcNow; s = _sent; f = _failed; }
                    AdminAuth.Log("Verification reminders by " + by + ": " + s + " sent, " + f + " failed of " + _total);
                    if (onDone != null) try { onDone(s, f); } catch { }
                }
            });
        }

        /// <summary>Sends one reminder (re-using the person's existing code so earlier emails still work) and records it.</summary>
        public static bool SendOne(MySqlConnection c, string email, string code, object subscribed, out string error)
        {
            code = (code ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(code, @"^\d{4,10}$"))
            {
                code = WildFireAlert.GenerateVerificationCode();
                using (var u = new MySqlCommand("UPDATE users_subscribe SET verify_email = @c WHERE email_address = @e", c))
                {
                    u.Parameters.AddWithValue("@c", code);
                    u.Parameters.AddWithValue("@e", email);
                    u.ExecuteNonQuery();
                }
            }
            DateTime? since = null;
            DateTime d;
            if (subscribed is DateTime) since = (DateTime)subscribed;
            else if (subscribed != null && DateTime.TryParse(Convert.ToString(subscribed, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) since = d;

            bool ok = EmailVerification.SendVerificationReminder(email, code, since, out error);
            if (ok)
                using (var u = new MySqlCommand("UPDATE users_subscribe SET reminder_count = reminder_count + 1, reminder_sent_at = UTC_TIMESTAMP() WHERE email_address = @e", c))
                {
                    u.Parameters.AddWithValue("@e", email);
                    u.ExecuteNonQuery();
                }
            return ok;
        }
    }
}
