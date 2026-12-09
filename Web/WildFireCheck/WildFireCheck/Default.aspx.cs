using System;
using System.Collections.Generic;
using System.Data;
using System.Net.Http;
using System.Net.Mail;
using System.Threading.Tasks;
using System.Web.UI;
using System.Web.UI.WebControls;
using MySql.Data.MySqlClient;
using Newtonsoft.Json.Linq;
using System.Configuration;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Linq;
using System.Net;
using System.IO;
using System.Web;
using System.Text;
using Newtonsoft.Json;

namespace WildFireCheck
{
    public partial class WildFireAlert : System.Web.UI.Page
    {        
        string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        protected async void Page_Load(object sender, EventArgs e)
        {
            if (!IsPostBack)
            {
                //LoadAllWildfireGrid();

                // PERF: seed check runs once per app start, not on every page view
                if (System.Threading.Interlocked.Exchange(ref _seedChecked, 1) == 0)
                {
                    try { await RunWildfireCheckAndMatch(); } catch (Exception ex) { LogError(ex); }
                }

                //AddWildFire processor = new AddWildFire();
                //await processor.SaveWildfiresAsync();

                // Check if we have coordinates saved from the button click
                if (Session["UserLat"] != null && Session["UserLon"] != null)
                {
                    double lat = (double)Session["UserLat"];
                    double lon = (double)Session["UserLon"];

                    LoadWildfireGrid(lat, lon);

                    // Remember the location client-side so the map doesn't prompt again
                    hdnLat.Value = lat.ToString(CultureInfo.InvariantCulture);
                    hdnLon.Value = lon.ToString(CultureInfo.InvariantCulture);

                    // Refresh the fire list UI (count badge etc.)
                    string script = "window.wfcShowFires && window.wfcShowFires();";
                    ClientScript.RegisterStartupScript(this.GetType(), "OpenNav", script, true);
                }


                //Load subscribers
                //LoadWildfireGridUserSubScribe();

                //wildfire_user_distance();
                // PERF: subscriber cross-matching is done by the Global.asax timer every 5 minutes.
                // Running it here made every page view wait for two full database passes.
                //await CrossMatchWildfiresAndSubscribers();
                //await CrossMatchWildfiresAndSubscribersUsingLAandLongAreaBurnedNotAvailable();

                //Send alert wildfire email
                //SendWildfireEmails();


                
                // PERF: the old full-page reload every 15 minutes was removed. The fire list refreshes
                // itself through Timer1 (UpdatePanel) and the map re-checks in the browser (wfc-app.js).



                // Check if the image was clicked via the URL parameter
                // Manual data refresh (?action=refresh). Throttled so bots/crawlers can't hammer the fire API.
                if (Request.QueryString["action"] == "refresh" && User != null && User.Identity.IsAuthenticated
                    && (DateTime.UtcNow - _lastManualRefreshUtc).TotalMinutes >= 2)
                {
                    _lastManualRefreshUtc = DateTime.UtcNow;
                    RegisterAsyncTask(new PageAsyncTask(async () =>
                    {
                        try
                        {
                            //Clear all wildfires
                            //ResetWildfireGrid();

                            AddWildFire service = new AddWildFire();
                            await service.SaveWildfiresAsync();

                            // Optional: Redirect back to the clean URL so it doesn't 
                            // re-run if the user hits "Refresh" in the browser
                            Response.Redirect("https://www.wildfirecheck.com/");
                            Session.Clear();
                        }
                        catch (Exception ex)
                        {
                            string logPath = Server.MapPath("~/App_Data/error_log.txt");
                            string errorText = DateTime.Now.ToString("u") + " ERROR: " + ex.ToString() + "\n";
                            System.IO.File.AppendAllText(logPath, errorText);
                        }
                    }));
                }
            }
        }


        private static int _seedChecked = 0;
        private static DateTime _lastManualRefreshUtc = DateTime.MinValue;

        private async Task RunWildfireCheckAndMatch()
        {
            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                // 1. Check if table has any data
                string checkSql = "SELECT COUNT(*) FROM wildfire_alerts";
                using (var cmd = new MySqlCommand(checkSql, conn))
                {
                    int count = Convert.ToInt32(await cmd.ExecuteScalarAsync());

                    if (count == 0)
                    {
                        AddWildFire processor = new AddWildFire();
                        await processor.SaveWildfiresAsync();

                        return; // Stop right here
                    }
                }
            }
        }

        // PERF/DoS: the nearest-fires list is cached per location (rounded to ~100 m) for 60 seconds, so repeated
        // requests (timer refreshes, many visitors checking the same ZIP, or floods) are served from memory.
        // Posting/deleting a community update bumps CommentsVersion, which invalidates the cache immediately.
        private static long _commentsVersion = 0;
        public static void BumpCommentsVersion() { System.Threading.Interlocked.Increment(ref _commentsVersion); }

        private class FireListCache
        {
            public DataTable Table;
            public Dictionary<string, List<FireComment>> Comments;
        }

        /// <summary>Search radius chosen with the slider (1–100 mi), sent with the location; remembered for the visit.</summary>
        private int ListRadius()
        {
            int r;
            if (hdnRadius != null && int.TryParse(hdnRadius.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) && r >= 1 && r <= 100)
            {
                Session["UserRadius"] = r;
                return r;
            }
            if (Session["UserRadius"] is int) return (int)Session["UserRadius"];
            return 5; // default search radius
        }

