using System;
using System.Net.Mail;
using MySql.Data.MySqlClient;
using System.Configuration;
using System.Globalization;
using System.Net;
using System.IO;
using System.Web;
using System.Text;


namespace WildFireCheck
{
    public class SendEmailAlert
    {
        public static void SendWildfireEmails()
        {
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    string selectSql = @"SELECT email_address, home_address, fire_name, discovery_time, zipcode, distance_miles, area_acres_burned, percent_contained, wind_speed, wind_direction, home_location, wind_exposure, risk_level FROM wildfire_user_distance WHERE distance_miles <= 50 AND sent = 0"; // radius up to 50 mi (AlertMatcher)

                    using (MySqlCommand cmd = new MySqlCommand(selectSql, conn))
                    using (MySqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            string email = reader["email_address"].ToString();
                            string homeAddress = reader["home_address"].ToString();
                            string fireTitle = reader["fire_name"].ToString();
                            string discoveryDate = reader["discovery_time"].ToString();
                            string zipcode = reader["zipcode"].ToString();

                            double distanceMiles = 0;
                            double.TryParse(reader["distance_miles"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out distanceMiles);

                            string areaAcresBurned = reader["area_acres_burned"].ToString();
                            string percentContained = reader["percent_contained"].ToString();

                            double windSpeed = 0;
                            double.TryParse(reader["wind_speed"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out windSpeed);

                            string windDirection = reader["wind_direction"].ToString();
                            string homeLocation = reader["home_location"].ToString();
                            string windExposure = reader["wind_exposure"].ToString();
                            string riskLevel = reader["risk_level"].ToString();

                            var alert = new AlertDetails
                            {
                                FireName = fireTitle,
                                Discovered = discoveryDate,
                                Zipcode = zipcode,
                                HomeAddress = homeAddress,
                                DistanceMiles = distanceMiles,
                                HomeLocation = homeLocation,
                                AcresBurned = areaAcresBurned,
                                PercentContained = percentContained,
                                WindSpeedMph = windSpeed,
                                WindDirection = windDirection,
                                WindExposure = windExposure,
                                RiskLevel = riskLevel
                            };

                            try
                            {
                                // Email, unless the person turned email off in the app (they still get the phone notification)
                                string token = null, status = "off";
                                if (PushNotifier.WantsEmail(email))
                                {
                                    string error;
                                    status = SendAlertEmail(email, alert, out token, out error) ? "sent" : "failed";
                                }
                                UpdateSentFlag(email); // mark as sent (before the push, so the app's bell count includes it)
                                int phones = PushNotifier.SendFireAlert(email, alert); // iPhone/Android app notification (0 if push isn't set up)
                                RecordDelivery(email, fireTitle, reader["discovery_time"], token, status, phones); // Admin → Alerts sent report
                            }
                            catch (Exception exEmail)
                            {
                                Console.WriteLine($"Failed to send email to {email}: {exEmail.Message}");
                            }
                        }
                    }

                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error sending wildfire alerts: " + ex.Message);
            }
        }


        private static void UpdateSentFlag(string email)
        {
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    string selectSql = @"UPDATE wildfire_user_distance SET sent = 1 WHERE email_address = @Email AND distance_miles <= 50";
                    using (MySqlCommand cmd = new MySqlCommand(selectSql, conn))
                    {
                        cmd.Parameters.AddWithValue("@Email", email);
                        cmd.ExecuteNonQuery();
                    }
                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error sending wildfire alerts: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Alert model + HTML template
        // ------------------------------------------------------------------
        public class AlertDetails
        {
            public string FireName;
            public string Discovered;
            public string Zipcode;
            public string HomeAddress;
            public double DistanceMiles;
            public string HomeLocation;     // e.g. "North-East of"
            public string AcresBurned;
            public string PercentContained;
            public double WindSpeedMph;
            public string WindDirection;
            public string WindExposure;     // DOWNWIND / UPWIND / CROSSWIND
            public string RiskLevel;        // EXTREME / HIGH / MEDIUM / LOW
        }

        private static string H(string s) => HttpUtility.HtmlEncode(s ?? "");

        private static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "—";
            s = s.Trim();
            return s.Equals("Not Available", StringComparison.OrdinalIgnoreCase) || s.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? "—" : s;
        }

