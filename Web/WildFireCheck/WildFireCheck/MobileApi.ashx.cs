using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web;
using System.Web.Caching;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;

namespace WildFireCheck
{
    /// <summary>
    /// JSON API for the WildFireCheck iPhone and Android apps: /MobileApi.ashx?action=…
    /// The server does all the work (fire data, matching, alerts); the apps only read and display.
    /// Sign-in: the apps use CommunityApi.ashx requestcode/verifycode (same 6-digit email code as the chat) and then send
    /// "Authorization: Bearer &lt;token&gt;" + "X-WFC-App: ios|android" on every request.
    ///
    /// GET  fires?lat=&amp;lon=&amp;radius=     fires near a point (public)
    /// GET  me                              account, alert sign-up, unread count
    /// GET  alerts                          this person's alerts, newest first (+ unread flags)
    /// GET  badge                           unread alerts (bell) + unread chat messages (Chat tab)
    /// POST subscribe  zip, radius (5/10/25/50), emailAlerts [, source=gps + lat, lon]   sign up / update alerts
    ///                 (older app versions send address + lat + lon instead; still accepted)
    /// POST unsubscribe
    /// POST markread                        clears the bell
    /// POST registerdevice  token, platform  phone push token (Firebase)
    /// POST unregisterdevice  token
    /// </summary>
    public class MobileApi : IHttpHandler
    {
        public bool IsReusable => false;
        private HttpContext ctx;

        public void ProcessRequest(HttpContext context)
        {
            ctx = context;
            var req = ctx.Request;
            var res = ctx.Response;
            res.ContentType = "application/json";
            res.Cache.SetCacheability(HttpCacheability.NoCache);
            res.Cache.SetNoStore();
            res.AddHeader("X-Robots-Tag", "noindex");
            string action = (req.QueryString["action"] ?? "").ToLowerInvariant();

            try
            {
                if (action == "fires" && req.HttpMethod == "GET") { Write(Fires(req.QueryString["lat"], req.QueryString["lon"], req.QueryString["radius"])); return; }

                using (var c = Community.Open())
                {
                    var me = Community.CurrentUser(ctx, c);
                    object result;
                    if (req.HttpMethod == "POST")
                    {
                        if (!Community.IsAppRequest(req)) { Fail(403, "Forbidden."); return; }
                        if (me == null) { Fail(401, "Please sign in."); return; }
                        var f = req.Form;
                        switch (action)
                        {
                            case "subscribe": result = Subscribe(c, me, f["address"], f["zip"], f["lat"], f["lon"], f["emailAlerts"], f["radius"], f["source"]); break;
                            case "unsubscribe": result = Unsubscribe(c, me); break;
                            case "markread": result = MarkRead(c, me); break;
                            case "registerdevice": result = RegisterDevice(c, me, f["token"], f["platform"]); break;
                            case "unregisterdevice": result = UnregisterDevice(c, me, f["token"]); break;
                            default: Fail(400, "Unknown action."); return;
                        }
                    }
                    else
                    {
                        switch (action)
                        {
                            case "me": result = Me(c, me); break;
                            case "alerts": result = me == null ? Need() : Alerts(c, me); break;
                            case "badge": result = me == null ? (object)new { ok = true, unread = 0, chatUnread = 0 } : new { ok = true, unread = SafeUnread(c, me.Email), chatUnread = SafeChatUnread(c, me.Id) }; break;
                            default: Fail(400, "Unknown action."); return;
                        }
                    }
                    Write(result);
                }
            }
            catch (Exception ex)
            {
                AdminAuth.Log("Mobile API error (" + action + "): " + ex.Message);
                Fail(500, "Something went wrong. Please try again.");
            }
        }

        // ------------------------------------------------------------------ fires (public)
        private object Fires(string latS, string lonS, string radiusS)
        {
            double lat, lon, radius;
            if (!TryCoord(latS, lonS, out lat, out lon)) return Err("Location needed.");
            if (!double.TryParse(radiusS, NumberStyles.Float, CultureInfo.InvariantCulture, out radius)) radius = 25;
            radius = Math.Max(1, Math.Min(100, radius));

            // Same data as the website; cached per ~100 m / radius for 60 s so many phones in one area cost one query
            string key = "wfc.mfires:" + Math.Round(lat, 3).ToString(CultureInfo.InvariantCulture) + "," + Math.Round(lon, 3).ToString(CultureInfo.InvariantCulture) + "," + (int)radius;
            var cached = HttpRuntime.Cache[key];
            if (cached != null) return cached;