        /// <summary>
        /// The fire list: fires discovered in the last 7 days (same window as the status box above it) within the
        /// search radius, newest first. The page can also sort them by distance (Newest / Closest buttons).
        /// </summary>
        public void LoadWildfireGrid(double userLat, double userLon)
        {
            double lat = Math.Round(userLat, 3), lon = Math.Round(userLon, 3);
            int radius = ListRadius();
            if (hdnRadius != null) hdnRadius.Value = radius.ToString(CultureInfo.InvariantCulture);
            string key = "wfc:fires:" + lat.ToString("0.000", CultureInfo.InvariantCulture) + ":" + lon.ToString("0.000", CultureInfo.InvariantCulture) +
                         ":" + radius + ":" + System.Threading.Interlocked.Read(ref _commentsVersion);
            var cached = HttpRuntime.Cache[key] as FireListCache;

            if (cached == null)
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    // Last 7 days within the radius, newest first (discovery_time is stored in Pacific time)
                    string query = @"SELECT id, fire_name, area_acres_burned, percent_contained, discovery_time, zipcode, latitude, longitude, wind_speed, wind_direction,
                            (3959 * acos(LEAST(1.0, cos(radians(@userLat)) * cos(radians(latitude)) * cos(radians(longitude) - radians(@userLon)) + sin(radians(@userLat)) * sin(radians(latitude))))) AS distance 
                            FROM wildfire_alerts
                            WHERE discovery_time >= @since
                            HAVING distance <= @radius
                            ORDER BY discovery_time DESC, distance ASC LIMIT " + FireListLimit + ";";

                    using (MySqlCommand cmd = new MySqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@userLat", lat);
                        cmd.Parameters.AddWithValue("@userLon", lon);
                        cmd.Parameters.AddWithValue("@radius", radius);
                        cmd.Parameters.AddWithValue("@since", PacificNow().AddDays(-FireListDays));
                        conn.Open();
                        using (MySqlDataAdapter da = new MySqlDataAdapter(cmd))
                        {
                            DataTable dt = new DataTable();
                            da.Fill(dt);
                            PrefetchComments(conn, dt);
                            cached = new FireListCache { Table = dt, Comments = _commentCache };
                        }
                    }
                }
                if (cached.Comments != null) // don't cache a result whose comments failed to load
                    HttpRuntime.Cache.Insert(key, cached, null, DateTime.UtcNow.AddSeconds(60), System.Web.Caching.Cache.NoSlidingExpiration);
            }

            _commentCache = cached.Comments;
            DataTable copy;
            lock (cached) copy = cached.Table.Copy(); // each request binds its own copy (DataTable isn't thread-safe)
            newwildfirelist.DataSource = copy;
            newwildfirelist.DataBind();
        }

        protected void Timer1_Tick(object sender, EventArgs e)
        {
            //LoadWildfireGrid();
            double lat, lon;

            // Parse the values from the HiddenFields
            if (double.TryParse(hdnLat.Value, out lat) && double.TryParse(hdnLon.Value, out lon))
            {
                LoadWildfireGrid(lat, lon);
            }
            else
            {
                // Fallback: If no location is found, maybe load everything
                // LoadWildfireGrid(); 
            }
        }



        protected void btnInternalRefresh_Click(object sender, EventArgs e)
        {
            double lat, lon;
            if (double.TryParse(hdnLat.Value, out lat) && double.TryParse(hdnLon.Value, out lon))
            {
                // Save to session so the 15-minute refresh remembers the user
                Session["UserLat"] = lat;
                Session["UserLon"] = lon;

                LoadWildfireGrid(lat, lon);

                // Refresh the fire list UI (count badge etc.)
                string script = "window.wfcShowFires && window.wfcShowFires();";
                ScriptManager.RegisterStartupScript(this, GetType(), "StayOpen", script, true);
            }

            // After processing, redirect back to the same page
            //Response.Redirect(Request.RawUrl);
        }

        protected void OR1_btnInternalRefresh_Click(object sender, EventArgs e)
        {
            double lat, lon;

            // Parse the values that JavaScript just put into the HiddenFields
            if (double.TryParse(hdnLat.Value, out lat) && double.TryParse(hdnLon.Value, out lon))
            {
                // Only run the grid load if we have real coordinates (not 0,0)
                if (lat != 0 && lon != 0)
                {
                    LoadWildfireGrid(lat, lon);

                    // Re-open the sidebar via JS so the user sees the data
                    string openSidebar = "window.wfcShowFires && window.wfcShowFires();";
                    ScriptManager.RegisterStartupScript(this, GetType(), "OpenNav", openSidebar, true);
                }
            }
        }

        public void ORI1_LoadWildfireGrid(double userLat, double userLon)
        {
            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    // The Haversine Formula (3959 is Earth's radius in miles)
                    string query = @"
                SELECT id, fire_name, area_acres_burned, percent_contained, discovery_time, status, 
                       zipcode, latitude, longitude, wind_speed, wind_direction,
                       (3959 * acos(truncate(cos(radians(@userLat)) * cos(radians(latitude)) * cos(radians(longitude) - radians(@userLon)) +  sin(radians(@userLat)) * sin(radians(latitude)), 14))) AS distance
                FROM wildfire_alerts 
                HAVING distance <= 10 
                ORDER BY distance ASC LIMIT 200;";

                    using (MySqlCommand cmd = new MySqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@userLat", userLat);
                        cmd.Parameters.AddWithValue("@userLon", userLon);

                        using (MySqlDataAdapter da = new MySqlDataAdapter(cmd))
                        {
                            DataTable dt = new DataTable();
                            da.Fill(dt);
                            newwildfirelist.DataSource = dt;
                            newwildfirelist.DataBind();
                        }
                    }
                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                Response.Write("Filter Error: " + ex.Message);
            }
        }

        


        protected void btnLogoRefresh_Click(object sender, ImageClickEventArgs e)
        {
            RegisterAsyncTask(new PageAsyncTask(async () =>
            {
                AddWildFire service = new AddWildFire();
                await service.SaveWildfiresAsync();

                // Optional UI Update
                // lblStatus.Text = "Wildfire data updated successfully.";
            }));
        }

        public async Task CrossMatchWildfiresAndSubscribers()
        {
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

            try
            {
                var wildfires = new List<Wildfire>();
                var subscribers = new List<Subscriber>();

                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();

                    // =========================
                    // LOAD WILDFIRES
                    // =========================
                    //string wildfireSql = @"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained FROM pgz_wildfire_alerts";
                    string wildfireSql = @"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained, wind_speed, wind_direction FROM wildfire_alerts";

                    using (var cmd = new MySqlCommand(wildfireSql, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            wildfires.Add(new Wildfire
                            {
                                FireName = reader["fire_name"].ToString(),
                                DiscoveryTime = Convert.ToDateTime(reader["discovery_time"]),
                                Status = reader["status"].ToString(),
                                Zipcode = reader["zipcode"].ToString(),
                                Latitude = Convert.ToDouble(reader["latitude"]),
                                Longitude = Convert.ToDouble(reader["longitude"]),
                                AreaAcresBurned = reader["area_acres_burned"]?.ToString() ?? "0",
                                PercentContained = reader["percent_contained"]?.ToString() ?? "N/A",
                                WindSpeed = Convert.ToDouble(reader["wind_speed"]),
                                WindDirection = reader["wind_direction"].ToString(),
                            });
                        }
                    }

                    // =========================
                    // LOAD SUBSCRIBERS
                    // =========================
                    //string userSql = @"SELECT email_address, zipcode, latitude, longitude FROM pgz_users_subscribe WHERE confirm_email = 1";
                    string userSql = @"SELECT email_address, home_address, zipcode, latitude, longitude FROM users_subscribe WHERE confirm_email = 1";

                    using (var cmd = new MySqlCommand(userSql, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            subscribers.Add(new Subscriber
                            {
                                Email = reader["email_address"].ToString(),
                                Zipcode = reader["zipcode"].ToString(),
                                Latitude = Convert.ToDouble(reader["latitude"]),
                                Longitude = Convert.ToDouble(reader["longitude"]),
                                HomeAddress = reader["home_address"].ToString()
                            });
                        }
                    }

                    // =========================
                    // MATCH & INSERT
                    // =========================
                    foreach (var w in wildfires)
                    {
                        foreach (var u in subscribers)
                        {
                            // ZIP must match & valid coordinates
                            if (w.Zipcode != u.Zipcode ||
                                w.Latitude == 0 || w.Longitude == 0 ||
                                u.Latitude == 0 || u.Longitude == 0)
                                continue;

                            double distanceMiles = GetDistanceMiles(
                                w.Latitude, w.Longitude,
                                u.Latitude, u.Longitude
                            );

                            string homeLocation = GetHomeLocationDirection(
                                w.Latitude, w.Longitude,
                                u.Latitude, u.Longitude
                            );

                            string windExposure = GetWindExposure(
                                w.Latitude, w.Longitude,
                                u.Latitude, u.Longitude,
                                w.WindDegree   // example: 270
                            );


                            double areaAcresBurned = 0;
                            double percentContained = 0;

                            // --- Area Acres Burned ---
                            if (!string.IsNullOrWhiteSpace(w.AreaAcresBurned) &&
                                !w.AreaAcresBurned.Equals("Not Available", StringComparison.OrdinalIgnoreCase))
                            {
                                double.TryParse(
                                    w.AreaAcresBurned,
                                    NumberStyles.Any,
                                    CultureInfo.InvariantCulture,
                                    out areaAcresBurned
                                );
                            }

                            // --- Percent Contained ---
                            if (!string.IsNullOrWhiteSpace(w.PercentContained) &&
                                !w.PercentContained.Equals("Not Available", StringComparison.OrdinalIgnoreCase))
                            {
                                string pct = w.PercentContained.Replace("%", "").Trim();

                                double.TryParse(
                                    pct,
                                    NumberStyles.Any,
                                    CultureInfo.InvariantCulture,
                                    out percentContained
                                );
                            }


                            int riskScore = 0;

                            // Distance
                            if (distanceMiles <= 1) riskScore += 4;
                            else if (distanceMiles <= 3) riskScore += 3;
                            else if (distanceMiles <= 5) riskScore += 2;
                            else if (distanceMiles <= 10) riskScore += 1;

                            // Wind exposure
                            if (windExposure == "DOWNWIND") riskScore += 3;
                            else if (windExposure == "CROSSWIND") riskScore += 1;

                            // Wind speed
                            if (w.WindSpeed >= 25) riskScore += 3;
                            else if (w.WindSpeed >= 15) riskScore += 2;
                            else if (w.WindSpeed >= 8) riskScore += 1;

                            // Fire size
                            if (areaAcresBurned >= 5000) riskScore += 3;
                            else if (areaAcresBurned >= 1000) riskScore += 2;
                            else if (areaAcresBurned >= 100) riskScore += 1;

                            // Containment REDUCES risk
                            if (percentContained >= 100) riskScore -= 3;
                            else if (percentContained >= 70) riskScore -= 2;
                            else if (percentContained >= 40) riskScore -= 1;

                            // Clamp
                            if (riskScore < 0) riskScore = 0;

                            // Final Risk Level
                            string riskLevel;
                            if (riskScore >= 10)
                                riskLevel = "EXTREME";
                            else if (riskScore >= 7)
                                riskLevel = "HIGH";
                            else if (riskScore >= 4)
                                riskLevel = "MEDIUM";
                            else
                                riskLevel = "LOW";

                            // Safety override
                            if (percentContained == 100)
                                riskLevel = "LOW";



                            // -------- DUPLICATE CHECK --------
                            //string existsSql = @"SELECT COUNT(*) FROM pgz_wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime AND area_acres_burned = @area_acres_burned";

                            string existsSql = @"SELECT COUNT(*) FROM wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime AND area_acres_burned = @area_acres_burned";

                            using (var checkCmd = new MySqlCommand(existsSql, conn))
                            {
                                checkCmd.Parameters.AddWithValue("@FireName", w.FireName);
                                checkCmd.Parameters.AddWithValue("@Email", u.Email);
                                checkCmd.Parameters.AddWithValue("@Zipcode", w.Zipcode);
                                checkCmd.Parameters.AddWithValue("@DiscoveryTime", w.DiscoveryTime);
                                checkCmd.Parameters.AddWithValue("@area_acres_burned", w.AreaAcresBurned);

                                long exists = Convert.ToInt64(await checkCmd.ExecuteScalarAsync());
                                if (exists > 0)
                                    continue;
                            }


                            if (distanceMiles <= 10)
                            {
                                // -------- INSERT --------
                                //string insertSql = @"INSERT INTO pgz_wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, distance_miles, date_checked, sent, area_acres_burned, percent_contained) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @Distance, @Checked, @Sent, @AreaAcres, @PercentContained)";

                                string insertSql = @"INSERT INTO wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, home_address, distance_miles, date_checked, sent, app, area_acres_burned, percent_contained, wind_speed, wind_direction, wind_exposure, home_location, risk_level) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @HomeAddress, @Distance, @Checked, @Sent, @App, @AreaAcres, @PercentContained,  @WindSpeed, @WindDirection, @WindExposure, @HomeLocation, @RiskLevel)";

                                using (var insertCmd = new MySqlCommand(insertSql, conn))
                                {
                                    insertCmd.Parameters.AddWithValue("@FireName", w.FireName);
                                    insertCmd.Parameters.AddWithValue("@DiscoveryTime", w.DiscoveryTime);
                                    insertCmd.Parameters.AddWithValue("@Status", w.Status);
                                    insertCmd.Parameters.AddWithValue("@Zipcode", w.Zipcode);
                                    insertCmd.Parameters.AddWithValue("@Email", u.Email);
                                    insertCmd.Parameters.AddWithValue("@HomeAddress", u.HomeAddress);
                                    insertCmd.Parameters.AddWithValue("@Distance", distanceMiles);

                                    TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                                    DateTime westCoastTime = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);

                                    insertCmd.Parameters.AddWithValue("@Checked", westCoastTime);

                                    //insertCmd.Parameters.AddWithValue("@Checked", DateTime.UtcNow);
                                    insertCmd.Parameters.AddWithValue("@Sent", 0);
                                    insertCmd.Parameters.AddWithValue("@App", 0);
                                    insertCmd.Parameters.AddWithValue("@AreaAcres", w.AreaAcresBurned);
                                    insertCmd.Parameters.AddWithValue("@PercentContained", w.PercentContained);
                                    insertCmd.Parameters.AddWithValue("@WindSpeed", w.WindSpeed);
                                    insertCmd.Parameters.AddWithValue("@WindDirection", w.WindDirection);
                                    insertCmd.Parameters.AddWithValue("@WindExposure", windExposure);
                                    insertCmd.Parameters.AddWithValue("@HomeLocation", homeLocation);
                                    insertCmd.Parameters.AddWithValue("@RiskLevel", riskLevel);


                                    await insertCmd.ExecuteNonQueryAsync();
                                }
                            }
                        }
                    }
                    await conn.CloseAsync();
                }
            }
            catch (Exception ex)
            {
                // ✅ NEVER Response.Write in async services
                //System.Diagnostics.Debug.WriteLine("CrossMatch Error: " + ex);
                //throw;
                string logPath = Server.MapPath("~/App_Data/error_log.txt");
                string errorText = DateTime.Now.ToString("u") + " ERROR: " + ex.ToString() + "\n";
                System.IO.File.AppendAllText(logPath, errorText);
            }
        }

        public async Task CrossMatchWildfiresAndSubscribersUsingLAandLongAreaBurnedNotAvailable()
        {
            try
            {
                // Helper parse functions
                double ParseDouble(object value) => (value == DBNull.Value || value == null) ? 0.0 : (double.TryParse(value.ToString(), out double r) ? r : 0.0);
                DateTime ParseDate(object value) => (value == DBNull.Value || value == null) ? DateTime.MinValue : (DateTime.TryParse(value.ToString(), out DateTime r) ? r : DateTime.MinValue);

                var wildfires = new List<Wildfire>();
                var subscribers = new List<Subscriber>();

                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();

                    // 1. LOAD WILDFIRES (Added wind data to query)
                    string wildfireSql = @"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained, wind_speed, wind_direction FROM wildfire_alerts";
                    using (var cmd = new MySqlCommand(wildfireSql, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            wildfires.Add(new Wildfire
                            {
                                FireName = reader["fire_name"].ToString(),
                                DiscoveryTime = ParseDate(reader["discovery_time"]),
                                Status = reader["status"].ToString(),
                                Zipcode = reader["zipcode"].ToString(),
                                Latitude = ParseDouble(reader["latitude"]),
                                Longitude = ParseDouble(reader["longitude"]),
                                AreaAcresBurned = reader["area_acres_burned"]?.ToString() ?? "0",
                                PercentContained = reader["percent_contained"]?.ToString() ?? "0%",
                                WindSpeed = ParseDouble(reader["wind_speed"]),
                                WindDirection = reader["wind_direction"]?.ToString() ?? "N/A"
                            });
                        }
                    }

                    // 2. LOAD SUBSCRIBERS (Added home_address)
                    string userSql = @"SELECT email_address, home_address, zipcode, latitude, longitude FROM users_subscribe WHERE confirm_email = 1";
                    using (var cmd = new MySqlCommand(userSql, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            subscribers.Add(new Subscriber
                            {
                                Email = reader["email_address"].ToString(),
                                HomeAddress = reader["home_address"]?.ToString() ?? "Unknown",
                                Zipcode = reader["zipcode"].ToString(),
                                Latitude = ParseDouble(reader["latitude"]),
                                Longitude = ParseDouble(reader["longitude"])
                            });
                        }
                    }

                    // 3. MATCH & INSERT (Using Top 3 Logic + Scoring Logic)
                    foreach (var u in subscribers)
                    {
                        var closestWildfires = wildfires
                            .Where(w => w.Latitude != 0 && u.Latitude != 0)
                            .Select(w => new { Wf = w, Distance = GetDistanceMiles(w.Latitude, w.Longitude, u.Latitude, u.Longitude) })
                            .OrderBy(x => x.Distance)
                            .Take(3)
                            .ToList();

                        foreach (var item in closestWildfires)
                        {
                            var w = item.Wf;
                            double dist = item.Distance;

                            // Skip if too far (e.g., > 30 miles)
                            if (dist > 30) continue;

                            // CALCULATE DATA POINTS (Same as your other method)
                            string homeLocation = GetHomeLocationDirection(w.Latitude, w.Longitude, u.Latitude, u.Longitude);
                            string windExposure = GetWindExposure(w.Latitude, w.Longitude, u.Latitude, u.Longitude, w.WindDegree); // Assumes WindDegree property exists

                            // PREPARE FOR RISK SCORING
                            double acres = double.TryParse(w.AreaAcresBurned, out double a) ? a : 0;
                            double percent = double.TryParse(w.PercentContained.Replace("%", ""), out double p) ? p : 0;

                            // SCORING LOGIC (Identical to your original request)
                            int riskScore = 0;
                            if (dist <= 1) riskScore += 4;
                            else if (dist <= 3) riskScore += 3;
                            else if (dist <= 5) riskScore += 2;
                            else if (dist <= 10) riskScore += 1;

                            if (windExposure == "DOWNWIND") riskScore += 3;
                            else if (windExposure == "CROSSWIND") riskScore += 1;

                            if (w.WindSpeed >= 25) riskScore += 3;
                            else if (w.WindSpeed >= 15) riskScore += 2;
                            else if (w.WindSpeed >= 8) riskScore += 1;

                            if (acres >= 5000) riskScore += 3;
                            else if (acres >= 1000) riskScore += 2;
                            else if (acres >= 100) riskScore += 1;

                            if (percent >= 100) riskScore -= 3;
                            else if (percent >= 70) riskScore -= 2;
                            else if (percent >= 40) riskScore -= 1;

                            string riskLevel = (riskScore >= 10) ? "EXTREME" : (riskScore >= 7) ? "HIGH" : (riskScore >= 4) ? "MEDIUM" : "LOW";
                            if (percent >= 100) riskLevel = "LOW"; // Safety override

                            // DUPLICATE CHECK
                            string checkSql = @"SELECT COUNT(*) FROM wildfire_user_distance WHERE fire_name=@f AND email_address=@e AND discovery_time=@d";
                            using (var chkCmd = new MySqlCommand(checkSql, conn))
                            {
                                chkCmd.Parameters.AddWithValue("@f", w.FireName);
                                chkCmd.Parameters.AddWithValue("@e", u.Email);
                                chkCmd.Parameters.AddWithValue("@d", w.DiscoveryTime);
                                if (Convert.ToInt64(await chkCmd.ExecuteScalarAsync()) > 0) continue;
                            }


                            if (dist <= 10)
                            {
                                // INSERT WITH COMPLETE DATA
                                string insertSql = @"INSERT INTO wildfire_user_distance 
                        (fire_name, discovery_time, status, zipcode, email_address, home_address, distance_miles, date_checked, sent app, area_acres_burned, percent_contained, wind_speed, wind_direction, wind_exposure, home_location, risk_level) 
                        VALUES (@f, @d, @s, @z, @e, @ha, @dist, @now, 0, 0, @area, @perc, @ws, @wd, @we, @hl, @rl)";

                                using (var insCmd = new MySqlCommand(insertSql, conn))
                                {
                                    insCmd.Parameters.AddWithValue("@f", w.FireName);
                                    insCmd.Parameters.AddWithValue("@d", w.DiscoveryTime);
                                    insCmd.Parameters.AddWithValue("@s", w.Status);
                                    insCmd.Parameters.AddWithValue("@z", w.Zipcode);
                                    insCmd.Parameters.AddWithValue("@e", u.Email);
                                    insCmd.Parameters.AddWithValue("@ha", u.HomeAddress);
                                    insCmd.Parameters.AddWithValue("@dist", dist);
                                    insCmd.Parameters.AddWithValue("@now", DateTime.UtcNow);
                                    insCmd.Parameters.AddWithValue("@area", w.AreaAcresBurned);
                                    insCmd.Parameters.AddWithValue("@perc", w.PercentContained);
                                    insCmd.Parameters.AddWithValue("@ws", w.WindSpeed);
                                    insCmd.Parameters.AddWithValue("@wd", w.WindDirection);
                                    insCmd.Parameters.AddWithValue("@we", windExposure);
                                    insCmd.Parameters.AddWithValue("@hl", homeLocation);
                                    insCmd.Parameters.AddWithValue("@rl", riskLevel);

                                    await insCmd.ExecuteNonQueryAsync();
                                }
                            }                 
                        }
                    }
                    await conn.CloseAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("CrossMatch Error: " + ex.Message);
                string logPath = Server.MapPath("~/App_Data/error_log.txt");
                string errorText = DateTime.Now.ToString("u") + " ERROR: " + ex.ToString() + "\n";
                System.IO.File.AppendAllText(logPath, errorText);
            }
        }

        /*
        public async Task ORI_CrossMatchWildfiresAndSubscribersUsingLAandLongAreaBurnedNotAvailable()
        {
            try
            {
                // Helper parse functions to avoid "Input string was not in a correct format"
                double ParseDouble(object value)
                {
                    if (value == DBNull.Value) return 0.0;
                    double result;
                    return double.TryParse(value.ToString(), out result) ? result : 0.0;
                }

                DateTime ParseDate(object value)
                {
                    if (value == DBNull.Value) return DateTime.MinValue;
                    DateTime result;
                    return DateTime.TryParse(value.ToString(), out result) ? result : DateTime.MinValue;
                }

                // Wildfires: include acres burned + percent contained
                var wildfires = new List<(string FireName, DateTime DiscoveryTime, string Status, string Zipcode,
                                          double Latitude, double Longitude, string AreaAcresBurned, string PercentContained, double WindSpeed, string WindDirection)>();

                // Subscribers
                var subscribers = new List<(string Email, string HomeAddress, string Zipcode, double Latitude, double Longitude)>();

                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();

                    // Load wildfires
                    //string wildfireQuery = @"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained FROM pgz_wildfire_alerts";
                    string wildfireQuery = @"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained, wind_speed, wind_direction FROM wildfire_alerts";
                    using (var cmd = new MySqlCommand(wildfireQuery, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            wildfires.Add((
                                reader["fire_name"].ToString(),
                                ParseDate(reader["discovery_time"]),
                                reader["status"].ToString(),
                                reader["zipcode"].ToString(),
                                ParseDouble(reader["latitude"]),
                                ParseDouble(reader["longitude"]),
                                reader["area_acres_burned"]?.ToString() ?? "Not Available",
                                reader["percent_contained"]?.ToString() ?? "Not Available",
                                ParseDouble(reader["wind_speed"]),
                                reader["wind_direction"].ToString()
                            ));
                        }
                    }

                    // Load subscribers
                    //string userQuery = @"SELECT email_address, zipcode, latitude, longitude FROM pgz_users_subscribe WHERE confirm_email = 1";
                    string userQuery = @"SELECT email_address, home_address, zipcode, latitude, longitude FROM users_subscribe WHERE confirm_email = 1";
                    using (var cmd = new MySqlCommand(userQuery, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            subscribers.Add((
                                reader["email_address"].ToString(),
                                reader["home_address"].ToString(),
                                reader["zipcode"].ToString(),
                                ParseDouble(reader["latitude"]),
                                ParseDouble(reader["longitude"])
                            ));
                        }
                    }

                    // For each subscriber, find 3 closest wildfires
                    foreach (var u in subscribers)
                    {
                        var closestWildfires = wildfires
                            .Where(w => w.Latitude != 0 && w.Longitude != 0 && u.Latitude != 0 && u.Longitude != 0)
                            .Select(w => new
                            {
                                Wildfire = w,
                                DistanceMiles = GetDistanceMiles(w.Latitude, w.Longitude, u.Latitude, u.Longitude)
                            })
                            .OrderBy(x => x.DistanceMiles)
                            .Take(3) // only 3 closest
                            .ToList();

                        foreach (var wf in closestWildfires)
                        {
                            // Duplicate check
                            //string checkSql = @"SELECT COUNT(*) FROM pgz_wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime";
                            string checkSql = @"SELECT COUNT(*) FROM wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime AND area_acres_burned = @areaAcresBurned";

                            using (var checkCmd = new MySqlCommand(checkSql, conn))
                            {
                                checkCmd.Parameters.AddWithValue("@FireName", wf.Wildfire.FireName);
                                checkCmd.Parameters.AddWithValue("@Email", u.Email);
                                checkCmd.Parameters.AddWithValue("@Zipcode", wf.Wildfire.Zipcode);
                                checkCmd.Parameters.AddWithValue("@DiscoveryTime", wf.Wildfire.DiscoveryTime);
                                checkCmd.Parameters.AddWithValue("@areaAcresBurned", wf.Wildfire.AreaAcresBurned);

                                long count = (long)await checkCmd.ExecuteScalarAsync();
                                if (count > 0) continue;
                            }

                            if (wf.DistanceMiles <= 20)
                            {
                                // Insert record
                                //string insert = @"INSERT INTO pgz_wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, distance_miles, date_checked, sent, area_acres_burned, percent_contained) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @Distance, @Checked, @Sent, @AreaAcresBurned, @PercentContained)";

                                string insert = @"INSERT INTO wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, home_address, distance_miles, date_checked, sent, area_acres_burned, percent_contained, wind_speed, wind_direction) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @HomeAddress, @Distance, @Checked, @Sent, @AreaAcresBurned, @PercentContained, @WindSpeed, @WindDirection)";

                                using (var cmd = new MySqlCommand(insert, conn))
                                {
                                    cmd.Parameters.AddWithValue("@FireName", wf.Wildfire.FireName);
                                    cmd.Parameters.AddWithValue("@DiscoveryTime", wf.Wildfire.DiscoveryTime);
                                    cmd.Parameters.AddWithValue("@Status", wf.Wildfire.Status);
                                    cmd.Parameters.AddWithValue("@Zipcode", wf.Wildfire.Zipcode);
                                    cmd.Parameters.AddWithValue("@Email", u.Email);
                                    cmd.Parameters.AddWithValue("@HomeAddress", u.HomeAddress);

                                    if (wf.DistanceMiles == 0)
                                    {
                                        cmd.Parameters.AddWithValue("@Distance", "Not Available");
                                    }
                                    else
                                    {
                                        cmd.Parameters.AddWithValue("@Distance", wf.DistanceMiles);
                                    }

                                    cmd.Parameters.AddWithValue("@Checked", DateTime.UtcNow);
                                    cmd.Parameters.AddWithValue("@Sent", 0);
                                    cmd.Parameters.AddWithValue("@AreaAcresBurned", wf.Wildfire.AreaAcresBurned);
                                    cmd.Parameters.AddWithValue("@PercentContained", wf.Wildfire.PercentContained);

                                    cmd.Parameters.AddWithValue("@WindSpeed", wf.Wildfire.WindSpeed);
                                    cmd.Parameters.AddWithValue("@WindDirection", wf.Wildfire.WindDirection);


                                    await cmd.ExecuteNonQueryAsync();
                                }
                            }
                            
                        }
                    }
                    conn.Close();
                }
            }
            catch (Exception err)
            {
                Response.Write(err.Message);
            }
        }
        */

        /*
        public async Task CrossMatchWildfiresAndSubscribersUsingLAandLong()
        {
            try
            {
                // Helper parse functions to avoid "Input string was not in a correct format"
                double ParseDouble(object value)
                {
                    if (value == DBNull.Value) return 0.0;
                    double result;
                    return double.TryParse(value.ToString(), out result) ? result : 0.0;
                }

                DateTime ParseDate(object value)
                {
                    if (value == DBNull.Value) return DateTime.MinValue;
                    DateTime result;
                    return DateTime.TryParse(value.ToString(), out result) ? result : DateTime.MinValue;
                }

                // Wildfires: include acres burned + percent contained
                var wildfires = new List<(string FireName, DateTime DiscoveryTime, string Status, string Zipcode,
                                          double Latitude, double Longitude, double AreaAcresBurned, string PercentContained)>();

                // Subscribers
                var subscribers = new List<(string Email, string Zipcode, double Latitude, double Longitude)>();

                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();

                    // Load wildfires
                    //string wildfireQuery = @"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained FROM pgz_wildfire_alerts";
                    string wildfireQuery = @"SELECT fire_name, discovery_time, status, zipcode, latitude, longitude, area_acres_burned, percent_contained FROM wildfire_alerts";
                    using (var cmd = new MySqlCommand(wildfireQuery, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            wildfires.Add((
                                reader["fire_name"].ToString(),
                                ParseDate(reader["discovery_time"]),
                                reader["status"].ToString(),
                                reader["zipcode"].ToString(),
                                ParseDouble(reader["latitude"]),
                                ParseDouble(reader["longitude"]),
                                ParseDouble(reader["area_acres_burned"]),
                                reader["percent_contained"]?.ToString() ?? "Not Available"
                            ));
                        }
                    }

                    // Load subscribers
                    //string userQuery = @"SELECT email_address, zipcode, latitude, longitude FROM pgz_users_subscribe WHERE confirm_email = 1";
                    string userQuery = @"SELECT email_address, zipcode, latitude, longitude FROM users_subscribe WHERE confirm_email = 1";
                    using (var cmd = new MySqlCommand(userQuery, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            subscribers.Add((
                                reader["email_address"].ToString(),
                                reader["zipcode"].ToString(),
                                ParseDouble(reader["latitude"]),
                                ParseDouble(reader["longitude"])
                            ));
                        }
                    }

                    // For each subscriber, find 3 closest wildfires
                    foreach (var u in subscribers)
                    {
                        var closestWildfires = wildfires
                            .Where(w => w.Latitude != 0 && w.Longitude != 0 && u.Latitude != 0 && u.Longitude != 0)
                            .Select(w => new
                            {
                                Wildfire = w,
                                DistanceMiles = GetDistanceMiles(w.Latitude, w.Longitude, u.Latitude, u.Longitude)
                            })
                            .OrderBy(x => x.DistanceMiles)
                            .Take(3) // only 3 closest
                            .ToList();

                        foreach (var wf in closestWildfires)
                        {
                            // Duplicate check
                            //string checkSql = @"SELECT COUNT(*) FROM pgz_wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime AND area_acres_burned = @area_acres_burned";

                            string checkSql = @"SELECT COUNT(*) FROM wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime AND area_acres_burned = @area_acres_burned";

                            using (var checkCmd = new MySqlCommand(checkSql, conn))
                            {
                                checkCmd.Parameters.AddWithValue("@FireName", wf.Wildfire.FireName);
                                checkCmd.Parameters.AddWithValue("@Email", u.Email);
                                checkCmd.Parameters.AddWithValue("@Zipcode", wf.Wildfire.Zipcode);
                                checkCmd.Parameters.AddWithValue("@DiscoveryTime", wf.Wildfire.DiscoveryTime);

                                long count = (long)await checkCmd.ExecuteScalarAsync();
                                if (count > 0) continue;
                            }

                            // Insert record
                            //string insert = @"INSERT INTO pgz_wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, distance_miles, date_checked, sent, area_acres_burned, percent_contained) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @Distance, @Checked, @Sent, @AreaAcresBurned, @PercentContained)";

                            string insert = @"INSERT INTO wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, distance_miles, date_checked, sent, area_acres_burned, percent_contained) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @Distance, @Checked, @Sent, @AreaAcresBurned, @PercentContained)";

                            using (var cmd = new MySqlCommand(insert, conn))
                            {
                                cmd.Parameters.AddWithValue("@FireName", wf.Wildfire.FireName);
                                cmd.Parameters.AddWithValue("@DiscoveryTime", wf.Wildfire.DiscoveryTime);
                                cmd.Parameters.AddWithValue("@Status", wf.Wildfire.Status);
                                cmd.Parameters.AddWithValue("@Zipcode", wf.Wildfire.Zipcode);
                                cmd.Parameters.AddWithValue("@Email", u.Email);

                                if (wf.DistanceMiles == 0)
                                {
                                    cmd.Parameters.AddWithValue("@Distance", "Not Available");
                                }
                                else
                                {
                                    cmd.Parameters.AddWithValue("@Distance", wf.DistanceMiles);
                                }
                               
                                cmd.Parameters.AddWithValue("@Checked", DateTime.UtcNow);
                                cmd.Parameters.AddWithValue("@Sent", 0);
                                cmd.Parameters.AddWithValue("@AreaAcresBurned", wf.Wildfire.AreaAcresBurned);
                                cmd.Parameters.AddWithValue("@PercentContained", wf.Wildfire.PercentContained);

                                await cmd.ExecuteNonQueryAsync();
                            }
                        }
                    }

                    conn.Close();
                }
            }
            catch (Exception err)
            {
                Response.Write(err.Message);
            }
        }
        */



        public class Wildfire
        {
            public string FireName { get; set; }
            public DateTime DiscoveryTime { get; set; }
            public string Status { get; set; }
            public string Zipcode { get; set; }
            public double Latitude { get; set; }
            public double Longitude { get; set; }
            public string AreaAcresBurned { get; set; }     // VARCHAR in DB
            public string PercentContained { get; set; }    // VARCHAR in DB
            public double WindSpeed { get; set; }
            public string WindDirection { get; set; }
            public double WindDegree { get; set; }
        }




        public class Subscriber
        {
            public string Email { get; set; }
            public string Zipcode { get; set; }
            public double Latitude { get; set; }
            public double Longitude { get; set; }
            public string HomeAddress { get; set; }
        }

        private string GetHomeLocationDirection(double fireLat, double fireLon,double homeLat, double homeLon)
        {
            double latDiff = homeLat - fireLat;
            double lonDiff = homeLon - fireLon;

            // Avoid noise for very close locations
            double threshold = 0.01;

            if (Math.Abs(latDiff) < threshold && Math.Abs(lonDiff) < threshold)
                return "Very Close to";

            if (latDiff >= threshold && lonDiff >= threshold)
                return "North-East of";
            if (latDiff >= threshold && lonDiff <= -threshold)
                return "North-West of";
            if (latDiff <= -threshold && lonDiff >= threshold)
                return "South-East of";
            if (latDiff <= -threshold && lonDiff <= -threshold)
                return "South-West of";

            if (latDiff >= threshold)
                return "North of";
            if (latDiff <= -threshold)
                return "South of";
            if (lonDiff >= threshold)
                return "East of";
            if (lonDiff <= -threshold)
                return "West of";

            return "Unknown";
        }


        private string GetWindExposure(double fireLat, double fireLon,double homeLat, double homeLon,double windDegree)
        {
            // Calculate bearing from FIRE → HOME
            double bearingToHome = CalculateBearing(fireLat, fireLon, homeLat, homeLon);

            // Wind blows TOWARD this direction
            double windToDirection = (windDegree + 180) % 360;

            // Angle difference
            double diff = Math.Abs(windToDirection - bearingToHome);
            diff = diff > 180 ? 360 - diff : diff;

            if (diff <= 45)
                return "DOWNWIND";     // Smoke heading toward home
            else if (diff >= 135)
                return "UPWIND";       // Smoke blowing away
            else
                return "CROSSWIND";    // Partial exposure
        }

        private double CalculateBearing(double lat1, double lon1,double lat2, double lon2)
        {
            double dLon = ToRadians(lon2 - lon1);

            lat1 = ToRadians(lat1);
            lat2 = ToRadians(lat2);

            double y = Math.Sin(dLon) * Math.Cos(lat2);
            double x = Math.Cos(lat1) * Math.Sin(lat2) -
                       Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLon);

            double bearing = ToDegrees(Math.Atan2(y, x));
            return (bearing + 360) % 360;
        }

        private double ToRadians(double deg)
        {
            return deg * Math.PI / 180.0;
        }

        private double ToDegrees(double rad)
        {
            return rad * 180.0 / Math.PI;
        }


        
        





        //No area_acres_burned and percent_contained
        /*
        public async Task CrossMatchWildfiresAndSubscribers_ORI()
        {
            try
            {
                //var wildfires = new List<Tuple<string, DateTime, string, string, double, double, string, string>>();
                var wildfires = new List<Tuple<string, DateTime, string, string, double, double>>();

                var subscribers = new List<Tuple<string, string, double, double>>();

                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();

                    // Load wildfires
                    //string wildfireQuery = "SELECT fire_name, discovery_time, status, zipcode, latitude, longitude FROM pgz_wildfire_alerts";
                    string wildfireQuery = "SELECT fire_name, discovery_time, status, zipcode, latitude, longitude FROM wildfire_alerts";
                    using (var cmd = new MySqlCommand(wildfireQuery, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            wildfires.Add(Tuple.Create(
                            reader["fire_name"].ToString(),
                            Convert.ToDateTime(reader["discovery_time"]),
                            reader["status"].ToString(),
                            reader["zipcode"].ToString(),
                            Convert.ToDouble(reader["latitude"]),
                            Convert.ToDouble(reader["longitude"])

    ));
                        }
                    }

                    // Load subscribers
                    //string userQuery = "SELECT email_address, zipcode, latitude, longitude FROM pgz_users_subscribe WHERE confirm_email = 1";
                    string userQuery = "SELECT email_address, zipcode, latitude, longitude FROM users_subscribe WHERE confirm_email = 1";
                    using (var cmd = new MySqlCommand(userQuery, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            subscribers.Add(Tuple.Create(
                            reader["email_address"].ToString(),
                            reader["zipcode"].ToString(),
                            Convert.ToDouble(reader["latitude"]),
                            Convert.ToDouble(reader["longitude"])
    ));

                        }
                    }

                    // Now compare by ZIP and compute distance
                    foreach (var w in wildfires)
                    {
                        foreach (var u in subscribers)
                        {
                            if (w.Item4 == u.Item2 && w.Item5 != 0 && w.Item6 != 0 && u.Item3 != 0 && u.Item4 != 0)
                            {
                                double distanceMiles = GetDistanceMiles(w.Item5, w.Item6, u.Item3, u.Item4);

                                // --- DUPLICATE CHECK ---
                                //string checkSql = @"SELECT COUNT(*) FROM pgz_wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime";
                                string checkSql = @"SELECT COUNT(*) FROM wildfire_user_distance WHERE fire_name = @FireName AND email_address = @Email AND zipcode = @Zipcode AND discovery_time = @DiscoveryTime";

                                using (var checkCmd = new MySqlCommand(checkSql, conn))
                                {
                                    checkCmd.Parameters.AddWithValue("@FireName", w.Item1);
                                    checkCmd.Parameters.AddWithValue("@Email", u.Item1);
                                    checkCmd.Parameters.AddWithValue("@Zipcode", w.Item4);
                                    checkCmd.Parameters.AddWithValue("@DiscoveryTime", w.Item2);

                                    long count = (long)await checkCmd.ExecuteScalarAsync();

                                    if (count > 0)
                                    {
                                        // Duplicate → skip insert
                                        continue;
                                    }
                                }

                                // --- INSERT IF NOT DUPLICATE ---
                                //string insert = @"INSERT INTO pgz_wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, distance_miles, date_checked, sent) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @Distance, @Checked, @sent)";

                                string insert = @"INSERT INTO wildfire_user_distance (fire_name, discovery_time, status, zipcode, email_address, distance_miles, date_checked, sent) VALUES (@FireName, @DiscoveryTime, @Status, @Zipcode, @Email, @Distance, @Checked, @sent)";

                                using (var cmd = new MySqlCommand(insert, conn))
                                {
                                    cmd.Parameters.AddWithValue("@FireName", w.Item1);
                                    cmd.Parameters.AddWithValue("@DiscoveryTime", w.Item2);
                                    cmd.Parameters.AddWithValue("@Status", w.Item3);
                                    cmd.Parameters.AddWithValue("@Zipcode", w.Item4);
                                    cmd.Parameters.AddWithValue("@Email", u.Item1);
                                    cmd.Parameters.AddWithValue("@Distance", distanceMiles);
                                    cmd.Parameters.AddWithValue("@Checked", DateTime.UtcNow);
                                    cmd.Parameters.AddWithValue("@sent", 0);

                                    await cmd.ExecuteNonQueryAsync();
                                }
                            }
                        }
                    }
                    await conn.CloseAsync();
                    conn.Close();
                }
            }
            catch (Exception err)
            {
                // Simple error message for testing
                Response.Write(err.Message);
            }           
        }
        */

        // Haversine formula in miles
        private double GetDistanceMiles(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 3958.8; // Earth radius in miles
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;

            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                       Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            return R * c;
        }

        /*
        protected void GridView1_RowCommand(object sender, GridViewCommandEventArgs e)
        {
            if (e.CommandName == "UseZip")
            {
                string zip = e.CommandArgument.ToString();

                // Option 1: Set ZIP input and trigger JS
                ScriptManager.RegisterStartupScript(this, GetType(), "useZipScript", string.Format("document.getElementById('zipInput').value = '{0}'; useZip();", zip), true);

                // Option 2: Server-side logic (optional)
                // You can also trigger backend logic here if needed
            }
        }
        */

        
        public void ORI_LoadWildfireGrid()
        {
            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();
                    // string query = "SELECT id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude FROM pgz_wildfire_alerts  Order By zipcode ASC LIMIT 50";
                    string query = "SELECT id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, CASE  WHEN wind_direction IS NULL OR TRIM(wind_direction) = '' THEN 'Not Available' ELSE wind_direction END AS wind_direction FROM wildfire_alerts ORDER BY discovery_time DESC LIMIT 200;";
                    using (MySqlCommand cmd = new MySqlCommand(query, conn))
                    {
                        using (MySqlDataAdapter da = new MySqlDataAdapter(cmd))
                        {
                            DataTable dt = new DataTable();
                            da.Fill(dt);
                            newwildfirelist.DataSource = dt;
                            newwildfirelist.DataBind();
                        }
                    }
                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                // Simple error message for testing
                Response.Write("DB Connection Error: " + ex.Message);
            }
        }


        public class WindInfo
        {
            public double? SpeedMph { get; set; }
            public string Direction { get; set; }
            public int? Degree { get; set; }
        }

        private int? WindDirectionToDegree(string direction)
        {
            if (string.IsNullOrEmpty(direction))
                return null;

            direction = direction.Trim().ToUpper();

            if (direction == "N") return 0;
            if (direction == "NE") return 45;
            if (direction == "E") return 90;
            if (direction == "SE") return 135;
            if (direction == "S") return 180;
            if (direction == "SW") return 225;
            if (direction == "W") return 270;
            if (direction == "NW") return 315;

            return null;
        }

        private async Task<WindInfo> GetWindFromArcGisAsync(double lat, double lon)
        {
            WindInfo result = new WindInfo
            {
                SpeedMph = null,
                Direction = "N/A",
                Degree = null
            };

            try
            {
                using (HttpClient client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "WildfireAlertApp");

                    string pointUrl = $"https://api.weather.gov/points/{lat},{lon}";
                    string pointJson = await client.GetStringAsync(pointUrl);
                    JObject pointData = JObject.Parse(pointJson);

                    string forecastUrl =
                        pointData["properties"]?["forecastHourly"]?.ToString();

                    if (string.IsNullOrEmpty(forecastUrl))
                        return result;

                    string forecastJson = await client.GetStringAsync(forecastUrl);
                    JObject forecastData = JObject.Parse(forecastJson);

                    JToken period =
                        forecastData["properties"]?["periods"]?.First;

                    if (period == null)
                        return result;

                    // Wind speed
                    string windSpeedText = period["windSpeed"]?.ToString();
                    if (!string.IsNullOrEmpty(windSpeedText))
                    {
                        string mph = windSpeedText.Split(' ')[0];
                        double speed;
                        if (double.TryParse(mph, out speed))
                            result.SpeedMph = speed;
                    }

                    // Wind direction
                    string dir = period["windDirection"]?.ToString();
                    result.Direction = dir ?? "N/A";
                    result.Degree = WindDirectionToDegree(dir);
                }
            }
            catch
            {
                // Fail silently
            }

            return result;
        }

        public async Task SaveWildfiresAsync()
        {
            try
            {
                string url = "https://services9.arcgis.com/RHVPKKiFTONKtxq3/arcgis/rest/services/USA_Wildfires_v1/FeatureServer/0/query?where=1=1&outFields=*&f=json";
                HttpClient client = new HttpClient();
                string json = await client.GetStringAsync(url);
                JObject data = JObject.Parse(json);

                foreach (var feature in data["features"])
                {
                    JObject attributes = (JObject)feature["attributes"];
                    JObject geometry = (JObject)feature["geometry"];

                    string id = attributes["OBJECTID"] != null ? attributes["OBJECTID"].ToString() : Guid.NewGuid().ToString();
                    string firetype = attributes["IncidentTypeCategory"]?.ToString() ?? "Unknown";
                    string firetypeKind = attributes["IncidentTypeKind"]?.ToString() ?? "Unknown";



                    double? dailyAcres = (double?)attributes["DailyAcres"];
                    double? discoveryAcres = (double?)attributes["DiscoveryAcres"];

                    // 1. Prioritize DailyAcres
                    // 2. Fallback to DiscoveryAcres if DailyAcres is null
                    double? areaBurned = dailyAcres.HasValue ? dailyAcres : discoveryAcres;

                    string areaAcresBurned = areaBurned.HasValue
                                           ? $"{areaBurned.Value}"
                                           : "Not Available";

                    //string areaAcresBurned = (string)attributes["DailyAcres"] ?? (string)attributes["DiscoveryAcres"] ?? "Not Available";

                    // Use explicit casting for robustness against JSON nulls
                    double? percentContained = (double?)attributes["PercentContained"];

                    string statusContained = percentContained.HasValue
                                           ? $"{percentContained.Value}%"
                                           : "Not Available";

                    string fireName = attributes["IncidentName"] != null ? attributes["IncidentName"].ToString() : "Unknown";

                    DateTime? discoveryDate = null;
                    string discovered = "Unknown";

                    if (attributes["FireDiscoveryDateTime"] != null && attributes["FireDiscoveryDateTime"].Type != JTokenType.Null)
                    {
                        long epochMs = attributes["FireDiscoveryDateTime"].Value<long>();

                        // 1. Get the time in UTC (Universal)
                        DateTimeOffset utcTime = DateTimeOffset.FromUnixTimeMilliseconds(epochMs);

                        // 2. Explicitly define the Time Zone (Pacific Time)
                        // Use "Pacific Standard Time" for Windows servers or "America/Los_Angeles" for Linux
                        TimeZoneInfo targetZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");

                        // 3. Convert UTC to that specific Zone
                        discoveryDate = TimeZoneInfo.ConvertTimeFromUtc(utcTime.UtcDateTime, targetZone);

                        discovered = discoveryDate.Value.ToString("MM/dd/yyyy h:mm tt");
                    }

                    // ✅ FIXED DATE HANDLING
                    long discoveryEpoch = 0;
                    if (attributes["FireDiscoveryDateTime"] != null)
                    {
                        string epochStr = attributes["FireDiscoveryDateTime"].ToString();

                        double epochDouble;
                        if (double.TryParse(epochStr, out epochDouble))
                        {
                            discoveryEpoch = Convert.ToInt64(epochDouble);
                        }
                    }

                    DateTime discoveryTime = DateTime.MinValue;

                    if (discoveryEpoch > 0)
                    {
                        try
                        {
                            discoveryTime = DateTimeOffset.FromUnixTimeMilliseconds(discoveryEpoch).UtcDateTime;
                        }
                        catch
                        {
                            discoveryTime = DateTimeOffset.FromUnixTimeSeconds(discoveryEpoch).UtcDateTime;
                        }
                    }

                    string status = "There was a past wildfire";
                    if (discoveryTime != DateTime.MinValue)
                    {

                        //New wildfire 3 within hours
                        double hoursAgo = (DateTime.UtcNow - discoveryTime).TotalHours;
                        if (hoursAgo <= 3)
                        {
                            status = "NEW wildfire(s) detected";

                            double x = 0;
                            double y = 0;
                            if (geometry != null)
                            {
                                if (geometry["x"] != null)
                                    x = double.Parse(geometry["x"].ToString());
                                if (geometry["y"] != null)
                                    y = double.Parse(geometry["y"].ToString());
                            }

                            string wildfirename = firetype + " - " + fireName;
                            if (firetype.Contains("WF"))
                                wildfirename = "A wildfire (WF - " + fireName + ") ";
                            else if (firetype.Contains("RX"))
                                wildfirename = "Prescribed Fire (RX - " + fireName + ") ";
                            else
                                wildfirename = firetype + " - " + fireName;

                            string zipcode = "UNKNOWN";
                            if (x != 0 && y != 0)
                                zipcode = await GetZipFromCoordinates(x, y);


                            // ---------- Wind ----------
                            WindInfo wind = await GetWindFromArcGisAsync(y, x);
                            // ---------- SAVE ----------
                            await SaveOrUpdateWildfire(id, wildfirename, areaAcresBurned, statusContained, discoveryDate, status, zipcode, y, x, wind.SpeedMph, wind.Direction, wind.Degree);
                      
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                string logPath = Server.MapPath("~/App_Data/wildfire_log.txt");
                string errorText = DateTime.UtcNow.ToString("u") + " ERROR: " + ex.ToString() + "\n";
                System.IO.File.AppendAllText(logPath, errorText);
            }
        }

        private async Task SaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {
            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                // We use fire_name as the trigger for the update
                string sql = @"
            INSERT INTO wildfire_alerts 
                (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree) 
            VALUES 
                (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @wind_speed, @wind_direction, @wind_degree)
            ON DUPLICATE KEY UPDATE 
                area_acres_burned = VALUES(area_acres_burned),
                percent_contained = VALUES(percent_contained),
                status = VALUES(status),
                wind_speed = VALUES(wind_speed),
                wind_direction = VALUES(wind_direction),
                wind_degree = VALUES(wind_degree),
                id = VALUES(id);"; // Update the ID too if it changed

                using (var cmd = new MySqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@fireName", fireName);
                    cmd.Parameters.AddWithValue("@areaAcresBurned", area_acres_burned ?? "0");
                    cmd.Parameters.AddWithValue("@percentContained", percent_contained ?? "0");
                    cmd.Parameters.AddWithValue("@discoveryTime", discoveryTime);
                    cmd.Parameters.AddWithValue("@status", status);
                    cmd.Parameters.AddWithValue("@zipcode", zipcode);
                    cmd.Parameters.AddWithValue("@latitude", latitude);
                    cmd.Parameters.AddWithValue("@longitude", longitude);

                    //cmd.Parameters.AddWithValue("@wind_speed", windSpeedMph ?? (object)DBNull.Value);
                    //cmd.Parameters.AddWithValue("@wind_direction", windDirection ?? (object)DBNull.Value);
                    //cmd.Parameters.AddWithValue("@wind_degree", windDegree ?? (object)DBNull.Value);

                    cmd.Parameters.AddWithValue("@wind_speed", windSpeedMph);
                    cmd.Parameters.AddWithValue("@wind_direction", windDirection);
                    cmd.Parameters.AddWithValue("@wind_degree", windDegree);

                    await cmd.ExecuteNonQueryAsync();
                }
                await conn.CloseAsync();
            }
        }

        private async Task<string> GetZipFromCoordinates(double x, double y)
        {
            try
            {
                string geocodeUrl = "https://geocode.arcgis.com/arcgis/rest/services/World/GeocodeServer/reverseGeocode?location="
                    + x.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
                    + y.ToString(System.Globalization.CultureInfo.InvariantCulture) + "&f=json";

                HttpClient client = new HttpClient();
                string response = await client.GetStringAsync(geocodeUrl);
                JObject result = JObject.Parse(response);

                if (result["address"] != null)
                {
                    string zip = "UNKNOWN";
                    if (result["address"] != null && result["address"]["Postal"] != null)
                    {
                        zip = result["address"]["Postal"].ToString();
                    }

                    string state = "UNKNOWN";
                    if (result["address"] != null && result["address"]["RegionAbbr"] != null)
                    {
                        state = result["address"]["RegionAbbr"].ToString();
                    }

                    return state + " " + zip;
                    //return zip;
                }
                else
                {
                    return "UNKNOWN";
                }
            }
            catch
            {
                return "UNKNOWN";
            }
        }

        /*
        private async Task<string> GetZipFromCoordinatesOnlyZip(double x, double y)
        {
            try
            {
                string geocodeUrl = "https://geocode.arcgis.com/arcgis/rest/services/World/GeocodeServer/reverseGeocode?location="
                    + x.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
                    + y.ToString(System.Globalization.CultureInfo.InvariantCulture) + "&f=json";

                HttpClient client = new HttpClient();
                string response = await client.GetStringAsync(geocodeUrl);
                JObject result = JObject.Parse(response);

                if (result["address"] != null && result["address"]["Postal"] != null)
                    return result["address"]["Postal"].ToString();
                else
                    return "UNKNOWN";
            }
            catch
            {
                return "UNKNOWN";
            }
        }
        */

        /*
        private async void wildfire_user_distance()
        {
            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    //string deleteQuery = "DELETE FROM pgz_wildfire_user_distance";
                    string deleteQuery = "DELETE FROM wildfire_user_distance";
                    using (var deleteCmd = new MySqlCommand(deleteQuery, conn))
                    {
                        await deleteCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Reset AUTO_INCREMENT back to 1
                    //string resetQuery = "ALTER TABLE pgz_wildfire_user_distance AUTO_INCREMENT = 1";
                    string resetQuery = "ALTER TABLE wildfire_user_distance AUTO_INCREMENT = 1";
                    using (var resetCmd = new MySqlCommand(resetQuery, conn))
                    {
                        await resetCmd.ExecuteNonQueryAsync();
                    }

                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                // Simple error message for testing
                Response.Write("DB Connection Error: " + ex.Message);
            }
        }
        */

        public async void ResetWildfireGrid()
        {
            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();
                    //string deleteQuery = "DELETE FROM pgz_wildfire_alerts";
                    string deleteQuery = "DELETE FROM wildfire_alerts";
                    using (var deleteCmd = new MySqlCommand(deleteQuery, conn))
                    {
                        await deleteCmd.ExecuteNonQueryAsync();
                    }

                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                // In Global.asax / Class library, Server.MapPath is often null.Use HttpRuntime.
                string logDir = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data");
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);

                string logPath = Path.Combine(logDir, "error_log.txt");
                string errorText = $"{DateTime.UtcNow:u} ERROR: {ex}\n";
                File.AppendAllText(logPath, errorText);
            }
        }

        public static void ResetWildfire()
        {
            try
            {
                string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();
                    //string deleteQuery = "DELETE FROM pgz_wildfire_alerts";
                    string deleteQuery = "DELETE FROM wildfire_alerts";
                    using (var deleteCmd = new MySqlCommand(deleteQuery, conn))
                    {
                        deleteCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Reset AUTO_INCREMENT back to 1
                    //string resetQuery = "ALTER TABLE pgz_wildfire_alerts AUTO_INCREMENT = 1";
                    string resetQuery = "ALTER TABLE wildfire_alerts AUTO_INCREMENT = 1";
                    using (var resetCmd = new MySqlCommand(resetQuery, conn))
                    {
                        resetCmd.ExecuteNonQueryAsync();
                    }

                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                // written to App_Data/error_log.txt (visitors see nothing)
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "error_log.txt"), DateTime.Now.ToString("u") + " ResetWildfire ERROR: " + ex + Environment.NewLine); } catch { }
            }
        }

        
        /*
        private async Task ORI_LATEST_SaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {
            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                // 1. Use ON DUPLICATE KEY UPDATE
                // This assumes 'id' is your PRIMARY KEY or a UNIQUE KEY in the table
                string sql = @"
            INSERT INTO wildfire_alerts 
                (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree) 
            VALUES 
                (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @wind_speed, @wind_direction, @wind_degree)
            ON DUPLICATE KEY UPDATE 
                area_acres_burned = IF(VALUES(area_acres_burned) != area_acres_burned, VALUES(area_acres_burned), area_acres_burned),
                percent_contained = IF(VALUES(percent_contained) != percent_contained, VALUES(percent_contained), percent_contained),
                status = IF(VALUES(status) != status, VALUES(status), status),
                wind_speed = VALUES(wind_speed),
                wind_direction = VALUES(wind_direction),
                wind_degree = VALUES(wind_degree);";

                using (var cmd = new MySqlCommand(sql, conn))
                {
                    // Add parameters (same as your original code)
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@fireName", fireName);
                    cmd.Parameters.AddWithValue("@areaAcresBurned", area_acres_burned ?? "0");
                    cmd.Parameters.AddWithValue("@percentContained", percent_contained ?? "0");
                    cmd.Parameters.AddWithValue("@discoveryTime", discoveryTime);
                    cmd.Parameters.AddWithValue("@status", status);
                    cmd.Parameters.AddWithValue("@zipcode", zipcode);
                    cmd.Parameters.AddWithValue("@latitude", latitude);
                    cmd.Parameters.AddWithValue("@longitude", longitude);
                    cmd.Parameters.AddWithValue("@wind_speed", windSpeedMph);
                    cmd.Parameters.AddWithValue("@wind_direction", windDirection);
                    cmd.Parameters.AddWithValue("@wind_degree", windDegree);

                    await cmd.ExecuteNonQueryAsync();
                }
                await conn.CloseAsync();
            }
        }
        */

        /*
        private async Task ORI_SaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {

            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                //string insert = "INSERT INTO pgz_wildfire_alerts (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree) VALUES (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @wind_speed, @wind_direction, @wind_degree)";
                string insert = "INSERT INTO wildfire_alerts (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree) VALUES (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @wind_speed, @wind_direction, @wind_degree)";
                using (var cmd = new MySqlCommand(insert, conn))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@fireName", fireName);
                    cmd.Parameters.AddWithValue("@areaAcresBurned", area_acres_burned);
                    cmd.Parameters.AddWithValue("@percentContained", percent_contained);
                    cmd.Parameters.AddWithValue("@discoveryTime", discoveryTime);
                    cmd.Parameters.AddWithValue("@status", status);
                    cmd.Parameters.AddWithValue("@zipcode", zipcode);
                    cmd.Parameters.AddWithValue("@latitude", latitude);
                    cmd.Parameters.AddWithValue("@longitude", longitude);
                    cmd.Parameters.AddWithValue("@wind_speed", windSpeedMph);
                    cmd.Parameters.AddWithValue("@wind_direction", windDirection);                  
                    cmd.Parameters.AddWithValue("@wind_degree", windDegree);
                    await cmd.ExecuteNonQueryAsync();
                }
                await conn.CloseAsync();
            }
        }
        */

        /*
        private async Task SaveOrUpdateWildfireOri(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude)
        {

            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                //string insert = "INSERT INTO pgz_wildfire_alerts (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude) VALUES (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude)";
                string insert = "INSERT INTO wildfire_alerts (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude) VALUES (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude)";
                using (var cmd = new MySqlCommand(insert, conn))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@fireName", fireName);
                    cmd.Parameters.AddWithValue("@areaAcresBurned", area_acres_burned);
                    cmd.Parameters.AddWithValue("@percentContained", percent_contained);
                    cmd.Parameters.AddWithValue("@discoveryTime", discoveryTime);
                    cmd.Parameters.AddWithValue("@status", status);
                    cmd.Parameters.AddWithValue("@zipcode", zipcode);
                    cmd.Parameters.AddWithValue("@latitude", latitude);
                    cmd.Parameters.AddWithValue("@longitude", longitude);

                    await cmd.ExecuteNonQueryAsync();
                }
               await conn.CloseAsync();
            }
        }
        */

        
        //private async Task SaveOrUpdateWildfire(string id, string fireName, DateTime discoveryTime, string status, string zipcode)
        /*
        private async Task SaveOrUpdateWildfireOri(string id, string fireName, DateTime discoveryTime, string status, string zipcode, double latitude, double longitude)
        {
            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();


                //string deleteQuery = "DELETE FROM pgz_wildfire_alerts";
                string deleteQuery = "DELETE FROM wildfire_alerts";
                using (var deleteCmd = new MySqlCommand(deleteQuery, conn))
                {
                    await deleteCmd.ExecuteNonQueryAsync();
                }

                // string checkQuery = "SELECT COUNT(*) FROM pgz_wildfire_alerts";
                string checkQuery = "SELECT COUNT(*) FROM wildfire_alerts";
                using (var checkCmd = new MySqlCommand(checkQuery, conn))
                {
                    //checkCmd.Parameters.AddWithValue("@id", id);
                    long count = (long)await checkCmd.ExecuteScalarAsync();

                    if (count == 0)
                    {
                        //string insert = "INSERT INTO pgz_wildfire_alerts (id, fire_name, discovery_time, status, zipcode, latitude, longitude) VALUES (@id, @fireName, @discoveryTime, @status, @zipcode, @latitude, @longitude)";
                        string insert = "INSERT INTO wildfire_alerts (id, fire_name, discovery_time, status, zipcode, latitude, longitude) VALUES (@id, @fireName, @discoveryTime, @status, @zipcode, @latitude, @longitude)";
                        using (var cmd = new MySqlCommand(insert, conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.Parameters.AddWithValue("@fireName", fireName);
                            cmd.Parameters.AddWithValue("@discoveryTime", discoveryTime);
                            cmd.Parameters.AddWithValue("@status", status);
                            cmd.Parameters.AddWithValue("@zipcode", zipcode);
                            cmd.Parameters.AddWithValue("@latitude", latitude);
                            cmd.Parameters.AddWithValue("@longitude", longitude);

                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                    else
                    {
                        //string update = "UPDATE pgz_wildfire_alerts SET status=@status, zipcode=@zipcode";
                        string update = "UPDATE wildfire_alerts SET status=@status, zipcode=@zipcode";
                        using (var cmd = new MySqlCommand(update, conn))
                        {
                            cmd.Parameters.AddWithValue("@id", id);
                            cmd.Parameters.AddWithValue("@status", status);
                            cmd.Parameters.AddWithValue("@zipcode", zipcode);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                }
                await conn.CloseAsync();
            }
        }
        */


        // Verify step (code from the email). Runs as a page async task, the supported way for async work in Web Forms
        // (an "async void" click handler can finish after the page has already been sent back).
        protected void btnSubmit_Click(object sender, EventArgs e)
        {
            RegisterAsyncTask(new PageAsyncTask(VerifyAsync));
        }

        private async Task VerifyAsync()
        {
            string code = Regex.Replace(confirmCode.Text ?? "", @"\D", "");
            ShowConfirmStep(); // stay on the code step unless it succeeds
            if (code.Length == 0)
            {
                ShowMessage("Enter the 6-digit code from the email.", System.Drawing.Color.Red, false);
                return;
            }

            // SECURITY: codes are 6 digits; limit guesses per connection
            if (!RequestGuard.Allow("verifycode:" + GetClientIpAddress(), 8, TimeSpan.FromMinutes(15)))
            {
                ShowMessage("Too many attempts. Please wait 15 minutes, or use the link in your email.", System.Drawing.Color.Red, false);
                return;
            }

            try
            {
                string email = null, homeAddress = null, zipcode = null, source = null;
                int radius = SubscriberLocation.DefaultRadius;
                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();
                    bool hasCols = SubscriberLocation.EnsureColumns(conn);

                    // 1. Find the sign-up with this code (newest first, in case an old row has the same code)
                    using (var cmd = new MySqlCommand("SELECT email_address, update_home_address, zipcode" + (hasCols ? ", alert_radius, location_source" : "") +
                                                      " FROM users_subscribe WHERE verify_email = @code ORDER BY date_subscribe DESC LIMIT 1", conn))
                    {
                        cmd.Parameters.AddWithValue("@code", code);
                        using (var r = await cmd.ExecuteReaderAsync())
                        {
                            if (await r.ReadAsync())
                            {
                                email = Convert.ToString(r["email_address"]);
                                homeAddress = r["update_home_address"] == DBNull.Value ? null : Convert.ToString(r["update_home_address"]);
                                zipcode = r["zipcode"] == DBNull.Value ? null : Convert.ToString(r["zipcode"]);
                                if (hasCols)
                                {
                                    if (r["alert_radius"] != DBNull.Value) radius = Convert.ToInt32(r["alert_radius"]);
                                    source = r["location_source"] == DBNull.Value ? null : Convert.ToString(r["location_source"]);
                                }
                            }
                        }
                    }
                    if (email == null)
                    {
                        SubscribeLog("verify: no sign-up for code " + code);
                        ShowMessage("That code doesn't match. Use the code from the latest WildFireCheck email, or click the link in it.", System.Drawing.Color.Red, false);
                        return;
                    }

                    // 2. Older sign-ups with a street address: locate it now. ZIP / current-location sign-ups already have their point.
                    double lat = 0, lon = 0;
                    if (!string.IsNullOrWhiteSpace(homeAddress))
                    {
                        GeoResult geo = await GeocodeAddress(homeAddress);
                        if (geo != null && (geo.Latitude != 0 || geo.Longitude != 0))
                        {
                            lat = geo.Latitude; lon = geo.Longitude;
                            string lastPart = ExtractLastPartAfterComma(homeAddress);
                            zipcode = !string.IsNullOrEmpty(lastPart) ? lastPart : (string.IsNullOrEmpty(zipcode) || zipcode == "UNKNOWN" ? geo.Zipcode : zipcode);
                        }
                    }

                    // 3. Confirm
                    string sql = lat != 0 || lon != 0
                        ? @"UPDATE users_subscribe SET confirm_email = 1, home_address = update_home_address, zipcode = @Zipcode,
                                latitude = @Latitude, longitude = @Longitude, date_subscribe = UTC_TIMESTAMP()
                            WHERE email_address = @Email AND verify_email = @code"
                        : @"UPDATE users_subscribe SET confirm_email = 1, home_address = update_home_address, date_subscribe = UTC_TIMESTAMP()
                            WHERE email_address = @Email AND verify_email = @code";
                    int rows;
                    using (var cmd = new MySqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@code", code);
                        cmd.Parameters.AddWithValue("@Email", email);
                        cmd.Parameters.AddWithValue("@Zipcode", zipcode ?? "UNKNOWN");
                        cmd.Parameters.AddWithValue("@Latitude", lat);
                        cmd.Parameters.AddWithValue("@Longitude", lon);
                        rows = await cmd.ExecuteNonQueryAsync();
                    }
                    SubscribeLog("verify: " + email + " confirmed (" + rows + " row)");
                    if (rows > 0) Unsubscribe.Clear(conn, email); // signed up again: emails allowed again
                    if (rows == 0)
                    {
                        ShowMessage("We couldn't confirm that code. Please try again, or use the link in the email.", System.Drawing.Color.Red, false);
                        return;
                    }
                }

                // 4. Done
                string z = SubscriberLocation.FiveDigit(zipcode);
                string where = string.Equals(source, "gps", StringComparison.OrdinalIgnoreCase) ? "your location" + (z != null ? " (ZIP " + z + ")" : "")
                             : z != null ? "ZIP " + z : "your area";
                txtEmail.Text = "";
                txtZip.Text = "";
                confirmCode.Text = "";
                ShowDoneStep();
                ShowMessage("Confirmed! Your wildfire alerts are on. We'll email " + email + " when a new fire is detected within " +
                            radius + " miles of " + where + ".", System.Drawing.Color.Green, false);
            }
            catch (Exception ex)
            {
                LogError(ex);
                SubscribeLog("verify ERROR: " + ex.Message);
                ShowMessage("Something went wrong. Please try again, or use the link in the email.", System.Drawing.Color.Red, false);
            }
        }

        // "Use a different email" on the code step
        protected void lnkChangeEmail_Click(object sender, EventArgs e)
        {
            confirmCode.Text = "";
            ShowFormStep();
            lblMessage.Text = "";
            lblMessage.Visible = false;
            upSubscribe2.Update();
        }

        // ---- which step of the subscribe box is shown (inside the UpdatePanel)
        private void ShowConfirmStep() { lbSubscribeArea.Visible = false; lbConfirmArea.Visible = true; }
        private void ShowFormStep() { lbSubscribeArea.Visible = true; lbConfirmArea.Visible = false; }
        private void ShowDoneStep() { lbSubscribeArea.Visible = true; lbConfirmArea.Visible = false; }

        /// <summary>Sign-up / verify steps, for troubleshooting (App_Data/subscribe_log.txt).</summary>
        private void SubscribeLog(string message)
        {
            try { System.IO.File.AppendAllText(Server.MapPath("~/App_Data/subscribe_log.txt"), DateTime.Now.ToString("u") + " " + message + Environment.NewLine); }
            catch { }
        }

        public static string GetClientIpAddress()
        {
            // X-Forwarded-For can be faked by anyone; only trusted when Web.config says so (RequestGuard.ClientIp)
            return RequestGuard.ClientIp(HttpContext.Current.Request);
        }

        private async Task<string> GetZipFromCoords(double lat, double lon)
        {
            try
            {
                using (HttpClient client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "WildfireCheckApp/1.0");

                    string url = $"https://nominatim.openstreetmap.org/reverse?format=json&lat={lat}&lon={lon}&addressdetails=1";
                    var response = await client.GetStringAsync(url);
                    dynamic result = JsonConvert.DeserializeObject(response);

                    if (result != null && result.address != null)
                    {
                        string stateFull = result.address.state ?? "";
                        string postCode = result.address.postcode ?? result.address.zip ?? "";

                        // Convert "California" to "CA"
                        string stateAbbr = GetStateAbbreviation(stateFull);

                        // Returns "CA 92887"
                        return $"{stateAbbr} {postCode}".Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Reverse Geocode Error: " + ex.Message);
            }
            return "";
        }

        // Helper to convert State Name to Abbreviation
        private string GetStateAbbreviation(string stateName)
        {
            if (string.IsNullOrEmpty(stateName)) return "";

            var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
        {"Alabama", "AL"}, {"Alaska", "AK"}, {"Arizona", "AZ"}, {"Arkansas", "AR"},
        {"California", "CA"}, {"Colorado", "CO"}, {"Connecticut", "CT"}, {"Delaware", "DE"},
        {"Florida", "FL"}, {"Georgia", "GA"}, {"Hawaii", "HI"}, {"Idaho", "ID"},
        {"Illinois", "IL"}, {"Indiana", "IN"}, {"Iowa", "IA"}, {"Kansas", "KS"},
        {"Kentucky", "KY"}, {"Louisiana", "LA"}, {"Maine", "ME"}, {"Maryland", "MD"},
        {"Massachusetts", "MA"}, {"Michigan", "MI"}, {"Minnesota", "MN"}, {"Mississippi", "MS"},
        {"Missouri", "MO"}, {"Montana", "MT"}, {"Nebraska", "NE"}, {"Nevada", "NV"},
        {"New Hampshire", "NH"}, {"New Jersey", "NJ"}, {"New Mexico", "NM"}, {"New York", "NY"},
        {"North Carolina", "NC"}, {"North Dakota", "ND"}, {"Ohio", "OH"}, {"Oklahoma", "OK"},
        {"Oregon", "OR"}, {"Pennsylvania", "PA"}, {"Rhode Island", "RI"}, {"South Carolina", "SC"},
        {"South Dakota", "SD"}, {"Tennessee", "TN"}, {"Texas", "TX"}, {"Utah", "UT"},
        {"Vermont", "VT"}, {"Virginia", "VA"}, {"Washington", "WA"}, {"West Virginia", "WV"},
        {"Wisconsin", "WI"}, {"Wyoming", "WY"}
    };

            return states.ContainsKey(stateName) ? states[stateName] : stateName;
        }

        /// <summary>
        /// Sign-up: email + ZIP code + alert radius (5/10/25/50 mi). No street address.
        /// Location: the exact point from "Use my current location" when given (hdnLatitude/hdnLongitude), otherwise
        /// the centre of the ZIP code (looked up here on the server). See SubscriberLocation.cs.
        /// </summary>
        protected void btnSubscribe_Click(object sender, EventArgs e)
        {
            RegisterAsyncTask(new PageAsyncTask(SubscribeAsync));
        }

        private async Task SubscribeAsync()
        {
            try
            {
                string myHost = GetClientIpAddress();
                string email = txtEmail.Text.Trim();
                string zip = (txtZip.Text ?? "").Trim();
                int radius = SubscriberLocation.NormalizeRadius(ddlRadius.SelectedValue);

                // SECURITY: stop bots / email-bombing (each sign-up sends an email and calls the geocoder)
                if (!string.IsNullOrEmpty(Request.Form["wfc_hp"]))
                {
                    ShowMessage("Check your email for the verification!", System.Drawing.Color.Green); // fake success for bots
                    return;
                }
                if (!RequestGuard.Allow("subscribe:" + myHost, 4, TimeSpan.FromHours(1)))
                {
                    ShowMessage("Too many sign-up attempts from your connection. Please try again in an hour.", System.Drawing.Color.Red);
                    return;
                }
                if (!string.IsNullOrEmpty(email) && !RequestGuard.Allow("subscribe-email:" + email.ToLowerInvariant(), 2, TimeSpan.FromMinutes(15)))
                {
                    ShowMessage("We just sent a code to this email. Please check your inbox and spam folder.", System.Drawing.Color.Red);
                    return;
                }

                if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(zip))
                {
                    ShowMessage("Please enter your email and ZIP code.", System.Drawing.Color.Red);
                    return;
                }
                if (!IsValidEmail(email))
                {
                    ShowMessage("Please enter a valid email address.", System.Drawing.Color.Red);
                    return;
                }
                if (!SubscriberLocation.IsZip(zip))
                {
                    ShowMessage("Please enter a 5-digit ZIP code.", System.Drawing.Color.Red);
                    return;
                }

                // Location: exact point from the browser (only if it's in/near that ZIP), else the ZIP's centre
                double latitude = 0, longitude = 0;
                string source = "zip";
                var zp = await SubscriberLocation.LookupZipAsync(zip);
                double gLat = 0, gLon = 0;
                bool hasGps = double.TryParse(hdnLatitude.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out gLat) &&
                              double.TryParse(hdnLongitude.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out gLon) &&
                              gLat >= -90 && gLat <= 90 && gLon >= -180 && gLon <= 180 && !(gLat == 0 && gLon == 0);
                if (hasGps && (zp == null || AlertMatcher.Miles(zp.Lat, zp.Lon, gLat, gLon) <= 25))
                {
                    latitude = gLat; longitude = gLon; source = "gps";
                }
                else if (zp != null)
                {
                    latitude = zp.Lat; longitude = zp.Lon;
                }
                else
                {
                    ShowMessage("We couldn't find ZIP code " + zip + ". Please check it and try again.", System.Drawing.Color.Red);
                    return;
                }

                string code = GenerateVerificationCode();

                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();
                    bool hasCols = SubscriberLocation.EnsureColumns(conn);

                    string checkQuery = "SELECT COUNT(*) FROM users_subscribe WHERE email_address=@Email";
                    using (var checkCmd = new MySqlCommand(checkQuery, conn))
                    {
                        checkCmd.Parameters.AddWithValue("@Email", email);
                        long exists = Convert.ToInt64(await checkCmd.ExecuteScalarAsync());

                        string sql = exists == 0
                            ? @"INSERT INTO users_subscribe (email_address, home_address, update_home_address, zipcode, latitude, longitude, date_subscribe, verify_email, ip, get_zip" +
                              (hasCols ? ", alert_radius, location_source" : "") + @")
                                VALUES (@Email, '', '', @Zipcode, @Latitude, @Longitude, @DateSubscribe, @verify_email, @ip, @getZip" + (hasCols ? ", @radius, @source" : "") + ")"
                            : @"UPDATE users_subscribe SET update_home_address = '', zipcode = @Zipcode, get_zip = @getZip, verify_email = @verify_email,
                                latitude = @Latitude, longitude = @Longitude" + (hasCols ? ", alert_radius = @radius, location_source = @source" : "") + @"
                                WHERE email_address = @Email";
                        using (var cmd = new MySqlCommand(sql, conn))
                        {
                            BindParameters(cmd, email, "", zip, latitude, longitude, code, myHost, zip);
                            cmd.Parameters.AddWithValue("@radius", radius);
                            cmd.Parameters.AddWithValue("@source", source);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                EmailVerification.SendEmailVerification(email, code);
                SubscribeLog("subscribe: " + email + " ZIP " + zip + " " + radius + " mi (" + source + "), code sent");

                txtEmail.Text = "";
                txtZip.Text = "";
                hdnLatitude.Value = "";
                hdnLongitude.Value = "";
                confirmCode.Text = "";
                ShowConfirmStep();
                ShowMessage("We emailed a 6-digit code to " + email + ". Enter it below to turn on your alerts.", System.Drawing.Color.Green, false);
            }
            catch (Exception ex)
            {
                LogError(ex);
                SubscribeLog("subscribe ERROR: " + ex.Message);
                ShowFormStep();
                ShowMessage("A server error occurred. Please try again later.", System.Drawing.Color.Red);
            }
        }

        // Helper to prevent code duplication for SQL parameters
        private void BindParameters(MySqlCommand cmd, string email, string addr, string zip, double lat, double lon, string code, string ip, string gZip)
        {
            cmd.Parameters.AddWithValue("@Email", email);
            cmd.Parameters.AddWithValue("@HomeAddress", addr);
            cmd.Parameters.AddWithValue("@UpdateHomeAddress", addr);
            cmd.Parameters.AddWithValue("@Zipcode", zip);
            cmd.Parameters.AddWithValue("@Latitude", lat);
            cmd.Parameters.AddWithValue("@Longitude", lon);
            cmd.Parameters.AddWithValue("@verify_email", code);
            cmd.Parameters.AddWithValue("@ip", ip);
            cmd.Parameters.AddWithValue("@getZip", gZip);

            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            cmd.Parameters.AddWithValue("@DateSubscribe", TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
        }

        // Centralized message display for UpdatePanel
        private void ShowMessage(string msg, System.Drawing.Color color, bool autoHide = true)
        {
            lblMessage.Visible = true; // MUST be true to show
            lblMessage.Text = HttpUtility.HtmlEncode(msg);
            lblMessage.CssClass = color == System.Drawing.Color.Green ? "form-msg is-ok" : "form-msg is-err";

            // Re-render the subscribe box (UpdatePanel, conditional updates)
            upSubscribe2.Update();

            // Short notices fade after 10 seconds; step messages ("code sent", "confirmed", errors on the code) stay
            if (autoHide)
            {
                string script = $"setTimeout(function(){{ var m = document.getElementById('{lblMessage.ClientID}'); if (m) m.style.display = 'none'; }}, 10000);";
                ScriptManager.RegisterStartupScript(this, this.GetType(), "HideLabel", script, true);
            }
        }

        private void LogError(Exception ex)
        {
            string logPath = Server.MapPath("~/App_Data/error_log.txt");
            string errorText = $"{DateTime.Now:u} ERROR: {ex}\n";
            System.IO.File.AppendAllText(logPath, errorText);
        }

        private static void SendEmailVerification(string recipient, string verificationCode)
        {
            try
            {
                string fromAddress = "info@wildfirecheck.com";
                string fromDisplayName = "WildfireCheck Support";
                string subject = "Verify Your WildfireCheck Subscription";

                // Create the verification URL (Change 'yourdomain.com' to your actual domain)
                string verifyUrl = $"https://wildfirecheck.com/Verify?email={HttpUtility.UrlEncode(recipient)}&code={verificationCode}";

                string htmlBody = $@"
        <div style='font-family: Arial, sans-serif; max-width: 500px; margin: 0 auto; border: 1px solid #ddd; padding: 20px; border-radius: 8px;'>
            <h2 style='color: #d9534f;'>One Last Step!</h2>

        <p>Thank you for signing up for wildfire alerts. Please use the following code or Click to verify your account:</p>
            <div style='background-color: #f4f4f4; padding: 15px; text-align: center; font-size: 28px; font-weight: bold; letter-spacing: 4px; border: 1px dashed #ccc;'>
                {verificationCode}
            </div>


            <p>Please click the button below to verify your email and start receiving wildfire alerts.</p>
            <div style='text-align: center; margin: 30px 0;'>
                <a href='{verifyUrl}' style='background-color: #d9534f; color: white; padding: 15px 25px; text-decoration: none; border-radius: 5px; font-weight: bold; display: inline-block;'>Verify My Email</a>
            </div>


            <p style='font-size: 12px; color: #777;'>If the button doesn't work, copy and paste this link into your browser:<br/>
            <a href='{verifyUrl}'>{verifyUrl}</a></p>
        </div>";

                using (MailMessage mail = new MailMessage())
                {
                    mail.From = new MailAddress(fromAddress, fromDisplayName);
                    mail.To.Add(recipient);
                    mail.Subject = subject;
                    mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html"));
                    mail.Priority = MailPriority.High;
                    mail.IsBodyHtml = true;

                    // SECURITY: no hard-coded SMTP password; all mail goes through SiteMailer (settings in Web.config)
                    SiteMailer.Send(mail.To[0].Address, mail.Subject, htmlBody, null, null, mail.From.DisplayName);
                }
            }
            catch (Exception ex)
            {
                string logPath = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "smtp_error.log");
                File.AppendAllText(logPath, $"{DateTime.Now}: Link Email Error: {ex.Message}{Environment.NewLine}");
            }
        }

        /*
        private static void ORI3_SendEmailVerification(string recipient, string verificationCode)
        {
            try
            {
                string fromAddress = "info@wildfirecheck.com";
                string fromDisplayName = "WildfireCheck Support";
                string subject = verificationCode + " is your verification code";

                // 1. Professional HTML Body (Better for Inbox placement)
                string htmlBody = $@"
        <div style='font-family: Arial, sans-serif; color: #333; max-width: 500px; margin: 0 auto; border: 1px solid #ddd; padding: 20px; border-radius: 8px;'>
            <h2 style='color: #d9534f; text-align: center;'>Verify Your Email</h2>
            <p>Hello,</p>
            <p>Thank you for signing up for wildfire alerts. Please use the following code to verify your account:</p>
            <div style='background-color: #f4f4f4; padding: 15px; text-align: center; font-size: 28px; font-weight: bold; letter-spacing: 4px; border: 1px dashed #ccc;'>
                {verificationCode}
            </div>
            <p style='font-size: 12px; color: #777; margin-top: 20px;'>
                If you did not request this code, please ignore this email.<br/>
                &copy; {DateTime.Now.Year} WildfireCheck.com
            </p>
        </div>";

                // 2. Plain Text Version (Essential to avoid Spam folders)
                string plainTextBody = $"Your WildfireCheck verification code is: {verificationCode}";

                using (MailMessage mail = new MailMessage())
                {
                    mail.From = new MailAddress(fromAddress, fromDisplayName);
                    mail.To.Add(recipient);
                    mail.Subject = subject;

                    // Add both views to the email
                    mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(plainTextBody, null, "text/plain"));
                    mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html"));

                    mail.Priority = MailPriority.High; // High priority for "Transactional" mail

                    using (SmtpClient smtp = new SmtpClient("mail.wildfirecheck.com", 587))
                    {
                        smtp.Credentials = new NetworkCredential("info@wildfirecheck.com", "REMOVED");
                        smtp.EnableSsl = true;
                        smtp.Timeout = 20000;
                        smtp.Send(mail);
                    }
                }
            }
            catch (Exception ex)
            {
                // SAFE LOGGING: Does not rely on HttpContext
                string logPath = Path.Combine(HttpRuntime.AppDomainAppPath, "smtp_error.log");
                File.AppendAllText(logPath, $"{DateTime.Now}: Verification Email failed for {recipient}. Error: {ex.Message}{Environment.NewLine}");
            }
        }
        */

        /*
        protected async void ORI_btnSubscribe_Click(object sender, EventArgs e)
        {
            string myHost = GetClientIpAddress();
            string email = txtEmail.Text.Trim();
            string homeAddress = txtZip.Text.Trim(); // legacy (not used)
            string zipcode = Request.Form["hdnZipcode"] ?? "";
            double latitude = 0;
            double longitude = 0;
            
                //Request.UserHostAddress;

            if (!string.IsNullOrEmpty(Request.Form["hdnLatitude"]))
                double.TryParse(Request.Form["hdnLatitude"], out latitude);

            if (!string.IsNullOrEmpty(Request.Form["hdnLongitude"]))
                double.TryParse(Request.Form["hdnLongitude"], out longitude);

            if (!string.IsNullOrEmpty(homeAddress) && !string.IsNullOrEmpty(email))
            {

                if (!IsValidHomeAddress(homeAddress))
                {
                    lblMessage.Text = "Invalid home address.";
                    lblMessage.CssClass = "form-msg is-err";
                    return;
                }

                if (!IsValidEmail(email))
                {
                    lblMessage.Text = "Invalid email address.";
                    lblMessage.CssClass = "form-msg is-err";
                    return;
                }

                // Extract last comma part (e.g. "CA 92887")
                string lastPart = ExtractLastPartAfterComma(homeAddress);

                // Geocode to confirm coordinates and fallback ZIP
                GeoResult geo = await GeocodeAddress(homeAddress);
                latitude = geo.Latitude;
                longitude = geo.Longitude;
                zipcode = !string.IsNullOrEmpty(lastPart) ? lastPart : geo.Zipcode;

                string code = GenerateVerificationCode();

                using (var conn = new MySqlConnection(connStr))
                {
                    await conn.OpenAsync();

                    //string checkQuery = "SELECT COUNT(*) FROM pgz_users_subscribe WHERE email_address=@Email";
                    string checkQuery = "SELECT COUNT(*) FROM users_subscribe WHERE email_address=@Email";
                    using (var checkCmd = new MySqlCommand(checkQuery, conn))
                    {
                        checkCmd.Parameters.AddWithValue("@Email", email);
                        long count = Convert.ToInt64(await checkCmd.ExecuteScalarAsync());

                        if (count == 0)
                        {
                            //string insert = @"INSERT INTO pgz_users_subscribe (email_address, home_address, update_home_address, zipcode, latitude, longitude, date_subscribe, verify_email) VALUES (@Email, @HomeAddress, @UpdateHomeAddress, @Zipcode, @Latitude, @Longitude, @DateSubscribe, @verify_email)";
                            string insert = @"INSERT INTO users_subscribe (email_address, home_address, update_home_address, zipcode, latitude, longitude, date_subscribe, verify_email, ip) VALUES (@Email, @HomeAddress, @UpdateHomeAddress, @Zipcode, @Latitude, @Longitude, @DateSubscribe, @verify_email, @ip)";
                            using (var cmd = new MySqlCommand(insert, conn))
                            {
                                cmd.Parameters.AddWithValue("@Email", email);
                                cmd.Parameters.AddWithValue("@HomeAddress", homeAddress);
                                cmd.Parameters.AddWithValue("@UpdateHomeAddress", homeAddress);
                                cmd.Parameters.AddWithValue("@Zipcode", zipcode);
                                cmd.Parameters.AddWithValue("@Latitude", latitude);
                                cmd.Parameters.AddWithValue("@Longitude", longitude);
                                cmd.Parameters.AddWithValue("@DateSubscribe", DateTime.UtcNow);
                                cmd.Parameters.AddWithValue("@verify_email", code);
                                cmd.Parameters.AddWithValue("@ip", myHost);
                                await cmd.ExecuteNonQueryAsync();

                                lblMessage.Text = "Thanks for joining our community! Stay tuned for the latest news, and tips. Please check your email for verification.";
                                txtEmail.Text = "";
                                txtZip.Text = "";
                                lblMessage.CssClass = "form-msg is-ok";
                                lblMessage.Visible = true;


                                string script = "setTimeout(function(){ document.getElementById('" + lblMessage.ClientID + "').style.display = 'none'; }, 10000);";
                                ClientScript.RegisterStartupScript(this.GetType(), "HideLabel", script, true);

                                lbSubscribeArea.Visible = false;
                                lbMessageTittle.Text = "Verification Code";
                                // Send a verification email
                                SendEmailVerification(email, code);
                                lbConfirmArea.Visible = true;

                                confirmCode.Text = "";
                            }
                        }
                        else
                        {
                            //string update = @"UPDATE pgz_users_subscribe SET update_home_address=@UpdateHomeAddress, zipcode=@Zipcode, latitude=@Latitude, longitude=@Longitude, date_subscribe=@DateSubscribe, verify_email= @verify_email WHERE email_address=@Email";
                            string update = @"UPDATE users_subscribe SET update_home_address=@UpdateHomeAddress, verify_email= @verify_email WHERE email_address=@Email";
                            using (var cmd = new MySqlCommand(update, conn))
                            {
                                cmd.Parameters.AddWithValue("@Email", email);
                                //cmd.Parameters.AddWithValue("@HomeAddress", homeAddress);
                                cmd.Parameters.AddWithValue("@UpdateHomeAddress", homeAddress);

                                //cmd.Parameters.AddWithValue("@Zipcode", zipcode);
                                //cmd.Parameters.AddWithValue("@Latitude", latitude);
                                //cmd.Parameters.AddWithValue("@Longitude", longitude);
                                //cmd.Parameters.AddWithValue("@DateSubscribe", DateTime.UtcNow);

                                cmd.Parameters.AddWithValue("@verify_email", code);
                                //cmd.Parameters.AddWithValue("@confirm_email", 0);
                                await cmd.ExecuteNonQueryAsync();

                                lblMessage.Text = "Your subscription is updated. Please check your email for verification.";
                                txtEmail.Text = "";
                                txtZip.Text = "";
                                lblMessage.CssClass = "form-msg is-ok";
                                lblMessage.Visible = true;

                                string script = "setTimeout(function(){ document.getElementById('" + lblMessage.ClientID + "').style.display = 'none'; }, 10000);";
                                ClientScript.RegisterStartupScript(this.GetType(), "HideLabel", script, true);

                                lbSubscribeArea.Visible = false;
                                lbMessageTittle.Text = "Verification Code";
                                // Send a verification email
                                SendEmailVerification(email, code);
                                lbConfirmArea.Visible = true;
                                confirmCode.Text = "";

                            }
                        }
                    }

                    await conn.CloseAsync();
                }
            }
            else
            {
                if (string.IsNullOrEmpty(homeAddress) && string.IsNullOrEmpty(email))
                {
                    lblMessage.Text = "Please enter Email Address and Home Address.";
                    lblMessage.CssClass = "form-msg is-err";
                    lblMessage.Visible = true;


                }
                else if (string.IsNullOrEmpty(homeAddress))
                {
                    lblMessage.Text = "Please enter Home Address.";
                    lblMessage.CssClass = "form-msg is-err";
                    lblMessage.Visible = true;

                    if (!IsValidHomeAddress(homeAddress))
                    {
                        lblMessage.Text = "Invalid home address.";
                        lblMessage.CssClass = "form-msg is-err";
                        return;
                    }

                }
                else
                {
                    lblMessage.Text = "Please enter Email Address.";
                    lblMessage.CssClass = "form-msg is-err";
                    lblMessage.Visible = true;

                    if (!IsValidEmail(email))
                    {
                        lblMessage.Text = "Invalid email address.";
                        lblMessage.CssClass = "form-msg is-err";
                        return;
                    }
                }

                string script = "setTimeout(function(){ document.getElementById('" + lblMessage.ClientID + "').style.display = 'none'; }, 10000);";

                ClientScript.RegisterStartupScript(this.GetType(), "HideLabel", script, true);
            }          
        }
        */

        /*
        private static void ORI2_SendEmailVerification(string recipient, string verificationCode)
        {
            try
            {
                string fromAddress = "info@wildfirecheck.com";
                string fromDisplayName = "WildfireCheck Support";
                string subject = verificationCode + " is your WildfireCheck verification code";

                // 1. Professional HTML Body
                string htmlBody = $@"
        <div style='font-family: Arial, sans-serif; line-height: 1.6; color: #333; max-width: 500px; margin: 0 auto; border: 1px solid #e0e0e0; padding: 30px; border-radius: 10px;'>
            <h2 style='color: #2c3e50; text-align: center;'>Verify Your Email</h2>
            <p>Thank you for subscribing to WildfireCheck. Please use the verification code below to complete your registration:</p>
            <div style='background-color: #f8f9fa; padding: 20px; text-align: center; border-radius: 5px; margin: 20px 0;'>
                <span style='font-size: 32px; font-weight: bold; letter-spacing: 5px; color: #d9534f;'>{verificationCode}</span>
            </div>
            <p style='font-size: 14px; color: #666;'>If you did not request this code, you can safely ignore this email.</p>
            <hr style='border: 0; border-top: 1px solid #eee; margin: 20px 0;' />
            <p style='font-size: 12px; color: #999; text-align: center;'>
                &copy; {DateTime.Now.Year} WildfireCheck.com | Disaster Preparedness Services
            </p>
        </div>";

                // 2. Plain Text Fallback
                string plainTextBody = $"Your WildfireCheck verification code is: {verificationCode}. Please enter this code on the website to finish your subscription.";

                using (MailMessage mail = new MailMessage())
                {
                    mail.From = new MailAddress(fromAddress, fromDisplayName);
                    mail.To.Add(recipient);
                    mail.Subject = subject;

                    // 3. Add both views (helps bypass spam filters)
                    mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(plainTextBody, null, "text/plain"));
                    mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html"));

                    // Verification codes should always be High Priority
                    mail.Priority = MailPriority.High;

                    using (SmtpClient smtp = new SmtpClient("mail.wildfirecheck.com", 587))
                    {
                        smtp.Credentials = new NetworkCredential("info@wildfirecheck.com", "REMOVED");
                        smtp.EnableSsl = true;
                        smtp.Timeout = 30000;
                        smtp.Send(mail);
                    }
                }
            }
            catch (Exception ex)
            {
                // Safe logging for background or button-click contexts
                string logPath = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "smtp_error.log");
                File.AppendAllText(logPath, $"{DateTime.Now}: Verification Email Error to {recipient}: {ex.Message}{Environment.NewLine}");
            }
        }
        */

        bool IsValidHomeAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
                return false;

            // must contain at least number + street name
            return Regex.IsMatch(address, @"\d+");
        }
        bool IsValidEmail(string email)
        {
            try
            {
                var addr = new MailAddress(email);
                return addr.Address == email;
            }
            catch
            {
                return false;
            }
        }

        private string ExtractLastPartAfterComma(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
                return string.Empty;

            int lastComma = address.LastIndexOf(',');
            if (lastComma >= 0 && lastComma < address.Length - 1)
            {
                string part = address.Substring(lastComma + 1).Trim();
                return part;
            }

            return address; // fallback if no comma
        }

        /*
        public void LoadWildfireGridUserSubScribe()
        {
            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();
                    //string query = "SELECT email_address, home_address, zipcode, latitude, longitude, date_subscribe FROM pgz_users_subscribe LIMIT 50";
                    string query = "SELECT email_address, home_address, zipcode, latitude, longitude, date_subscribe FROM users_subscribe LIMIT 50";
                    using (MySqlCommand cmd = new MySqlCommand(query, conn))
                    {
                        using (MySqlDataAdapter da = new MySqlDataAdapter(cmd))
                        {
                            DataTable dt = new DataTable();
                            da.Fill(dt);
                            gvUserSub.DataSource = dt;
                            gvUserSub.DataBind();
                        }
                    }
                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                // Simple error message for testing
                Response.Write("DB Connection Error: " + ex.Message);
            }
        }
        */

        public class GeoResult
        {
            public double Latitude { get; set; }
            public double Longitude { get; set; }
            public string Zipcode { get; set; }
        }

        private async Task<GeoResult> GeocodeAddress(string address)
        {
            try
            {
                string url = "https://nominatim.openstreetmap.org/search?format=json&q=" + Uri.EscapeDataString(address);
                using (HttpClient client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "WildfireApp/1.0"); // required by Nominatim
                    string json = await client.GetStringAsync(url);
                    JArray result = JArray.Parse(json);

                    if (result.Count > 0)
                    {
                        double lat = double.Parse(result[0]["lat"].ToString());
                        double lon = double.Parse(result[0]["lon"].ToString());
                        string zipcode = "UNKNOWN";

                        if (result[0]["address"] != null && result[0]["address"]["postcode"] != null)
                            zipcode = result[0]["address"]["postcode"].ToString();

                        return new GeoResult { Latitude = lat, Longitude = lon, Zipcode = zipcode };

                    }
                }
            }
            catch { }

            return new GeoResult { Latitude = 0, Longitude = 0, Zipcode = "UNKNOWN" };
        }