        private static string Title(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "—";
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Trim().ToLowerInvariant());
        }

        private static string RiskColor(string risk)
        {
            switch ((risk ?? "").Trim().ToUpperInvariant())
            {
                case "EXTREME": return "#9c1c1c";
                case "HIGH": return "#c62828";
                case "MEDIUM": return "#b86e00";
                default: return "#1d7a4c";
            }
        }

        private static string Row(string label, string valueHtml)
        {
            return $@"<tr>
<td style=""padding:10px 0;border-bottom:1px solid #eee7de;font:13px/1.4 Arial,Helvetica,sans-serif;color:#7a8089;width:44%;"">{label}</td>
<td style=""padding:10px 0;border-bottom:1px solid #eee7de;font:bold 14px/1.4 Arial,Helvetica,sans-serif;color:#1c1f23;text-align:right;"">{valueHtml}</td>
</tr>";
        }

        // Map link opens centred on the fire's ZIP code (e.g. https://www.wildfirecheck.com/?zip=92887)
        private static string MapLink(AlertDetails a)
        {
            string z = (a.Zipcode ?? "").Trim();
            if (z.Length >= 5 && System.Text.RegularExpressions.Regex.IsMatch(z.Substring(0, 5), "^[0-9]{5}$"))
                return "https://www.wildfirecheck.com/?zip=" + z.Substring(0, 5) + "&utm_source=alert&utm_medium=email";
            return "https://www.wildfirecheck.com/?utm_source=alert&utm_medium=email";
        }

        public static string BuildAlertHtml(AlertDetails a) => BuildAlertHtml(a, null);