            var fires = new List<object>();
            using (var c = new MySqlConnection(Community.ConnStr))
            {
                c.Open();
                using (var cmd = new MySqlCommand(@"SELECT id, fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained, wind_speed, wind_direction,
                        (3958.8 * acos(LEAST(1.0, cos(radians(@lat)) * cos(radians(latitude)) * cos(radians(longitude) - radians(@lon)) + sin(radians(@lat)) * sin(radians(latitude))))) AS distance
                        FROM wildfire_alerts
                        WHERE latitude BETWEEN @lat - @dlat AND @lat + @dlat
                        HAVING distance <= @r ORDER BY distance ASC LIMIT 200", c))
                {
                    cmd.Parameters.AddWithValue("@lat", lat);
                    cmd.Parameters.AddWithValue("@lon", lon);
                    cmd.Parameters.AddWithValue("@dlat", radius / 69.0 + 0.1);
                    cmd.Parameters.AddWithValue("@r", radius);
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            double flat, flon;
                            if (!double.TryParse(Convert.ToString(r["latitude"], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out flat) ||
                                !double.TryParse(Convert.ToString(r["longitude"], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out flon)) continue;
                            fires.Add(new
                            {
                                id = Str(r["id"]) ?? Str(r["fire_name"]),
                                name = Str(r["fire_name"]) ?? "Unnamed fire",
                                discovered = When(r["discovery_time"]),
                                status = Str(r["status"]),
                                zip = Str(r["zipcode"]),
                                lat = Math.Round(flat, 5),
                                lon = Math.Round(flon, 5),
                                acres = Num(r["area_acres_burned"]),
                                contained = Str(r["percent_contained"]),
                                windMph = Num(r["wind_speed"]),
                                windDir = Str(r["wind_direction"]),
                                distance = Math.Round(Convert.ToDouble(r["distance"]), 1)
                            });
                        }
                    }
                }
            }
            var result = new { ok = true, radius, count = fires.Count, fires, updated = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) };
            HttpRuntime.Cache.Insert(key, result, null, DateTime.UtcNow.AddSeconds(60), Cache.NoSlidingExpiration);
            return result;
        }

        // ------------------------------------------------------------------ account
        private object Me(MySqlConnection c, Community.ChatUser me)
        {
            if (me == null) return new { ok = true, user = (object)null, subscription = (object)null, unread = 0 };
            EnsureSubscribeColumns(c);
            object sub = null;
            using (var cmd = new MySqlCommand("SELECT * FROM users_subscribe WHERE email_address = @e LIMIT 1", c))
            {
                cmd.Parameters.AddWithValue("@e", me.Email);
                using (var r = cmd.ExecuteReader())
                {
                    if (r.Read())
                    {
                        string addr = Col(r, "update_home_address") ?? Col(r, "home_address");
                        string emailAlerts = Col(r, "email_alerts");
                        sub = new
                        {
                            address = addr,
                            zip = Col(r, "zipcode"),
                            lat = NumCol(r, "latitude"),
                            lon = NumCol(r, "longitude"),
                            verified = Col(r, "confirm_email") == "1" || string.Equals(Col(r, "confirm_email"), "True", StringComparison.OrdinalIgnoreCase),
                            emailAlerts = emailAlerts == null || emailAlerts != "0",
                            radius = Col(r, "alert_radius") != null ? SubscriberLocation.NormalizeRadius(Col(r, "alert_radius")) : SubscriberLocation.DefaultRadius,
                            source = Col(r, "location_source") ?? "address"
                        };
                    }
                }
            }
            return new
            {
                ok = true,
                user = new { id = me.Id, name = me.Name, email = me.Email, needsName = string.IsNullOrEmpty(me.Name), banned = me.Banned },
                subscription = sub,
                unread = SafeUnread(c, me.Email),
                chatUnread = SafeChatUnread(c, me.Id),
                push = PushNotifier.Enabled
            };
        }

