using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Web;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Matches new fires to subscribers (runs in the background, see Global.asax).
    ///
    ///   • Each verified subscriber is alerted about fires within THEIR radius (5, 10, 25 or 50 mi; older subscribers 10 mi),
    ///     measured from their saved point: ZIP centre, current location, or (older sign-ups) home address.
    ///   • Only fires discovered in the last 3 days count, so a new subscriber isn't sent alerts about old fires.
    ///   • One alert per fire per subscriber (the email/push goes out from SendEmailAlert).
    ///
    /// Replaces the two older matchers in Default.aspx.cs: one only matched fires inside the subscriber's own ZIP code,
    /// the other failed on an SQL typo.
    /// </summary>
    public static class AlertMatcher
    {
        public const int FireMaxAgeDays = 3;

        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        private class Fire
        {
            public string Name, Status, Zip, Acres, Contained, WindDir;
            public DateTime Discovered;
            public double Lat, Lon, WindSpeed, WindDegree;
        }

        private class Sub
        {
            public string Email, Label;
            public double Lat, Lon;
            public int Radius;
        }

        public static async Task RunAsync()
        {
            try
            {
                using (var conn = new MySqlConnection(ConnStr))
                {
                    await conn.OpenAsync();
                    bool hasCols = SubscriberLocation.EnsureColumns(conn);

                    DateTime nowPacific = PacificNow();
                    var fires = new List<Fire>();
                    using (var cmd = new MySqlCommand(@"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained,
                                                              wind_speed, wind_direction, wind_degree
                                                       FROM wildfire_alerts
                                                       WHERE discovery_time >= @since AND latitude <> 0 AND longitude <> 0", conn))
                    {
                        cmd.Parameters.AddWithValue("@since", nowPacific.AddDays(-FireMaxAgeDays));
                        using (var r = await cmd.ExecuteReaderAsync())
                            while (await r.ReadAsync())
                                fires.Add(new Fire
                                {
                                    Name = Str(r["fire_name"]) ?? "Wildfire",
                                    Discovered = Convert.ToDateTime(r["discovery_time"]),
                                    Status = Str(r["status"]),
                                    Zip = Str(r["zipcode"]),
                                    Lat = Num(r["latitude"]),
                                    Lon = Num(r["longitude"]),
                                    Acres = Str(r["area_acres_burned"]) ?? "0",
                                    Contained = Str(r["percent_contained"]) ?? "0%",
                                    WindSpeed = Num(r["wind_speed"]),
                                    WindDir = Str(r["wind_direction"]) ?? "",
                                    WindDegree = Num(r["wind_degree"])
                                });
                    }
                    if (fires.Count == 0) return;

                    var subs = new List<Sub>();
                    string sql = "SELECT email_address, home_address, zipcode, latitude, longitude" + (hasCols ? ", alert_radius, location_source" : "") +
                                 " FROM users_subscribe WHERE confirm_email = 1 AND latitude IS NOT NULL AND latitude <> 0 AND longitude <> 0";
                    using (var cmd = new MySqlCommand(sql, conn))
                    using (var r = await cmd.ExecuteReaderAsync())
                        while (await r.ReadAsync())
                        {
                            int radius = hasCols && r["alert_radius"] != DBNull.Value ? Convert.ToInt32(r["alert_radius"]) : SubscriberLocation.DefaultRadius;
                            if (radius <= 0) radius = SubscriberLocation.DefaultRadius;
                            subs.Add(new Sub
                            {
                                Email = Str(r["email_address"]),
                                Lat = Num(r["latitude"]),
                                Lon = Num(r["longitude"]),
                                Radius = Math.Min(radius, SubscriberLocation.MaxRadius),
                                Label = SubscriberLocation.AlertLabel(hasCols ? Str(r["location_source"]) : null, Str(r["home_address"]), Str(r["zipcode"]))
                            });
                        }

                    foreach (var u in subs)
                    {
                        if (string.IsNullOrEmpty(u.Email)) continue;
                        double latPad = u.Radius / 69.0 + 0.05;
                        foreach (var w in fires)
                        {
                            if (Math.Abs(w.Lat - u.Lat) > latPad) continue; // cheap pre-filter
                            double dist = Miles(w.Lat, w.Lon, u.Lat, u.Lon);
                            if (dist > u.Radius) continue;

                            using (var chk = new MySqlCommand("SELECT COUNT(*) FROM wildfire_user_distance WHERE fire_name = @f AND email_address = @e AND discovery_time = @d", conn))
                            {
                                chk.Parameters.AddWithValue("@f", w.Name);
                                chk.Parameters.AddWithValue("@e", u.Email);
                                chk.Parameters.AddWithValue("@d", w.Discovered);
                                if (Convert.ToInt64(await chk.ExecuteScalarAsync()) > 0) continue; // already alerted about this fire
                            }

                            string homeLocation = HomeDirection(w.Lat, w.Lon, u.Lat, u.Lon);
                            string exposure = WindExposure(w.Lat, w.Lon, u.Lat, u.Lon, w.WindDegree);
                            string risk = Risk(dist, exposure, w.WindSpeed, w.Acres, w.Contained);

                            using (var ins = new MySqlCommand(@"INSERT INTO wildfire_user_distance
                                    (fire_name, discovery_time, status, zipcode, email_address, home_address, distance_miles, date_checked, sent, app,
                                     area_acres_burned, percent_contained, wind_speed, wind_direction, wind_exposure, home_location, risk_level)
                                    VALUES (@f, @d, @s, @z, @e, @ha, @dist, @now, 0, 0, @acres, @pct, @ws, @wd, @we, @hl, @rl)", conn))
                            {
                                ins.Parameters.AddWithValue("@f", w.Name);
                                ins.Parameters.AddWithValue("@d", w.Discovered);
                                ins.Parameters.AddWithValue("@s", w.Status ?? "");
                                ins.Parameters.AddWithValue("@z", w.Zip ?? "");
                                ins.Parameters.AddWithValue("@e", u.Email);
                                ins.Parameters.AddWithValue("@ha", u.Label ?? "");
                                ins.Parameters.AddWithValue("@dist", Math.Round(dist, 2));
                                ins.Parameters.AddWithValue("@now", PacificNow()); // Pacific time, like the rest of this table
                                ins.Parameters.AddWithValue("@acres", w.Acres);
                                ins.Parameters.AddWithValue("@pct", w.Contained);
                                ins.Parameters.AddWithValue("@ws", w.WindSpeed);
                                ins.Parameters.AddWithValue("@wd", w.WindDir);
                                ins.Parameters.AddWithValue("@we", exposure);
                                ins.Parameters.AddWithValue("@hl", homeLocation);
                                ins.Parameters.AddWithValue("@rl", risk);
                                await ins.ExecuteNonQueryAsync();
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Log(ex); }
        }

        // ------------------------------------------------------------------ scoring (same rules as before)
        private static string Risk(double dist, string exposure, double windSpeed, string acresS, string containedS)
        {
            double acres, pct;
            double.TryParse(acresS, NumberStyles.Any, CultureInfo.InvariantCulture, out acres);
            double.TryParse((containedS ?? "").Replace("%", "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out pct);

            int score = 0;
            if (dist <= 1) score += 4; else if (dist <= 3) score += 3; else if (dist <= 5) score += 2; else if (dist <= 10) score += 1;
            if (exposure == "DOWNWIND") score += 3; else if (exposure == "CROSSWIND") score += 1;
            if (windSpeed >= 25) score += 3; else if (windSpeed >= 15) score += 2; else if (windSpeed >= 8) score += 1;
            if (acres >= 5000) score += 3; else if (acres >= 1000) score += 2; else if (acres >= 100) score += 1;
            if (pct >= 100) score -= 3; else if (pct >= 70) score -= 2; else if (pct >= 40) score -= 1;
            if (score < 0) score = 0;

            string level = score >= 10 ? "EXTREME" : score >= 7 ? "HIGH" : score >= 4 ? "MEDIUM" : "LOW";
            if (pct >= 100) level = "LOW";
            return level;
        }

        /// <summary>Where the home is relative to the fire ("North-East of" = the home is north-east of the fire).</summary>
        private static string HomeDirection(double fireLat, double fireLon, double homeLat, double homeLon)
        {
            double dLat = homeLat - fireLat, dLon = homeLon - fireLon, t = 0.01;
            if (Math.Abs(dLat) < t && Math.Abs(dLon) < t) return "Very Close to";
            if (dLat >= t && dLon >= t) return "North-East of";
            if (dLat >= t && dLon <= -t) return "North-West of";
            if (dLat <= -t && dLon >= t) return "South-East of";
            if (dLat <= -t && dLon <= -t) return "South-West of";
            if (dLat >= t) return "North of";
            if (dLat <= -t) return "South of";
            if (dLon >= t) return "East of";
            if (dLon <= -t) return "West of";
            return "Unknown";
        }

        private static string WindExposure(double fireLat, double fireLon, double homeLat, double homeLon, double windDegree)
        {
            double dLon = Rad(homeLon - fireLon), l1 = Rad(fireLat), l2 = Rad(homeLat);
            double y = Math.Sin(dLon) * Math.Cos(l2);
            double x = Math.Cos(l1) * Math.Sin(l2) - Math.Sin(l1) * Math.Cos(l2) * Math.Cos(dLon);
            double bearingToHome = (Math.Atan2(y, x) * 180.0 / Math.PI + 360) % 360;
            double windTo = (windDegree + 180) % 360; // wind blows toward this direction
            double diff = Math.Abs(windTo - bearingToHome);
            if (diff > 180) diff = 360 - diff;
            return diff <= 45 ? "DOWNWIND" : diff >= 135 ? "UPWIND" : "CROSSWIND";
        }

        public static double Miles(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 3958.8;
            double dLat = Rad(lat2 - lat1), dLon = Rad(lon2 - lon1);
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return R * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        private static double Rad(double d) => d * Math.PI / 180.0;

        private static DateTime PacificNow()
        {
            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time")); }
            catch { return DateTime.UtcNow.AddHours(-8); }
        }

        private static string Str(object v) => v == null || v == DBNull.Value ? null : Convert.ToString(v, CultureInfo.InvariantCulture);

        private static double Num(object v)
        {
            double d;
            return v != null && v != DBNull.Value && double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        private static void Log(Exception ex)
        {
            try
            {
                string path = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "error_log.txt");
                File.AppendAllText(path, DateTime.Now.ToString("u") + " AlertMatcher ERROR: " + ex + Environment.NewLine);
            }
            catch { }
        }
    }
}