        /// <param name="recipient">Adds the personal Unsubscribe link (null: "reply unsubscribe").</param>
        public static string BuildAlertHtml(AlertDetails a, string recipient)
        {
            string risk = string.IsNullOrWhiteSpace(a.RiskLevel) ? "" : a.RiskLevel.Trim().ToUpperInvariant();
            string riskColor = RiskColor(risk);
            string distance = a.DistanceMiles.ToString("0.0", CultureInfo.InvariantCulture);
            // "Your home at 1 Oak St" (older sign-ups), "The ZIP 92887 area", "Your saved location (ZIP 92887)"
            string zipOnly;
            string kind = SubscriberLocation.LabelKind(a.HomeAddress, out zipOnly);
            string home = kind == "address"
                ? (string.IsNullOrWhiteSpace(a.HomeAddress) || a.HomeAddress == "Unknown" ? "Your home" : "Your home at <b style=\"color:#1c1f23;\">" + H(a.HomeAddress) + "</b>")
                : "<b style=\"color:#1c1f23;\">" + H(SubscriberLocation.Describe(a.HomeAddress, true)) + "</b>";
            string fromWhere = kind == "zip" ? (zipOnly == null ? "your area" : "ZIP " + zipOnly) : kind == "gps" ? "your location" : "your home";
            string loc = Clean(a.HomeLocation);
            string homeSentence;
            if (loc.StartsWith("Very Close", StringComparison.OrdinalIgnoreCase))
                homeSentence = $"{home} is <b style=\"color:#c62828;\">very close to the fire</b> (about {distance} mi).";
            else if (loc == "—")
                homeSentence = $"{home} is about <b style=\"color:#1c1f23;\">{distance} miles</b> from the fire.";
            else
                homeSentence = $"{home} is about <b style=\"color:#1c1f23;\">{distance} miles</b> {H(loc.ToLowerInvariant())} the fire.";
            string wind = a.WindSpeedMph > 0
                ? $"{a.WindSpeedMph.ToString("0", CultureInfo.InvariantCulture)} mph {H(Clean(a.WindDirection))}"
                : H(Clean(a.WindDirection));
            string exposure = Clean(a.WindExposure);
            string exposureNote = exposure.Equals("DOWNWIND", StringComparison.OrdinalIgnoreCase)
                ? "<span style=\"color:#c62828;\">Downwind: smoke and embers may head toward you</span>"
                : H(Title(exposure));

            var sb = new StringBuilder();
            sb.Append($@"<!DOCTYPE html><html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><title>Wildfire alert</title></head>
<body style=""margin:0;padding:0;background:#f4efe9;"">
<div style=""display:none;max-height:0;overflow:hidden;"">{H(a.FireName)} detected about {distance} mi from {H(fromWhere)}.</div>
<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f4efe9;"">
<tr><td align=""center"" style=""padding:24px 12px;"">
<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;background:#ffffff;border-radius:16px;overflow:hidden;border:1px solid #e9e2d9;"">
  <tr><td style=""padding:20px 28px;border-bottom:1px solid #eee7de;"">
    <a href=""https://www.wildfirecheck.com/""><img src=""https://www.wildfirecheck.com/Media/wildfirecheck-log.png"" width=""150"" alt=""WildFireCheck"" style=""display:block;border:0;""></a>
  </td></tr>
  <tr><td style=""background:{riskColor};padding:14px 28px;font:bold 13px/1.4 Arial,Helvetica,sans-serif;color:#ffffff;letter-spacing:.06em;text-transform:uppercase;"">
    &#128293; Wildfire alert{(risk.Length > 0 ? " &middot; " + H(risk) + " risk" : "")}
  </td></tr>
  <tr><td style=""padding:28px 28px 8px;"">
    <h1 style=""margin:0 0 8px;font:bold 26px/1.2 Arial,Helvetica,sans-serif;color:#1c1f23;"">{H(a.FireName)}</h1>
    <p style=""margin:0;font:16px/1.5 Arial,Helvetica,sans-serif;color:#474d55;"">
      A new fire has been detected near you. {homeSentence}
    </p>
  </td></tr>
  <tr><td style=""padding:12px 28px 4px;"">
    <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"">");
            sb.Append(Row("Distance from " + H(fromWhere), distance + " mi"));
            sb.Append(Row("Discovered", H(Clean(a.Discovered)) + (Clean(a.Zipcode) == "—" ? "" : " &middot; ZIP " + H(a.Zipcode))));
            sb.Append(Row("Acres burned", H(Clean(a.AcresBurned))));
            sb.Append(Row("Contained", H(Clean(a.PercentContained))));
            sb.Append(Row("Wind", wind));
            sb.Append(Row("Wind exposure", exposureNote));
            if (risk.Length > 0) sb.Append(Row("Risk level", $"<span style=\"color:{riskColor};\">{H(risk)}</span>"));
            sb.Append($@"
    </table>
  </td></tr>
  <tr><td align=""center"" style=""padding:24px 28px 8px;"">
    <a href=""{MapLink(a)}"" style=""display:inline-block;background:#ee5a2b;color:#ffffff;font:bold 15px/1 Arial,Helvetica,sans-serif;text-decoration:none;padding:15px 28px;border-radius:999px;"">View live wildfire map</a>
  </td></tr>
  <tr><td style=""padding:20px 28px 8px;"">
    <div style=""background:#fff5e3;border-radius:12px;padding:16px 18px;font:14px/1.55 Arial,Helvetica,sans-serif;color:#5c3a00;"">
      <b>Get ready now</b><br>
      &bull; Check local emergency alerts and follow official evacuation orders.<br>
      &bull; Keep your phone charged and a go-bag by the door.<br>
      &bull; If you have a pre-soak sprinkler system, consider starting it.<br>
      &bull; No system yet? <a href=""https://www.wildfirecheck.com/installation-service.html?utm_source=alert&amp;utm_medium=email#request"" style=""color:#b13a14;"">Request installation help</a> for the future.
    </div>
  </td></tr>
  <tr><td style=""padding:20px 28px 26px;font:12px/1.6 Arial,Helvetica,sans-serif;color:#7a8089;"">
    This is an automated, informational alert from WildFireCheck.com based on public fire data, which may be delayed or incomplete. It is not an official emergency notice.<br><br>
    You receive this because you subscribed with this address. {StopHtml(recipient)}<br>
    WildFireCheck &middot; Yorba Linda, CA 92887 &middot; <a href=""mailto:info@wildfirecheck.com"" style=""color:#d4461a;"">info@wildfirecheck.com</a>
  </td></tr>
</table>
</td></tr>
</table>
</body></html>");
            return sb.ToString();
        }

        private static string StopHtml(string recipient) =>
            recipient == null ? "To stop alerts, reply with &ldquo;unsubscribe&rdquo;." : Unsubscribe.FooterHtml(recipient, "wildfire alerts");

        private static string StopText(string recipient) =>
            recipient == null ? "To stop alerts, reply with \"unsubscribe\"." : Unsubscribe.FooterText(recipient);

        public static string BuildAlertText(AlertDetails a) => BuildAlertText(a, null);

        public static string BuildAlertText(AlertDetails a, string recipient)
        {
            string distance = a.DistanceMiles.ToString("0.0", CultureInfo.InvariantCulture);
            return
$@"WILDFIRE ALERT{(string.IsNullOrWhiteSpace(a.RiskLevel) ? "" : " - " + a.RiskLevel.Trim().ToUpperInvariant() + " RISK")}

{a.FireName}
Detected about {distance} miles from {SubscriberLocation.Describe(a.HomeAddress)}.

Discovered: {Clean(a.Discovered)} (ZIP {Clean(a.Zipcode)})
Acres burned: {Clean(a.AcresBurned)}
Contained: {Clean(a.PercentContained)}
Wind: {(a.WindSpeedMph > 0 ? a.WindSpeedMph.ToString("0", CultureInfo.InvariantCulture) + " mph " : "")}{Clean(a.WindDirection)}
Wind exposure: {Title(Clean(a.WindExposure))}

View the live map: {MapLink(a)}

Check local emergency alerts and follow official evacuation orders.
This is an informational alert based on public fire data and is not an official emergency notice.
{StopText(recipient)}";
        }

        public static void SendEmailWildFireAlert(string recipient, AlertDetails alert)
        {
            string zipOnly;
            string kind = SubscriberLocation.LabelKind(alert.HomeAddress, out zipOnly);
            string fromWhere = kind == "zip" ? (zipOnly == null ? "your area" : "ZIP " + zipOnly) : kind == "gps" ? "your location" : "your home";
            string subject = $"Wildfire alert: {alert.FireName} is {alert.DistanceMiles.ToString("0.0", CultureInfo.InvariantCulture)} mi from {fromWhere}";
            SendHtmlEmail(recipient, subject, BuildAlertHtml(alert, recipient), BuildAlertText(alert, recipient));
        }

        /// <summary>Sends the alert email and returns whether the mail server accepted it, plus its tracking token.</summary>
        public static bool SendAlertEmail(string recipient, AlertDetails alert, out string token, out string error)
        {
            string zipOnly;
            string kind = SubscriberLocation.LabelKind(alert.HomeAddress, out zipOnly);
            string fromWhere = kind == "zip" ? (zipOnly == null ? "your area" : "ZIP " + zipOnly) : kind == "gps" ? "your location" : "your home";
            string subject = $"Wildfire alert: {alert.FireName} is {alert.DistanceMiles.ToString("0.0", CultureInfo.InvariantCulture)} mi from {fromWhere}";
            return EmailTracker.SendTracked(recipient, "alert", subject, BuildAlertHtml(alert, recipient), BuildAlertText(alert, recipient), out error, out token, null,
                                            "WildFireCheck Alerts", Unsubscribe.Link(recipient));
        }

        // ------------------------------------------------------------------ delivery record (Admin → Alerts sent)
        private static volatile bool _deliveryColsReady;

        /// <summary>Adds sent_at / email_token / email_status / push_count to wildfire_user_distance once.</summary>
        public static bool EnsureDeliveryColumns(MySqlConnection c)
        {
            if (_deliveryColsReady) return true;
            try
            {
                using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'wildfire_user_distance' AND COLUMN_NAME = 'email_token'", c))
                {
                    if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                        using (var alter = new MySqlCommand(@"ALTER TABLE wildfire_user_distance ADD COLUMN sent_at DATETIME NULL, ADD COLUMN email_token VARCHAR(40) NULL,
                                ADD COLUMN email_status VARCHAR(10) NULL, ADD COLUMN push_count INT NULL", c))
                            alter.ExecuteNonQuery();
                }
                _deliveryColsReady = true;
            }
            catch (Exception ex) { SiteMailer.Log("wildfire_user_distance delivery columns: " + ex.Message); }
            return _deliveryColsReady;
        }

        private static void RecordDelivery(string email, string fireName, object discovered, string token, string status, int phones)
        {
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;
            try
            {
                using (var conn = new MySqlConnection(connStr))
                {
                    conn.Open();
                    if (!EnsureDeliveryColumns(conn)) return;
                    using (var cmd = new MySqlCommand(@"UPDATE wildfire_user_distance SET sent_at = @at, email_token = @t, email_status = @s, push_count = @p
                            WHERE email_address = @e AND fire_name = @f AND discovery_time <=> @d AND sent_at IS NULL", conn))
                    {
                        cmd.Parameters.AddWithValue("@at", PushNotifier.NowPacific()); // Pacific, like date_checked
                        cmd.Parameters.AddWithValue("@t", (object)token ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@s", status);
                        cmd.Parameters.AddWithValue("@p", phones);
                        cmd.Parameters.AddWithValue("@e", email);
                        cmd.Parameters.AddWithValue("@f", fireName);
                        cmd.Parameters.AddWithValue("@d", discovered ?? DBNull.Value);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex) { SiteMailer.Log("Alert delivery record failed: " + ex.Message); }
        }

        // Kept for backward compatibility with any caller still passing a pre-built HTML snippet.
        public static void SendEmailWildFireAlert(string recipient, string firename)
        {
            string htmlBody = $@"<div style='font-family:Arial,sans-serif;line-height:1.6;color:#1c1f23;max-width:600px;margin:0 auto;border:1px solid #e9e2d9;border-radius:16px;padding:24px;'>
<h2 style='margin-top:0;color:#c62828;'>&#128293; Wildfire alert</h2>
<p>{firename}</p>
<p><a href='https://www.wildfirecheck.com/' style='display:inline-block;background:#ee5a2b;color:#fff;text-decoration:none;padding:12px 22px;border-radius:999px;font-weight:bold;'>View live wildfire map</a></p>
<p style='font-size:12px;color:#7a8089;'>Automated alert from WildFireCheck.com &middot; Yorba Linda, CA 92887</p></div>";
            string plainTextBody = "Wildfire alert: new fire activity has been detected near your registered location. Visit https://www.wildfirecheck.com/ for details.";
            SendHtmlEmail(recipient, "Wildfire alert: new fire detected near your home", htmlBody, plainTextBody);
        }

        private static void SendHtmlEmail(string recipient, string subject, string htmlBody, string plainTextBody)
        {
            // All mail goes through SiteMailer (shared settings, certificate handling and error logging)
            EmailTracker.SendTracked(recipient, "alert", subject, htmlBody, plainTextBody, "WildFireCheck Alerts");
        }
    }
}