        private object Subscribe(MySqlConnection c, Community.ChatUser me, string address, string zip, string latS, string lonS, string emailAlertsS, string radiusS, string sourceS)
        {
            if (me.Banned) return Err("This account can't sign up for alerts.");
            if (!RequestGuard.Allow("appsub:" + me.Id, 10, TimeSpan.FromHours(1))) return Err("Too many changes. Please try again later.");
            address = Clean(address, 200);
            zip = SubscriberLocation.FiveDigit(Clean(zip, 10));
            int radius = SubscriberLocation.NormalizeRadius(radiusS);
            double lat, lon;
            bool hasPoint = TryCoord(latS, lonS, out lat, out lon);
            string source;

            if (!string.IsNullOrEmpty(address) && address.Length >= 5 && hasPoint)
            {
                source = "address"; // older app version: street address, located by the phone
            }
            else
            {
                address = "";
                bool gps = hasPoint && string.Equals(sourceS, "gps", StringComparison.OrdinalIgnoreCase);
                if (zip == null && gps)
                {
                    var found = SubscriberLocation.ZipFromPointAsync(lat, lon).ConfigureAwait(false).GetAwaiter().GetResult();
                    if (found != null) zip = found.Zip;
                }
                if (zip == null) return Err("Enter your 5-digit ZIP code.");
                var zp = SubscriberLocation.LookupZipAsync(zip).ConfigureAwait(false).GetAwaiter().GetResult();
                if (gps && (zp == null || AlertMatcher.Miles(zp.Lat, zp.Lon, lat, lon) <= 25))
                {
                    source = "gps"; // exact point from the phone
                }
                else if (zp != null)
                {
                    source = "zip"; lat = zp.Lat; lon = zp.Lon; // centre of the ZIP code
                }
                else return Err("We couldn't find ZIP code " + zip + ". Please check it.");
            }
            bool emailAlerts = emailAlertsS != "0" && !string.Equals(emailAlertsS, "false", StringComparison.OrdinalIgnoreCase);
            bool hasEmailCol = EnsureSubscribeColumns(c);
            bool hasLocCols = SubscriberLocation.EnsureColumns(c);

