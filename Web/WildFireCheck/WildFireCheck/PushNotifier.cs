using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WildFireCheck
{
    /// <summary>
    /// Push notifications to the WildFireCheck iPhone and Android apps through Firebase Cloud Messaging (FCM HTTP v1).
    /// One server call reaches both platforms (Firebase forwards to Apple for iPhones).
    ///
    /// Setup (Docs/MOBILE-SETUP.md):
    ///   1. Firebase console → Project settings → Service accounts → "Generate new private key" (a .json file).
    ///   2. Save it as App_Data/firebase-service-account.json (App_Data is never served to the web).
    ///   3. Web.config: Push:Enabled = true (and optionally Push:ServiceAccountFile).
    /// Every send is logged to App_Data/push_log.txt. Phones that uninstalled the app are removed automatically.
    /// </summary>
    public static class PushNotifier
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly object TokenLock = new object();
        private static string _accessToken;
        private static DateTime _accessTokenExpiresUtc = DateTime.MinValue;
        private static JObject _account;

        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        public static bool Enabled
        {
            get
            {
                bool on;
                return bool.TryParse(ConfigurationManager.AppSettings["Push:Enabled"], out on) && on && Account() != null;
            }
        }

        /// <summary>"North-East of" (home relative to fire) → "south-west" (fire relative to home); null if unknown/very close.</summary>
        private static string FireDirection(string homeLocation)
        {
            switch ((homeLocation ?? "").Trim().ToLowerInvariant())
            {
                case "north-east of": return "south-west";
                case "north-west of": return "south-east";
                case "south-east of": return "north-west";
                case "south-west of": return "north-east";
                case "north of": return "south";
                case "south of": return "north";
                case "east of": return "west";
                case "west of": return "east";
                default: return null;
            }
        }

        // ------------------------------------------------------------------ public API
        /// <summary>Sends a wildfire alert to every phone signed in with this email. Never throws.</summary>
        /// <returns>The number of phones it reached (0 when push is off or no phone is registered).</returns>
        public static int SendFireAlert(string email, SendEmailAlert.AlertDetails a)
        {
            try
            {
                if (!Enabled || string.IsNullOrWhiteSpace(email)) return 0;
                // home_location says where the HOME is relative to the fire ("North-East of"), so the fire is the opposite way
                string zipOnly;
                string kind = SubscriberLocation.LabelKind(a.HomeAddress, out zipOnly);
                string place = kind == "zip" ? (zipOnly == null ? "your area" : "ZIP " + zipOnly) : kind == "gps" ? "your location" : "your home";
                string dir = FireDirection(a.HomeLocation);
                string where = dir == null ? "from " + place : dir + " of " + place;
                string title = "🔥 " + Short(a.FireName, 60) + " – " + a.DistanceMiles.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " mi away";
                string body = "New fire reported about " + a.DistanceMiles.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " mi " + where +
                              (string.IsNullOrWhiteSpace(a.RiskLevel) ? "" : ". Risk: " + a.RiskLevel.Trim().ToLowerInvariant()) +
                              ". Tap for the map. Follow official evacuation orders.";
                return SendToEmail(email, title, body, new Dictionary<string, string> { { "type", "alert" }, { "fire", a.FireName ?? "" } });
            }
            catch (Exception ex) { Log("ERROR " + email + ": " + ex.Message); return 0; }
        }

        /// <summary>Sends to every registered phone of the chat/app user with this email.</summary>
        public static int SendToEmail(string email, string title, string body, Dictionary<string, string> data)
        {
            int userId;
            using (var c = new MySqlConnection(ConnStr))
            {
                c.Open();
                Community.EnsureTables(c);
                using (var cmd = new MySqlCommand("SELECT id FROM chat_users WHERE email = @e AND banned = 0 LIMIT 1", c))
                {
                    cmd.Parameters.AddWithValue("@e", email.Trim().ToLowerInvariant());
                    object v = cmd.ExecuteScalar();
                    if (v == null || v == DBNull.Value) { Log("NOT SENT 0/0 to " + email + " (no app account): " + title); return 0; }
                    userId = Convert.ToInt32(v);
                }
            }
            return SendToUser(userId, email, title, body, data, "fire_alerts", null);
        }

        /// <summary>
        /// Sends to every registered phone of one app user.
        /// channel: Android notification channel ("fire_alerts" or "chat"). tag: notifications with the same tag replace each other.
        /// </summary>
        public static int SendToUser(int userId, string email, string title, string body, Dictionary<string, string> data, string channel, string tag)
        {
            var devices = new List<KeyValuePair<int, string>>(); // id, token
            int badge = 0;
            using (var c = new MySqlConnection(ConnStr))
            {
                c.Open();
                Community.EnsureTables(c);
                using (var cmd = new MySqlCommand(@"SELECT d.id, d.token FROM app_devices d JOIN chat_users u ON u.id = d.user_id
                                                    WHERE d.user_id = @u AND u.banned = 0", c))
                {
                    cmd.Parameters.AddWithValue("@u", userId);
                    using (var r = cmd.ExecuteReader())
                        while (r.Read()) devices.Add(new KeyValuePair<int, string>(Convert.ToInt32(r["id"]), r["token"].ToString()));
                }
                if (devices.Count == 0) { Log("NOT SENT 0/0 to " + email + " (no phone registered): " + title); return 0; }
                try { badge = UnreadCount(c, email) + ChatNotifier.UnreadTotal(c, userId); } catch { badge = 0; }
            }

            int sent = 0;
            foreach (var d in devices)
            {
                string result = SendOne(d.Value, title, body, data, badge, channel, tag);
                if (result == "ok") sent++;
                else if (result == "gone") RemoveDevice(d.Key);
            }
            Log((sent > 0 ? "SENT " : "NOT SENT ") + sent + "/" + devices.Count + " to " + email + (channel == "chat" ? " [chat]" : "") + ": " + title);
            return sent;
        }

        /// <summary>Alerts and messages newer than the last time this person opened the bell (used for the app badge).</summary>
        public static int UnreadCount(MySqlConnection c, string email)
        {
            EnsureMessagesTable(c);
            const string seen = "IFNULL((SELECT s.alerts_seen_at FROM app_user_state s JOIN chat_users u ON u.id = s.user_id WHERE u.email = @e LIMIT 1), '1970-01-01')";
            using (var cmd = new MySqlCommand(@"SELECT
                    (SELECT COUNT(*) FROM wildfire_user_distance d
                      WHERE d.email_address = @e AND d.distance_miles <= 50 AND d.date_checked > " + seen + @") +
                    (SELECT COUNT(*) FROM app_messages m WHERE m.email = @e AND m.created_at > " + seen + ")", c))
            {
                cmd.Parameters.AddWithValue("@e", email.Trim().ToLowerInvariant());
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        // ------------------------------------------------------------------ messages from the admin panel (shown in the app's bell)
        private static volatile bool _messagesReady;

        /// <summary>
        /// app_messages: text sent from Admin → Overview → "Send a message to the app". It shows in the person's bell
        /// list (and counts as unread) even when phone notifications are off or blocked.
        /// created_at is Pacific time, like wildfire_user_distance.date_checked, so both share one "seen" time.
        /// </summary>
        public static void EnsureMessagesTable(MySqlConnection c)
        {
            if (_messagesReady) return;
            using (var cmd = new MySqlCommand(@"CREATE TABLE IF NOT EXISTS app_messages (
                    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                    email VARCHAR(190) NOT NULL,
                    title VARCHAR(100) NOT NULL,
                    body VARCHAR(600) NOT NULL,
                    created_at DATETIME NOT NULL,
                    sent_by VARCHAR(100) NULL,
                    KEY ix_app_messages_email (email, created_at)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4", c))
                cmd.ExecuteNonQuery();
            _messagesReady = true;
        }

        public static DateTime NowPacific()
        {
            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time")); }
            catch { return DateTime.UtcNow.AddHours(-8); }
        }

        /// <summary>Saves a message to this person's bell. Returns the new message id.</summary>
        public static long SaveMessage(string email, string title, string body, string sentBy)
        {
            using (var c = new MySqlConnection(ConnStr))
            {
                c.Open();
                EnsureMessagesTable(c);
                using (var cmd = new MySqlCommand(@"INSERT INTO app_messages (email, title, body, created_at, sent_by) VALUES (@e, @t, @b, @at, @by)", c))
                {
                    cmd.Parameters.AddWithValue("@e", email.Trim().ToLowerInvariant());
                    cmd.Parameters.AddWithValue("@t", title);
                    cmd.Parameters.AddWithValue("@b", body);
                    cmd.Parameters.AddWithValue("@at", NowPacific());
                    cmd.Parameters.AddWithValue("@by", sentBy ?? "");
                    cmd.ExecuteNonQuery();
                    return cmd.LastInsertedId;
                }
            }
        }

        /// <summary>False if the person turned off email alerts in the app (they still get push notifications).</summary>
        public static bool WantsEmail(string email)
        {
            try
            {
                using (var c = new MySqlConnection(ConnStr))
                {
                    c.Open();
                    if (!MobileApi.EnsureSubscribeColumns(c)) return true;
                    using (var cmd = new MySqlCommand("SELECT email_alerts FROM users_subscribe WHERE email_address = @e LIMIT 1", c))
                    {
                        cmd.Parameters.AddWithValue("@e", email);
                        object v = cmd.ExecuteScalar();
                        return v == null || v == DBNull.Value || Convert.ToInt32(v) != 0;
                    }
                }
            }
            catch { return true; } // when in doubt, send the email
        }

        // ------------------------------------------------------------------ FCM
        /// <returns>"ok", "gone" (token no longer valid: remove it) or "error"</returns>
        private static string SendOne(string token, string title, string body, Dictionary<string, string> data, int badge, string channel, string tag)
        {
            if (string.IsNullOrEmpty(channel)) channel = "fire_alerts";
            var apnsHeaders = new Dictionary<string, string> { { "apns-priority", "10" } };
            if (!string.IsNullOrEmpty(tag)) apnsHeaders["apns-collapse-id"] = tag.Length > 60 ? tag.Substring(0, 60) : tag;
            var aps = new Dictionary<string, object> { { "sound", "default" }, { "badge", badge } };
            if (!string.IsNullOrEmpty(tag)) aps["thread-id"] = tag; // groups a chat's notifications together on iPhone
            var account = Account();
            string projectId = ConfigurationManager.AppSettings["Push:FirebaseProjectId"];
            if (string.IsNullOrWhiteSpace(projectId)) projectId = (string)account["project_id"];

            var message = new
            {
                message = new
                {
                    token,
                    notification = new { title, body },
                    data,
                    android = new
                    {
                        priority = "HIGH",
                        notification = new { channel_id = channel, sound = "default", notification_count = badge, tag = string.IsNullOrEmpty(tag) ? null : tag }
                    },
                    apns = new
                    {
                        headers = apnsHeaders,
                        payload = new { aps }
                    }
                }
            };

            using (var req = new HttpRequestMessage(HttpMethod.Post, "https://fcm.googleapis.com/v1/projects/" + Uri.EscapeDataString(projectId) + "/messages:send"))
            {
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken());
                req.Content = new StringContent(JsonConvert.SerializeObject(message, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }), Encoding.UTF8, "application/json");
                using (var res = Http.SendAsync(req).GetAwaiter().GetResult())
                {
                    if (res.IsSuccessStatusCode) return "ok";
                    string text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    // 404 UNREGISTERED = app uninstalled; 400 INVALID_ARGUMENT on the token = bad token
                    if ((int)res.StatusCode == 404 || text.IndexOf("UNREGISTERED", StringComparison.Ordinal) >= 0 ||
                        (text.IndexOf("INVALID_ARGUMENT", StringComparison.Ordinal) >= 0 && text.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0))
                        return "gone";
                    Log("FCM " + (int)res.StatusCode + ": " + Short(text, 300));
                    return "error";
                }
            }
        }

        private static string AccessToken()
        {
            lock (TokenLock)
            {
                if (_accessToken != null && DateTime.UtcNow < _accessTokenExpiresUtc) return _accessToken;

                var account = Account();
                string tokenUri = (string)account["token_uri"] ?? "https://oauth2.googleapis.com/token";
                long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                string header = B64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
                string claims = B64Url(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new
                {
                    iss = (string)account["client_email"],
                    scope = "https://www.googleapis.com/auth/firebase.messaging",
                    aud = tokenUri,
                    iat = now,
                    exp = now + 3600
                })));
                string unsigned = header + "." + claims;
                byte[] sig;
                using (RSA rsa = new RSACng())
                {
                    rsa.ImportParameters(Pkcs8.ParsePem((string)account["private_key"]));
                    sig = rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
                string jwt = unsigned + "." + B64Url(sig);

                var form = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"),
                    new KeyValuePair<string, string>("assertion", jwt)
                });
                using (var res = Http.PostAsync(tokenUri, form).GetAwaiter().GetResult())
                {
                    string text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (!res.IsSuccessStatusCode) throw new InvalidOperationException("Google sign-in for push failed (" + (int)res.StatusCode + "): " + Short(text, 300));
                    var j = JObject.Parse(text);
                    _accessToken = (string)j["access_token"];
                    int expiresIn = (int?)j["expires_in"] ?? 3600;
                    _accessTokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn - 300));
                    return _accessToken;
                }
            }
        }

        private static JObject Account()
        {
            if (_account != null) return _account;
            try
            {
                string file = ConfigurationManager.AppSettings["Push:ServiceAccountFile"];
                if (string.IsNullOrWhiteSpace(file)) file = "~/App_Data/firebase-service-account.json";
                string path = file.StartsWith("~/") ? Path.Combine(HttpRuntime.AppDomainAppPath, file.Substring(2).Replace('/', Path.DirectorySeparatorChar)) : file;
                if (!File.Exists(path)) return null;
                var j = JObject.Parse(File.ReadAllText(path));
                if (j["private_key"] == null || j["client_email"] == null) { Log("ERROR: the service account file is missing private_key/client_email."); return null; }
                _account = j;
                return j;
            }
            catch (Exception ex) { Log("ERROR reading service account file: " + ex.Message); return null; }
        }

        private static void RemoveDevice(int id)
        {
            try
            {
                using (var c = new MySqlConnection(ConnStr))
                using (var cmd = new MySqlCommand("DELETE FROM app_devices WHERE id = @id", c))
                {
                    c.Open();
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.ExecuteNonQuery();
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ helpers
        private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static string Short(string s, int max)
        {
            s = (s ?? "").Trim();
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        public static void Log(string message)
        {
            try
            {
                string path = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "push_log.txt");
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
            }
            catch { }
        }

        /// <summary>Reads the RSA key from the service-account file ("-----BEGIN PRIVATE KEY-----", PKCS#8).</summary>
        internal static class Pkcs8
        {
            public static RSAParameters ParsePem(string pem)
            {
                var sb = new StringBuilder();
                foreach (var line in (pem ?? "").Replace("\\n", "\n").Split('\n'))
                {
                    string t = line.Trim();
                    if (t.Length == 0 || t.StartsWith("-----", StringComparison.Ordinal)) continue;
                    sb.Append(t);
                }
                return Parse(Convert.FromBase64String(sb.ToString()));
            }

            public static RSAParameters Parse(byte[] der)
            {
                int i = 0;
                Expect(der, ref i, 0x30); Length(der, ref i);              // PrivateKeyInfo
                Integer(der, ref i);                                        // version
                Expect(der, ref i, 0x30); int alg = Length(der, ref i); i += alg; // algorithm (rsaEncryption)
                Expect(der, ref i, 0x04); Length(der, ref i);               // OCTET STRING
                Expect(der, ref i, 0x30); Length(der, ref i);               // RSAPrivateKey
                Integer(der, ref i);                                        // version
                byte[] n = Integer(der, ref i), e = Integer(der, ref i), d = Integer(der, ref i),
                       p = Integer(der, ref i), q = Integer(der, ref i), dp = Integer(der, ref i),
                       dq = Integer(der, ref i), qi = Integer(der, ref i);
                int k = n.Length, half = (k + 1) / 2;
                return new RSAParameters
                {
                    Modulus = n, Exponent = e, D = Pad(d, k),
                    P = Pad(p, half), Q = Pad(q, half), DP = Pad(dp, half), DQ = Pad(dq, half), InverseQ = Pad(qi, half)
                };
            }

            private static void Expect(byte[] b, ref int i, byte tag)
            {
                if (i >= b.Length || b[i] != tag) throw new FormatException("Unexpected key format.");
                i++;
            }

            private static int Length(byte[] b, ref int i)
            {
                int first = b[i++];
                if (first < 0x80) return first;
                int count = first & 0x7F, len = 0;
                for (int k = 0; k < count; k++) len = (len << 8) | b[i++];
                return len;
            }

            private static byte[] Integer(byte[] b, ref int i)
            {
                Expect(b, ref i, 0x02);
                int len = Length(b, ref i);
                int start = i;
                i += len;
                while (len > 1 && b[start] == 0) { start++; len--; } // drop the sign byte
                var v = new byte[len];
                Buffer.BlockCopy(b, start, v, 0, len);
                return v;
            }

            private static byte[] Pad(byte[] v, int size)
            {
                if (v.Length == size) return v;
                if (v.Length > size) { var t = new byte[size]; Buffer.BlockCopy(v, v.Length - size, t, 0, size); return t; }
                var r = new byte[size];
                Buffer.BlockCopy(v, 0, r, size - v.Length, v.Length);
                return r;
            }
        }
    }
}