//Send email notification to subscriber - Wildfire alert
        public static void SendWildfireEmails()
        {
            //string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon_firedynamics"].ConnectionString;
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    //string selectSql = @"SELECT email_address, fire_name, discovery_time, zipcode, distance_miles, area_acres_burned, percent_contained FROM pgz_wildfire_user_distance WHERE distance_miles <= 10 AND sent = 0";
                    string selectSql = @"SELECT email_address, home_address, fire_name, discovery_time, zipcode, distance_miles, area_acres_burned, percent_contained, wind_speed, wind_direction, home_location, wind_exposure, risk_level FROM wildfire_user_distance WHERE distance_miles <= 15 AND sent = 0";

                    using (MySqlCommand cmd = new MySqlCommand(selectSql, conn))
                    using (MySqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            string email = reader["email_address"].ToString();
                            string HomeAddress = reader["home_address"].ToString();
                            string discoveryDate = reader["discovery_time"].ToString();
                            string zipcode = reader["zipcode"].ToString();
                            
                            //string distanceMiles = reader["distance_miles"].ToString();

                            double distanceMiles = 0;

                            double.TryParse(
                                reader["distance_miles"]?.ToString(),
                                NumberStyles.Any,
                                CultureInfo.InvariantCulture,
                                out distanceMiles
                            );


                            string areaAcresBurned = reader["area_acres_burned"].ToString();
                            
                            double areaAcresBurnedDanger = 0;
                            if (reader["area_acres_burned"] != DBNull.Value && reader["area_acres_burned"].ToString() != "Not Available")
                            {
                                double.TryParse(
                                    reader["area_acres_burned"].ToString(),
                                    NumberStyles.Any,
                                    CultureInfo.InvariantCulture,
                                    out areaAcresBurnedDanger
                                );
                            }
                            

                            string percentContained = reader["percent_contained"].ToString();
                            /*
                            double percentContained = 0;
                            if (reader["percent_contained"] != DBNull.Value && reader["percent_contained"].ToString() != "Not Available")
                            {
                                double.TryParse(
                                    reader["percent_contained"].ToString(),
                                    NumberStyles.Any,
                                    CultureInfo.InvariantCulture,
                                    out percentContained
                                );
                            }
                            */

                            double WindSpeed = 0;

                            double.TryParse(
                                reader["wind_speed"]?.ToString(),
                                NumberStyles.Any,
                                CultureInfo.InvariantCulture,
                                out WindSpeed
                            );

                            string WindDiretion = reader["wind_direction"].ToString();
                            string HomeLocation = reader["home_location"].ToString();
                            string WindExposure = reader["wind_exposure"].ToString();
                            string RisKLevel = reader["risk_level"].ToString();

                            //string fireName = reader["fire_name"].ToString() + " was discovered on " + discoveryDate + " near " + zipcode + ", about " + distanceMiles + " mile(s) from your location. ";
                            string fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + "</li><li>Your home " + HomeAddress + $" is about {distanceMiles:F2} mile(s) " + HomeLocation + " the fire location.</li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li><li>Wind Exposure: " + WindExposure + "</li><li>Risk Level: " + RisKLevel + "</li></ul>";
                            
                            /*
                            if (areaAcresBurnedDanger <= 100 && distanceMiles > 5)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned  + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";

                            if (areaAcresBurnedDanger <= 100 && distanceMiles < 3)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";

                            
                            //if (areaAcresBurnedDanger > 100 && areaAcresBurnedDanger <= 1000 && distanceMiles > 5)
                            //    fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location. </li><li>Percent Contained: " + percentContained + "</li><li>Danger Level: Moderate–High</ li></ul>";                        
                            

                            if (areaAcresBurnedDanger > 100 && areaAcresBurnedDanger <= 1000 && distanceMiles < 5)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";

                            if (areaAcresBurnedDanger > 100 && areaAcresBurnedDanger <= 1000 && distanceMiles < 3)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";

                            if (areaAcresBurnedDanger >= 1000 && areaAcresBurnedDanger <= 5000 && distanceMiles > 10)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";

                            if (areaAcresBurnedDanger >= 1000 && areaAcresBurnedDanger <= 5000 && distanceMiles < 10)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";

                            if (areaAcresBurnedDanger >= 1000 && areaAcresBurnedDanger <= 5000 && distanceMiles < 5)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";

                            if (areaAcresBurnedDanger >= 50000 && distanceMiles > 5)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";


                            if (areaAcresBurnedDanger >= 50000 && distanceMiles < 5)
                                fireName = $"{reader["fire_name"]} was discovered on {discoveryDate} near {zipcode}, " + "<ul><li>Area Acres Burned: " + areaAcresBurned + $"</li><li>About {distanceMiles:F2} mile(s) " + HomeLocation + " of your location - " + HomeAddress + " </li><li>Percent Contained: " + percentContained + "</li><li> Wind Speed: " + WindSpeed + "</li><li>Wind Direction: " + WindDiretion + "</li></ul>";
                            */


                            try
                            {

                                SendEmailAlert(email,fireName); // send email
                                UpdateSentFlag(email); // mark as sent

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
            //string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon_firedynamics"].ConnectionString;
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    //string selectSql = @"UPDATE pgz_wildfire_user_distance SET sent = 1 WHERE email_address = @Email AND distance_miles <= 10";
                    string selectSql = @"UPDATE wildfire_user_distance SET sent = 1 WHERE email_address = @Email AND distance_miles <= 15";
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
      
            /*
            string updateSql = "UPDATE wildfire_user_distance SET sent = 1 WHERE email_address = @Email";
            using (MySqlCommand cmd = new MySqlCommand(updateSql, connStr))
            {
                cmd.Parameters.AddWithValue("@Email", email);
                cmd.ExecuteNonQuery();
            }
            */
        }

        // Example: Generate a random numeric code
        public static string GenerateVerificationCode(int length = 6)
        {
            // SECURITY: cryptographic randomness (System.Random is predictable and repeats within the same tick)
            const string chars = "0123456789";
            var code = new char[length];
            var bytes = new byte[4];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                for (int i = 0; i < length; i++)
                {
                    uint v;
                    do { rng.GetBytes(bytes); v = BitConverter.ToUInt32(bytes, 0); } while (v >= uint.MaxValue - (uint.MaxValue % (uint)chars.Length)); // no modulo bias
                    code[i] = chars[(int)(v % (uint)chars.Length)];
                }
            }
            return new string(code);
        }

        private static void SendEmailAlert(string recipient, string firename)
        {
            try
            {
                string fromAddress = "info@wildfirecheck.com";
                string fromDisplayName = "WildfireCheck Alerts";
                string subject = "URGENT: New Wildfire Detected";

                // 1. Define the HTML Body
                string htmlBody = $@"
        <div style='font-family: Arial, sans-serif; line-height: 1.6; color: #333; max-width: 600px; margin: 0 auto; border: 1px solid #eee; padding: 20px;'>
            <h2>🔥 Wildfire Alert</h2>
            <p> {firename}</p>
            <p>This is an automated notification from <strong>WildfireCheck.com</strong>.</p>
            <p>New fire activity has been detected near your registered location. Please consider taking precautionary actions immediately.</p>
            <hr style='border: 0; border-top: 1px solid #eee; margin: 20px 0;' />
            <p style='font-size: 12px; color: #777;'>
                WildfireCheck.com | Developed By Yorba Linda Resident, CA 92887<br/>
            </p>
        </div>";

                // 2. Define the Plain Text Body (No HTML tags)
                string plainTextBody = $"Alert: {firename}. New fire activity has been detected near your registered location. Please visit WildfireCheck.com for more details.";

                using (MailMessage mail = new MailMessage())
                {
                    mail.From = new MailAddress(fromAddress, fromDisplayName);
                    mail.To.Add(recipient);
                    mail.Subject = subject;
                    mail.IsBodyHtml = true;

                    // 3. Create the Alternate Views
                    AlternateView plainView = AlternateView.CreateAlternateViewFromString(plainTextBody, null, "text/plain");
                    AlternateView htmlView = AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html");

                    mail.AlternateViews.Add(plainView);
                    mail.AlternateViews.Add(htmlView);

                    mail.Priority = MailPriority.High;

                    // SECURITY: no hard-coded SMTP password; all mail goes through SiteMailer (settings in Web.config)
                    SiteMailer.Send(mail.To[0].Address, mail.Subject, htmlBody, null, null, mail.From.DisplayName);
                }
            }
            catch (Exception ex)
            {
                // Safe logging for background tasks
                string logPath = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "smtp_error.log");
                File.AppendAllText(logPath, $"{DateTime.Now}: {ex.Message}{Environment.NewLine}");
            }
        }

        /*
        private static void ORI_SendEmail(string recipient, string firename)
        {
            try
            {
                //string fromAddress = "info@wildfirecheck.com";
                string subject = "New Wildfire Detected";
                string body = @"Alert - " + firename + " <br/> New fire activity has been detected near you. Please consider precautionary actions immediately, including pre-soaking your yard and roof. If you have fire sprinklers installed, ensure they are set up and ready for use.";

              
                using (MailMessage mail = new MailMessage())
                {
                    //mail.From = new MailAddress(fromAddress);
                    mail.From = new MailAddress("info@wildfirecheck.com", "Wildfire Alert System");
                    mail.To.Add(recipient);
                    mail.Subject = subject;
                    mail.Body = body;
                    mail.IsBodyHtml = true;

                    using (SmtpClient smtp = new SmtpClient("mail.wildfirecheck.com", 587))
                    {
                        smtp.Credentials = new NetworkCredential("info@wildfirecheck.com", "REMOVED");
                        smtp.EnableSsl = true;
                        smtp.Timeout = 30000;
                        smtp.Send(mail);
                    }
                }
            }
            catch (Exception ex)
            {
                File.AppendAllText(
                    HttpContext.Current.Server.MapPath("~/smtp_error.log"),
                    DateTime.Now + " " + ex.ToString() + Environment.NewLine);
            }   
        }
        */
        
        /*
        private static void ORI1_SendEmailVerification(string recipient, string verificationCode)
        {
            try
            {
                string fromAddress = "info@wildfirecheck.com";
                string subject = "Verification Code";
                string body = "Please use verification code " + verificationCode + " for your verification.";

                using (MailMessage mail = new MailMessage())
                {
                    mail.From = new MailAddress(fromAddress);
                    mail.To.Add(recipient);
                    mail.Subject = subject;
                    mail.Body = body;

                    using (SmtpClient smtp = new SmtpClient("mail.wildfirecheck.com", 587))
                    {
                        smtp.Credentials = new NetworkCredential("info@wildfirecheck.com", "REMOVED");
                        smtp.EnableSsl = true;
                        smtp.Timeout = 30000;
                        smtp.Send(mail);
                    }
                }
            }
            catch (Exception ex)
            {
                File.AppendAllText(
                    HttpContext.Current.Server.MapPath("~/smtp_error.log"),
                    DateTime.Now + " " + ex.ToString() + Environment.NewLine);
            }
        }
        */





        /*
        private static void ORI_SendEmailVerification(string recipient, string verificationCode)
        {
            try
            {
                string code = GenerateVerificationCode();
                string fromAddress = "info@wildfirecheck.com";
                string subject = "Verification Code";
                string body = @"Plase use verification code " + verificationCode + " for your verification.";

                using (MailMessage mail = new MailMessage())
                {
                    mail.From = new MailAddress(fromAddress);
                    mail.To.Add(recipient);
                    mail.Subject = subject;
                    mail.Body = body;
                    mail.IsBodyHtml = false;

                    using (SmtpClient smtp = new SmtpClient("wildfirecheck.com", 465))
                    {
                        smtp.Credentials = new System.Net.NetworkCredential("info@wildfirecheck.com", "REMOVED");
                        smtp.EnableSsl = true;
                        smtp.Send(mail);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error updating confirmation info: " + ex.Message);
            }    
        }
        */

        /*
        private static void UpdateConfirmEmail(string verificationCode)
        {
            //string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon_firedynamics"].ConnectionString;
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    //string updateSql = @"UPDATE pgz_users_subscribe SET confirm_email = 1, home_address = update_home_address WHERE verify_email = @VerificationCode";
                    string updateSql = @"UPDATE users_subscribe SET confirm_email = 1, home_address = update_home_address WHERE verify_email = @VerificationCode";

                    using (MySqlCommand cmd = new MySqlCommand(updateSql, conn))
                    {
                        cmd.Parameters.AddWithValue("@VerificationCode", verificationCode);
                        cmd.ExecuteNonQuery();
                    }
                }

                connStr.Clone();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error updating confirmation info: " + ex.Message);
            }
        }
        */

        /*
        public void verifyEmailCode()
        {
            //string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon_firedynamics"].ConnectionString;
            string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;
            string verificationCode = confirmCode.Text.Trim();

            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    //string selectSql = @"SELECT verify_email FROM pgz_users_subscribe WHERE ((confirm_email = 0 OR confirm_email = 1) AND verify_email = @code)";
                    string selectSql = @"SELECT verify_email FROM users_subscribe WHERE ((confirm_email = 0 OR confirm_email = 1) AND verify_email = @code)";

                    using (MySqlCommand cmd = new MySqlCommand(selectSql, conn))
                    {
                        cmd.Parameters.AddWithValue("@code", verificationCode);

                        using (MySqlDataReader reader = cmd.ExecuteReader())
                        {
                            if (!reader.HasRows)
                            {
                                // No matching code found
                                lblMessage.Text = "The verification code is not valid.";
                                txtEmail.Text = "";
                                lblMessage.CssClass = "form-msg is-err";
                                lblMessage.Visible = true;

                                lbSubscribeArea.Visible = false;
                                lbConfirmArea.Visible = true;
                                return;
                            }

                            // If has row → try to update confirmation
                            while (reader.Read())
                            {
                                try
                                {
                                    UpdateConfirmEmail(verificationCode);

                                    lblMessage.Text = "Thank you for the verification. DIY Wildfire Protection System: Complete Guide is downloaded.";
                                    txtEmail.Text = "";
                                    txtZip.Text = "";
                                    lblMessage.CssClass = "form-msg is-ok";
                                    lblMessage.Visible = true;

                                    lbMessageTittle.Text = "Subscribe for Wildfire Alerts";

                                    lbSubscribeArea.Visible = true;
                                    lbConfirmArea.Visible = false;

                                    // Auto-download PDF
                                    string pdfUrl = "/diy-wildfire-protection-system-complete-guide.html";
                                    ScriptManager.RegisterStartupScript(
                                        this,
                                        this.GetType(),
                                        "DownloadPDF",
                                        $"window.open('{pdfUrl}', '_blank');",
                                        true
                                    );

                                }
                                catch (Exception)
                                {
                                    lblMessage.Text = "The verification code is not valid.";
                                    txtEmail.Text = "";
                                    lblMessage.CssClass = "form-msg is-err";
                                    lblMessage.Visible = true;

                                    lbSubscribeArea.Visible = false;
                                    lbConfirmArea.Visible = true;
                                }
                            }
                        }
                    }
                    conn.Close();                
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error verification: " + ex.Message);
            }
        }
        */

        private string GetMaskedName(string ip)
        {
            if (string.IsNullOrEmpty(ip) || ip == "::1" || ip == "127.0.0.1")
                return "ResidentLocal";

            // This takes only the numbers from the IP address
            // Example: 172.16.254.1 becomes 172162541
            string numbersOnly = System.Text.RegularExpressions.Regex.Replace(ip, "[^0-9]", "");

            // We take the last 3 digits to keep it short and clean like "Reporter150"
            if (numbersOnly.Length >= 3)
            {
                return "Resident" + numbersOnly.Substring(numbersOnly.Length - 3);
            }

            return "Resident" + numbersOnly;
        }

        // ------------------------------------------------------------------
        // Community comments. PERF: all comments for the listed fires are loaded with ONE query
        // (PrefetchComments) instead of 3 queries per fire card.
        // ------------------------------------------------------------------
        private const int FireListLimit = 100; // newest 100 fires in the radius
        private const int FireListDays = 7;    // same look-back as the status box on the page

        private static DateTime PacificNow()
        {
            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time")); }
            catch { return DateTime.UtcNow.AddHours(-8); }
        }
        private const int ModalCommentLimit = 50;

        private class FireComment
        {
            public string Text;
            public string Ip;
            public DateTime Posted;
        }

        private Dictionary<string, List<FireComment>> _commentCache;

        private void PrefetchComments(MySqlConnection openConn, DataTable fires)
        {
            _commentCache = new Dictionary<string, List<FireComment>>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataRow r in fires.Rows)
            {
                string n = Convert.ToString(r["fire_name"]);
                if (!string.IsNullOrEmpty(n) && seen.Add(n)) names.Add(n);
            }
            foreach (var n in names) _commentCache[n] = new List<FireComment>();
            if (names.Count == 0) return;

            try
            {
                var placeholders = names.Select((n, i) => "@n" + i).ToArray();
                string sql = "SELECT fire_name, comment_text, user_ip, post_date FROM fire_comments WHERE fire_name IN (" +
                             string.Join(",", placeholders) + ") ORDER BY post_date DESC";
                using (var cmd = new MySqlCommand(sql, openConn))
                {
                    for (int i = 0; i < names.Count; i++) cmd.Parameters.AddWithValue(placeholders[i], names[i]);
                    using (var rdr = cmd.ExecuteReader())
                    {
                        while (rdr.Read())
                        {
                            string name = rdr["fire_name"].ToString();
                            List<FireComment> list;
                            if (!_commentCache.TryGetValue(name, out list)) { list = new List<FireComment>(); _commentCache[name] = list; }
                            list.Add(new FireComment
                            {
                                Text = rdr["comment_text"].ToString(),
                                Ip = rdr["user_ip"].ToString(),
                                Posted = Convert.ToDateTime(rdr["post_date"])
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogError(ex);
                _commentCache = null; // fall back to per-fire queries
            }
        }

        private List<FireComment> GetComments(string fireName)
        {
            List<FireComment> cached;
            if (_commentCache != null && fireName != null && _commentCache.TryGetValue(fireName, out cached)) return cached;

            // Fallback (cache not loaded): single query for this fire
            var list = new List<FireComment>();
            try
            {
                using (var conn = new MySqlConnection(connStr))
                using (var cmd = new MySqlCommand("SELECT comment_text, user_ip, post_date FROM fire_comments WHERE fire_name = @name ORDER BY post_date DESC", conn))
                {
                    cmd.Parameters.AddWithValue("@name", fireName ?? "");
                    conn.Open();
                    using (var rdr = cmd.ExecuteReader())
                        while (rdr.Read())
                            list.Add(new FireComment { Text = rdr["comment_text"].ToString(), Ip = rdr["user_ip"].ToString(), Posted = Convert.ToDateTime(rdr["post_date"]) });
                }
            }
            catch (Exception ex) { LogError(ex); }
            return list; // not added to _commentCache: that dictionary may be shared through the cache
        }

        public string GetAllCommentsForModal(string fireName)
        {
            var comments = GetComments(fireName);
            if (comments.Count == 0)
                return "<div class='c-empty'>No community updates yet. Be the first to share what you see.</div>";

            StringBuilder sb = new StringBuilder();
            foreach (var c in comments.Take(ModalCommentLimit))
            {
                // Comment text is user input: always HTML-encode it
                sb.Append("<div class='c-item'>");
                sb.Append("<div class='c-item-head'><span>" + HttpUtility.HtmlEncode(GetMaskedName(c.Ip)) + "</span><time>" + c.Posted.ToString("MMM dd, HH:mm") + "</time></div>");
                sb.Append("<div class='c-item-body'>" + HttpUtility.HtmlEncode(c.Text) + "</div>");
                sb.Append("</div>");
            }
            return sb.ToString();
        }

        public string GetLatestComments(string fireName)
        {
            var c = GetComments(fireName).FirstOrDefault();
            if (c == null) return "<span class='c-preview-empty'>No community updates yet</span>";
            string comment = c.Text;
            if (comment.Length > 60) comment = comment.Substring(0, 57) + "...";
            return "<div class='c-preview'><time>" + c.Posted.ToString("MMM d, h:mm tt") + "</time>" + HttpUtility.HtmlEncode(comment) + "</div>";
        }

        public string GetCommentCount(string fireName)
        {
            int count = GetComments(fireName).Count;
            if (count >= 1000) return (count / 1000.0).ToString("0.#") + "k";
            return count.ToString();
        }

        /*
        public string ORI_GetAllCommentsForModal(string fireName)
        {
            StringBuilder sb = new StringBuilder();
            using (MySqlConnection conn = new MySqlConnection(connStr))
            {
                string sql = "SELECT comment_text, user_ip, post_date FROM fire_comments WHERE fire_name = @name ORDER BY post_date DESC";
                MySqlCommand cmd = new MySqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("@name", fireName);

                try
                {
                    conn.Open();
                    using (MySqlDataReader rdr = cmd.ExecuteReader())
                    {
                        while (rdr.Read())
                        {
                            string time = Convert.ToDateTime(rdr["post_date"]).ToString("MMM dd, HH:mm");
                            sb.Append("<div style='text-align: left;margin-bottom:12px; padding:10px; background:#f9f9f9; border-radius:8px; border-left:4px solid #c0392b;'>");
                            sb.Append("<div style='font-size:11px; color:#c0392b; font-weight:bold;'>&#128100; " + rdr["user_ip"] + " <span style='color:#999; float:right;'>" + time + "</span></div>");
                            sb.Append("<div style='margin-top:5px; font-size:13px; color:#333;'>" + rdr["comment_text"] + "</div>");
                            sb.Append("</div>");
                        }
                    }
                }
                catch { return "Error loading comments."; }
                conn.Close();
            }
            return sb.Length > 0 ? sb.ToString() : "<div style='text-align:center; color:#999; margin-top:20px;'>No updates yet.</div>";
        }
        */


        protected void btnSaveComment_Click(object sender, EventArgs e)
        {
            // 1. Capture inputs
            string fireName = hdnSelectedFireName.Value;
            string userComment = txtComment.Text.Trim();
            if (userComment.Length > 500) userComment = userComment.Substring(0, 500); // MaxLength isn't enforced on multi-line TextBoxes
            string userIp = GetClientIpAddress();

            // 2. Validate input
            if (string.IsNullOrEmpty(userComment) || string.IsNullOrEmpty(fireName))
            {
                return; // Don't save empty comments
            }

            // SECURITY: at most 5 updates per 10 minutes per connection (stops comment spam floods)
            if (!RequestGuard.Allow("comment:" + userIp, 5, TimeSpan.FromMinutes(10)))
            {
                return;
            }

            // 3. Parse Latitude and Longitude safely
            double lat = 0;
            double lon = 0;
            double.TryParse(hdnLat.Value, out lat);
            double.TryParse(hdnLon.Value, out lon);

            //string connStr = "Server=YOUR_SERVER;Database=YOUR_DB;Uid=YOUR_UID;Pwd=YOUR_PWD;";

            using (MySqlConnection conn = new MySqlConnection(connStr))
            {
                conn.Open();

                // 4. PREVENT REFRESH DUPLICATES: Check if this IP just posted this exact comment
                string checkSql = @"SELECT COUNT(*) FROM fire_comments WHERE user_ip = @ip AND comment_text = @text AND post_date > NOW() - INTERVAL 30 SECOND";

                using (MySqlCommand checkCmd = new MySqlCommand(checkSql, conn))
                {
                    checkCmd.Parameters.AddWithValue("@ip", userIp);
                    checkCmd.Parameters.AddWithValue("@text", userComment);

                    int existingPosts = Convert.ToInt32(checkCmd.ExecuteScalar());
                    if (existingPosts > 0)
                    {
                        // It's a duplicate from a page refresh! Skip the insert and just reload.
                        Response.Redirect(Request.RawUrl);
                        return;
                    }
                }

                // 5. INSERT the new comment
                string insertSql = @"INSERT INTO fire_comments (fire_name, comment_text, user_ip, user_lat, user_lon, post_date) VALUES (@name, @text, @ip, @lat, @lon, NOW())";

                using (MySqlCommand cmd = new MySqlCommand(insertSql, conn))
                {
                    cmd.Parameters.AddWithValue("@name", fireName);
                    cmd.Parameters.AddWithValue("@text", userComment);
                    cmd.Parameters.AddWithValue("@ip", userIp);
                    cmd.Parameters.AddWithValue("@lat", lat);
                    cmd.Parameters.AddWithValue("@lon", lon);

                    cmd.ExecuteNonQuery();
                }
                conn.Close();
            }

            // 2. Clear the text box
            txtComment.Text = "";
            BumpCommentsVersion(); // show the new update immediately (invalidates cached fire lists)

            // Rebind the fire list (GridView ViewState is disabled for a lighter page)
            if (lat != 0 || lon != 0) LoadWildfireGrid(lat, lon);

            // 3. Close the modal and CLEAN the browser history to prevent re-submit
            string script = @"
        closeCommentModal();
        if (window.history.replaceState) {
            window.history.replaceState(null, null, window.location.href);
        }";

            ScriptManager.RegisterStartupScript(this, GetType(), "closeAndClean", script, true);
        }

        // ------------------------------------------------------------------
        // Display helpers for the fire list (Default.aspx ItemTemplate).
        // All return HTML-safe strings.
        // ------------------------------------------------------------------
        private static bool IsBlank(object v)
        {
            if (v == null || v == DBNull.Value) return true;
            string s = v.ToString().Trim();
            return s.Length == 0 || s.Equals("Not Available", StringComparison.OrdinalIgnoreCase) || s.Equals("null", StringComparison.OrdinalIgnoreCase);
        }

        public string Dash(object v)
        {
            return IsBlank(v) ? "&mdash;" : HttpUtility.HtmlEncode(v.ToString().Trim());
        }

        public string Acres(object v)
        {
            if (IsBlank(v)) return "&mdash;";
            double d;
            if (double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out d))
                return d < 10 ? d.ToString("0.#", CultureInfo.InvariantCulture) : d.ToString("N0", CultureInfo.InvariantCulture);
            return HttpUtility.HtmlEncode(v.ToString());
        }

        public string Wind(object speed, object direction)
        {
            string dir = IsBlank(direction) ? "" : HttpUtility.HtmlEncode(direction.ToString().Trim());
            double mph;
            if (!IsBlank(speed) && double.TryParse(speed.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out mph))
                return (mph.ToString("0", CultureInfo.InvariantCulture) + " mph " + dir).Trim();
            return dir.Length > 0 ? dir : "&mdash;";
        }

        public string Miles(object v)
        {
            double d;
            if (IsBlank(v) || !double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out d)) return "";
            return (d < 10 ? d.ToString("0.0", CultureInfo.InvariantCulture) : d.ToString("N0", CultureInfo.InvariantCulture)) + " mi";
        }

        /// <summary>Sort key for the Newest/Closest buttons: discovery time as yyyyMMddHHmmss (0 if unknown).</summary>
        public string SortTime(object v)
        {
            DateTime dt;
            if (v is DateTime) dt = (DateTime)v;
            else if (IsBlank(v) || !DateTime.TryParse(v.ToString(), out dt)) return "0";
            return dt.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        }

        /// <summary>Number for a data- attribute (always with a "." decimal point).</summary>
        public string RawNum(object v)
        {
            double d;
            if (IsBlank(v) || !double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out d)) return "";
            return d.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public string When(object v)
        {
            if (IsBlank(v)) return "&mdash;";
            DateTime dt;
            if (v is DateTime) dt = (DateTime)v;
            else if (!DateTime.TryParse(v.ToString(), out dt)) return HttpUtility.HtmlEncode(v.ToString());
            return dt.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture);
        }
    }
}