            long exists;
            using (var chk = new MySqlCommand("SELECT COUNT(*) FROM users_subscribe WHERE email_address = @e", c))
            {
                chk.Parameters.AddWithValue("@e", me.Email);
                exists = Convert.ToInt64(chk.ExecuteScalar());
            }
            // The email is already proven by the sign-in code, so the subscription is confirmed right away.
            string sql = exists == 0
                ? @"INSERT INTO users_subscribe (email_address, home_address, update_home_address, zipcode, latitude, longitude, date_subscribe, verify_email, ip, get_zip, confirm_email" +
                    (hasEmailCol ? ", email_alerts" : "") + (hasLocCols ? ", alert_radius, location_source" : "") + @")
                    VALUES (@e, @a, @a, @z, @lat, @lon, @now, @code, @ip, @z, 1" + (hasEmailCol ? ", @ea" : "") + (hasLocCols ? ", @r, @src" : "") + ")"
                : @"UPDATE users_subscribe SET home_address = @a, update_home_address = @a, zipcode = IFNULL(NULLIF(@z, ''), zipcode), get_zip = IFNULL(NULLIF(@z, ''), get_zip),
                    latitude = @lat, longitude = @lon, confirm_email = 1" + (hasEmailCol ? ", email_alerts = @ea" : "") + (hasLocCols ? ", alert_radius = @r, location_source = @src" : "") + " WHERE email_address = @e";
            using (var cmd = new MySqlCommand(sql, c))
            {
                cmd.Parameters.AddWithValue("@e", me.Email);
                cmd.Parameters.AddWithValue("@a", address);
                cmd.Parameters.AddWithValue("@z", zip ?? "");
                cmd.Parameters.AddWithValue("@lat", lat);
                cmd.Parameters.AddWithValue("@lon", lon);
                cmd.Parameters.AddWithValue("@now", DateTime.UtcNow);
                cmd.Parameters.AddWithValue("@code", WildFireAlert.GenerateVerificationCode());
                cmd.Parameters.AddWithValue("@ip", RequestGuard.ClientIp(ctx.Request));
                cmd.Parameters.AddWithValue("@ea", emailAlerts ? 1 : 0);
                cmd.Parameters.AddWithValue("@r", radius);
                cmd.Parameters.AddWithValue("@src", source);
                cmd.ExecuteNonQuery();
            }
            // New subscriber: start the bell at zero (older alerts for this email aren't "new")
            using (var cmd = new MySqlCommand(@"INSERT IGNORE INTO app_user_state (user_id, alerts_seen_at, updated_at)
                    VALUES (@u, (SELECT MAX(date_checked) FROM wildfire_user_distance WHERE email_address = @e), UTC_TIMESTAMP())", c))
            {
                cmd.Parameters.AddWithValue("@u", me.Id);
                cmd.Parameters.AddWithValue("@e", me.Email);
                cmd.ExecuteNonQuery();
            }
            if (emailAlerts) global::WildFireCheck.Unsubscribe.Clear(c, me.Email); // turned emails (back) on: no longer unsubscribed
            AdminAuth.Log("App alert sign-up " + (exists == 0 ? "created" : "updated") + " for " + me.Email);
            string where = source == "gps" ? "your current location" : source == "zip" ? "ZIP " + zip : "this address";
            return new { ok = true, message = exists == 0
                ? "You're signed up. We'll notify you when a fire is detected within " + radius + " miles of " + where + "."
                : "Updated: alerts within " + radius + " miles of " + where + "." };
        }

        private object Unsubscribe(MySqlConnection c, Community.ChatUser me)
        {
            SubscriberRemovals.Record(c, me.Email, SubscriberRemovals.ReasonApp, "app"); // removal list (Admin → Subscribers)
            int n;
            using (var cmd = new MySqlCommand("DELETE FROM users_subscribe WHERE email_address = @e", c))
            {
                cmd.Parameters.AddWithValue("@e", me.Email);
                n = cmd.ExecuteNonQuery();
            }
            using (var cmd = new MySqlCommand("DELETE FROM wildfire_user_distance WHERE email_address = @e AND sent = 0", c))
            {
                cmd.Parameters.AddWithValue("@e", me.Email);
                cmd.ExecuteNonQuery();
            }
            AdminAuth.Log("App alert sign-up removed for " + me.Email);
            return new { ok = true, message = n > 0 ? "Alerts are turned off." : "You weren't signed up for alerts." };
        }

        // ------------------------------------------------------------------ alerts + bell
        private object Alerts(MySqlConnection c, Community.ChatUser me)
        {
            DateTime? seen = null;
            using (var cmd = new MySqlCommand("SELECT alerts_seen_at FROM app_user_state WHERE user_id = @u", c))
            {
                cmd.Parameters.AddWithValue("@u", me.Id);
                object v = cmd.ExecuteScalar();
                if (v != null && v != DBNull.Value) seen = Convert.ToDateTime(v);
            }
            var items = new List<KeyValuePair<DateTime, object>>(); // sorted by time below
            int unread = 0;
            using (var cmd = new MySqlCommand(@"SELECT d.fire_name, d.discovery_time, d.distance_miles, d.area_acres_burned, d.percent_contained,
                        d.wind_speed, d.wind_direction, d.wind_exposure, d.risk_level, d.home_location, d.date_checked,
                        (SELECT w.latitude FROM wildfire_alerts w WHERE w.fire_name = d.fire_name LIMIT 1) AS lat,
                        (SELECT w.longitude FROM wildfire_alerts w WHERE w.fire_name = d.fire_name LIMIT 1) AS lon
                    FROM wildfire_user_distance d
                    WHERE d.email_address = @e AND d.distance_miles <= 50
                    ORDER BY d.date_checked DESC LIMIT 100", c))
            {
                cmd.Parameters.AddWithValue("@e", me.Email);
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        DateTime? at = r["date_checked"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["date_checked"]);
                        bool isNew = at.HasValue && (!seen.HasValue || at.Value > seen.Value);
                        if (isNew) unread++;
                        items.Add(new KeyValuePair<DateTime, object>(at ?? DateTime.MinValue, new
                        {
                            type = "alert",
                            key = (Str(r["fire_name"]) ?? "") + "|" + (at.HasValue ? at.Value.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) : ""),
                            fire = Str(r["fire_name"]) ?? "Wildfire",
                            discovered = When(r["discovery_time"]),
                            distance = Num(r["distance_miles"]),
                            acres = Num(r["area_acres_burned"]),
                            contained = Str(r["percent_contained"]),
                            windMph = Num(r["wind_speed"]),
                            windDir = Str(r["wind_direction"]),
                            exposure = Str(r["wind_exposure"]),
                            risk = Str(r["risk_level"]),
                            direction = Str(r["home_location"]),
                            at = at.HasValue ? at.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : null, // Pacific time, as stored
                            lat = Num(r["lat"]),
                            lon = Num(r["lon"]),
                            unread = isNew
                        }));
                    }
                }
            }

            // Messages sent from the admin panel (Admin → Overview → "Send a message to the app")
            PushNotifier.EnsureMessagesTable(c);
            using (var cmd = new MySqlCommand(@"SELECT id, title, body, created_at FROM app_messages WHERE email = @e ORDER BY id DESC LIMIT 50", c))
            {
                cmd.Parameters.AddWithValue("@e", (me.Email ?? "").Trim().ToLowerInvariant());
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        DateTime at = Convert.ToDateTime(r["created_at"]);
                        bool isNew = !seen.HasValue || at > seen.Value;
                        if (isNew) unread++;
                        items.Add(new KeyValuePair<DateTime, object>(at, new
                        {
                            type = "message",
                            key = "msg|" + Convert.ToString(r["id"], CultureInfo.InvariantCulture),
                            fire = Str(r["title"]) ?? "WildFireCheck",
                            body = Str(r["body"]),
                            at = at.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), // Pacific time, as stored
                            unread = isNew
                        }));
                    }
                }
            }
            items.Sort((x, y) => y.Key.CompareTo(x.Key));
            var list = new List<object>(items.Count);
            foreach (var it in items) list.Add(it.Value);
            return new { ok = true, unread, alerts = list };
        }

        private object MarkRead(MySqlConnection c, Community.ChatUser me)
        {
            PushNotifier.EnsureMessagesTable(c);
            // "Seen" = the newest alert or message (both stored in Pacific time)
            const string newest = @"GREATEST(IFNULL((SELECT MAX(date_checked) FROM wildfire_user_distance WHERE email_address = @e), '1970-01-01'),
                                             IFNULL((SELECT MAX(created_at) FROM app_messages WHERE email = @e), '1970-01-01'))";
            using (var cmd = new MySqlCommand(@"INSERT INTO app_user_state (user_id, alerts_seen_at, updated_at)
                    VALUES (@u, " + newest + @", UTC_TIMESTAMP())
                    ON DUPLICATE KEY UPDATE alerts_seen_at = GREATEST(IFNULL(alerts_seen_at, '1970-01-01'), " + newest + "), updated_at = UTC_TIMESTAMP()", c))
            {
                cmd.Parameters.AddWithValue("@u", me.Id);
                cmd.Parameters.AddWithValue("@e", me.Email);
                cmd.ExecuteNonQuery();
            }
            return new { ok = true, unread = 0 };
        }

        // ------------------------------------------------------------------ push devices
        private object RegisterDevice(MySqlConnection c, Community.ChatUser me, string token, string platform)
        {
            token = (token ?? "").Trim();
            platform = (platform ?? "").Trim().ToLowerInvariant();
            if (token.Length < 20 || token.Length > 255 || token.IndexOfAny(new[] { ' ', '\n', '\r', '\t' }) >= 0) return Err("Invalid device token.");
            if (platform != "ios" && platform != "android") return Err("Invalid platform.");
            if (!RequestGuard.Allow("appdev:" + me.Id, 30, TimeSpan.FromHours(1))) return Err("Too many requests.");

            string session = Community.SessionToken(ctx);
            using (var cmd = new MySqlCommand(@"INSERT INTO app_devices (user_id, platform, token, session_hash, created_at, last_seen_at)
                    VALUES (@u, @p, @t, @s, UTC_TIMESTAMP(), UTC_TIMESTAMP())
                    ON DUPLICATE KEY UPDATE user_id = @u, platform = @p, session_hash = @s, last_seen_at = UTC_TIMESTAMP()", c))
            {
                cmd.Parameters.AddWithValue("@u", me.Id);
                cmd.Parameters.AddWithValue("@p", platform);
                cmd.Parameters.AddWithValue("@t", token);
                cmd.Parameters.AddWithValue("@s", session == null ? (object)DBNull.Value : Community.Sha256(session));
                cmd.ExecuteNonQuery();
            }
            // keep the 10 most recent phones per person
            using (var cmd = new MySqlCommand(@"DELETE FROM app_devices WHERE user_id = @u AND id NOT IN
                    (SELECT id FROM (SELECT id FROM app_devices WHERE user_id = @u ORDER BY last_seen_at DESC LIMIT 10) newest)", c))
            {
                cmd.Parameters.AddWithValue("@u", me.Id);
                cmd.ExecuteNonQuery();
            }
            return new { ok = true, push = PushNotifier.Enabled };
        }

        private object UnregisterDevice(MySqlConnection c, Community.ChatUser me, string token)
        {
            using (var cmd = new MySqlCommand("DELETE FROM app_devices WHERE user_id = @u AND token = @t", c))
            {
                cmd.Parameters.AddWithValue("@u", me.Id);
                cmd.Parameters.AddWithValue("@t", (token ?? "").Trim());
                cmd.ExecuteNonQuery();
            }
            return new { ok = true };
        }

        // ------------------------------------------------------------------ schema
        private static volatile bool _subColsReady;

        /// <summary>Adds users_subscribe.email_alerts (1 = also email me) once. Returns false if it can't be added.</summary>
        public static bool EnsureSubscribeColumns(MySqlConnection c)
        {
            if (_subColsReady) return true;
            try
            {
                using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users_subscribe' AND COLUMN_NAME = 'email_alerts'", c))
                {
                    if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                        using (var alter = new MySqlCommand("ALTER TABLE users_subscribe ADD COLUMN email_alerts TINYINT NOT NULL DEFAULT 1", c))
                            alter.ExecuteNonQuery();
                }
                _subColsReady = true;
            }
            catch (MySqlException ex) when (ex.Number == 1060) { _subColsReady = true; }
            catch (Exception ex) { AdminAuth.Log("users_subscribe.email_alerts: " + ex.Message); }
            return _subColsReady;
        }

        // ------------------------------------------------------------------ helpers
        private static int SafeUnread(MySqlConnection c, string email)
        {
            try { return PushNotifier.UnreadCount(c, email); } catch { return 0; }
        }

        /// <summary>Unread chat messages in the groups this person joined (Chat tab badge).</summary>
        private static int SafeChatUnread(MySqlConnection c, int userId)
        {
            try { return ChatNotifier.UnreadTotal(c, userId); } catch { return 0; }
        }

        private static string Str(object v)
        {
            if (v == null || v == DBNull.Value) return null;
            string s = Convert.ToString(v, CultureInfo.InvariantCulture).Trim();
            return s.Length == 0 || s.Equals("Not Available", StringComparison.OrdinalIgnoreCase) || s.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : s;
        }

        private static double? Num(object v)
        {
            string s = Str(v);
            if (s == null) return null;
            double d;
            return double.TryParse(s.Replace(",", "").Replace("%", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? Math.Round(d, 2) : (double?)null;
        }

        private static string When(object v)
        {
            if (v == null || v == DBNull.Value) return null;
            if (v is DateTime) return ((DateTime)v).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            DateTime d;
            string s = Convert.ToString(v, CultureInfo.InvariantCulture);
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : Str(s);
        }

        private static string Col(MySqlDataReader r, string name)
        {
            for (int i = 0; i < r.FieldCount; i++)
                if (string.Equals(r.GetName(i), name, StringComparison.OrdinalIgnoreCase))
                    return r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
            return null;
        }

        private static double? NumCol(MySqlDataReader r, string name)
        {
            double d;
            string s = Col(r, name);
            return s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : (double?)null;
        }

        private static string Clean(string s, int max)
        {
            if (s == null) return null;
            s = System.Text.RegularExpressions.Regex.Replace(s, @"[\u0000-\u001F\u007F]", " ").Trim();
            if (s.Length > max) s = s.Substring(0, max);
            return s;
        }

        private static bool TryCoord(string latS, string lonS, out double lat, out double lon)
        {
            lon = 0;
            return double.TryParse(latS, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
                   double.TryParse(lonS, NumberStyles.Float, CultureInfo.InvariantCulture, out lon) &&
                   lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180 && !(lat == 0 && lon == 0);
        }

        private static object Err(string message) => new { ok = false, message };
        private static object Need() => new { ok = false, needsSignIn = true, message = "Please sign in." };

        private void Write(object o) => ctx.Response.Write(JsonConvert.SerializeObject(o));

        private void Fail(int code, string message)
        {
            ctx.Response.StatusCode = code;
            ctx.Response.TrySkipIisCustomErrors = true;
            Write(new { ok = false, message });
        }
    }
}
