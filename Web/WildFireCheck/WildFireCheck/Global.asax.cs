using System;
using System.Net;
using System.Threading;
using System.Web;
using System.Web.Routing;
using System.Web.Hosting;
using System.Configuration;
using System.Web.UI;
using Timer = System.Threading.Timer;

namespace WildFireCheck
{
    public class Global : System.Web.HttpApplication
    {
        private static Timer _wildfireTimer;
        private static Timer _matchTimer;
        private static Timer _alertTimer; // Unique name
        private static Timer _resetTimer; // Unique name

        private static int _isTaskRunning = 0;   // fire data save/reset in progress
        private static int _isMatchRunning = 0;  // subscriber cross-match in progress
        private static int _isAlertRunning = 0;  // alert email sending in progress

        // 1. Setup a static timer to prevent it from being garbage collected

        private readonly string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"]?.ConnectionString;

        //private static System.Timers.Timer wildfireTimer;
        //private static Timer _timer;
        //private static Timer _timer;
        private static readonly object _lock = new object();

        protected void Application_Start(object sender, EventArgs e)
        {
            // Register jQuery so WebForms validation can find it
            ScriptManager.ScriptResourceMapping.AddDefinition("jquery", new ScriptResourceDefinition
            {
                Path = "~/Scripts/jquery-3.6.0.min.js", // Update this to match your actual file path
                DebugPath = "~/Scripts/jquery-3.6.0.js",
                CdnPath = "https://ajax.aspnetcdn.com/ajax/jQuery/jquery-3.6.0.min.js",
                CdnDebugPath = "https://ajax.aspnetcdn.com/ajax/jQuery/jquery-3.6.0.js"
            });

            // Existing Route logic
            RoutingData(RouteTable.Routes);

            // 2. Setup Security Protocols for API calls
            // SECURITY: TLS 1.2 only, and certificates ARE validated (the old "accept any certificate" callback
            // allowed man-in-the-middle attacks on ArcGIS, geocoding and the SMTP login).
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            // Strict for everything; only a name-mismatch on our own SMTP server is tolerated (see SiteMailer.cs)
            ServicePointManager.ServerCertificateValidationCallback = SiteMailer.ValidateServerCertificate;
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 24);


            // Daily privacy clean-up (old visit stats, deleted chat text, expired sessions) – see DataRetention.cs
            DataRetention.Start();

            // Admin → Schedule: automatic verification reminders (every N days or on chosen dates) – see ReminderSchedule.cs
            ReminderSchedule.Start();

            // 3. TASK 1: Save/Update Wildfires from ArcGIS (Every 5 minutes)
            // Starts immediately (0)
            _wildfireTimer = new Timer(async (state) =>
            {
                await SafeSaveWildfires();
            }, null, TimeSpan.Zero, TimeSpan.FromMinutes(5));


            // 4. TASK 2: Cross-Match Wildfires to Subscribers (Every 5 minutes)
            // Starts 1 minute after app start to let Task 1 finish first
            _matchTimer = new Timer(async (state) =>
            {
                await RunCrossMatchBackground();
            }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));

            // 5. TASK 3: Send Email Alerts (Every 5 minutes)
            // Starts 2 minutes after app start to ensure matching is done
            _alertTimer = new Timer(SendWildfireAlerts, null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5));



            // 6. TASK 4: Reset/Delete old data (Every 7 days)
            // Starts 1 hour after app start
            //_resetTimer = new Timer(ResetWildfireAlerts, null, TimeSpan.FromHours(1), TimeSpan.FromHours(2));

            // 6. TASK 1: Reset Wildfires from ArcGIS (Every 60 minutes)
            // Starts immediately (0)
            // FIX: this used to overwrite _wildfireTimer, leaving the 5-minute timer unreferenced so it could be
            // garbage-collected and silently stop. It now has its own field. First run after 2 hours.
            _resetTimer = new Timer(async (state) =>
            {
                await ResetSafeSaveWildfires();
            }, null, TimeSpan.FromMinutes(120), TimeSpan.FromMinutes(120));



        }

        // --- WRAPPER METHODS TO ENSURE BACKGROUND STABILITY ---

        private async System.Threading.Tasks.Task SafeSaveWildfires()
        {
            if (Interlocked.Exchange(ref _isTaskRunning, 1) == 0)
            {
                try
                {
                    AddWildFire processor = new AddWildFire();
                    await processor.SaveWildfiresAsync();
                }
                catch (Exception ex) { LogError("SaveWildfires", ex); }
                finally { Interlocked.Exchange(ref _isTaskRunning, 0); }
            }
        }


        private async System.Threading.Tasks.Task ResetSafeSaveWildfires()
        {
            if (Interlocked.Exchange(ref _isTaskRunning, 1) == 0)
            {
                try
                {
                    AddWildFire processorReset = new AddWildFire();
                    await processorReset.ResetWildfireGrid();

                    // FIX: call the save directly. SafeSaveWildfires() would see the lock held by this method and
                    // skip, leaving the fire list empty until the next 5-minute tick.
                    await new AddWildFire().SaveWildfiresAsync();

                }
                catch (Exception ex) { LogError("SaveWildfires", ex); }
                finally { Interlocked.Exchange(ref _isTaskRunning, 0); }
            }
        }

        private void ResetWildfireAlerts(object state)
        {
            try
            {
                WildFireAlert.ResetWildfire(); // call your page class  
            }
            catch (Exception ex)
            {
                // Log error
                System.Diagnostics.Debug.WriteLine("Wildfire alert error: " + ex.Message);
            }
        }



        private async System.Threading.Tasks.Task RunCrossMatchBackground()
        {
            // Never run two cross-matches at once (a slow run would otherwise overlap the next tick)
            if (Interlocked.Exchange(ref _isMatchRunning, 1) == 1) return;
            try
            {
                // Each subscriber's own radius (5/10/25/50 mi) from their ZIP, current location or address (AlertMatcher.cs).
                // Replaces CrossMatchWildfiresAndSubscribers (same-ZIP only) and ...UsingLAandLong... (failed on an SQL typo).
                await AlertMatcher.RunAsync();

            }
            catch (Exception ex) { LogError("CrossMatch", ex); }
            finally { Interlocked.Exchange(ref _isMatchRunning, 0); }
        }

        private void SendWildfireAlerts(object state)
        {
            // Use QueueBackgroundWorkItem so IIS doesn't kill the thread during mail sending
            // Never send alerts from two runs at once: overlapping runs could email the same person twice
            if (Interlocked.Exchange(ref _isAlertRunning, 1) == 1) return;
            try
            {
                HostingEnvironment.QueueBackgroundWorkItem(ct =>
                {
                    try { SendEmailAlert.SendWildfireEmails(); }
                    catch (Exception ex) { LogError("EmailAlerts", ex); }
                    finally { Interlocked.Exchange(ref _isAlertRunning, 0); }
                });
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _isAlertRunning, 0); // app shutting down
                LogError("EmailAlerts queue", ex);
            }
        }

        private void LogError(string taskName, Exception ex)
        {
            try
            {
                string path = System.IO.Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "error_log.txt");
                System.IO.File.AppendAllText(path, $"{DateTime.Now} - {taskName}: {ex.Message}{Environment.NewLine}");
            }
            catch { }
        }

        /*
        private async Task RunCrossMatchBackground()
        {
            try
            {
                // We instantiate the class where your method lives
                // Ensure the method 'CrossMatchWildfiresAndSubscribers' is PUBLIC
                WildFireAlert processor = new WildFireAlert();
                await processor.CrossMatchWildfiresAndSubscribers();

                LogActivity("Cross-match completed successfully.");
            }
            catch (Exception ex)
            {
                LogActivity("CROSS-MATCH ERROR: " + ex.Message);
            }
        }
        */
        private void LogActivity(string msg)
        {
            try
            {
                string path = System.IO.Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "cron_log.txt");
                System.IO.File.AppendAllText(path, $"{DateTime.Now}: {msg}\n");
            }
            catch { }
        }

        void Application_End(object sender, EventArgs e)
        {
            ReminderSchedule.Stop();
            _wildfireTimer?.Dispose();
            _resetTimer?.Dispose();
            _alertTimer?.Dispose();
            _matchTimer?.Dispose();

        }

        /*
        private void SendWildfireAlerts(object state)
        {
            try
            {
                WildFireAlert.SendWildfireEmails(); // call your page class  
            }
            catch (Exception ex)
            {
                // Log error
                System.Diagnostics.Debug.WriteLine("Wildfire alert error: " + ex.Message);
            }
        }
        */



      
        private void RoutingData(RouteCollection routesCollection)
        {
            routesCollection.MapPageRoute("Default", "Default", "~/Default.aspx");
            routesCollection.MapPageRoute("WildfireAlert", "WildfireAlert", "~/WildfireAlert.aspx");
            routesCollection.MapPageRoute("Verify", "Verify", "~/Verify.aspx");
            routesCollection.MapPageRoute("Unsubscribe", "Unsubscribe", "~/Unsubscribe.aspx");
            routesCollection.MapPageRoute("diy-wildfire-protection-system-complete-guide", "diy-wildfire-protection-system-complete-guide", "~/diy-wildfire-protection-system-complete-guide.aspx");
            // Friendly community links: /community and /community/canyon-box-park-neighbor (see CommunityPage.cs)
            routesCollection.Add("CommunityGroup", new Route("community/{slug}", new CommunityPageHandler()));
            routesCollection.Add("Community", new Route("community", new CommunityPageHandler()));
        }

        protected void Session_Start(object sender, EventArgs e)
        {

        }

        protected void Application_BeginRequest(object sender, EventArgs e)
        {
            // Block scanner paths and banned IPs before any work is done
            RequestGuard.OnBeginRequest(Context);
        }

        protected void Application_AuthenticateRequest(object sender, EventArgs e)
        {

        }

        protected void Application_PostAuthenticateRequest(object sender, EventArgs e)
        {
            // Admin cookie still valid? (account deleted/disabled or password reset -> signed out immediately)
            AdminAuth.Validate(Context);
            // Per-IP rate limits (signed-in admins are exempt)
            RequestGuard.OnPostAuthenticate(Context);
        }

        protected void Application_EndRequest(object sender, EventArgs e)
        {
            try
            {
                var req = Context.Request;
                var res = Context.Response;
                if (req.IsSecureConnection)
                {
                    // Cookies only over HTTPS when the site is on HTTPS
                    foreach (string name in res.Cookies.AllKeys) res.Cookies[name].Secure = true;
                    // HSTS: browsers always use HTTPS for this site (skipped on localhost so it can't affect other local projects)
                    if (!req.IsLocal) res.Headers["Strict-Transport-Security"] = "max-age=31536000";
                }
            }
            catch { /* headers already sent */ }
        }

        protected void Application_PreSendRequestHeaders(object sender, EventArgs e)
        {
            try { Context?.Response.Headers.Remove("Server"); } catch { }
        }

        protected void Application_Error(object sender, EventArgs e)
        {
            // Log unhandled errors (visitors only see a generic error page, see customErrors in Web.config)
            try
            {
                var ex = Server.GetLastError();
                if (ex == null) return;
                var http = ex as HttpException;
                if (http != null && http.GetHttpCode() == 404) return;
                if (!RequestGuard.Allow("errlog", 300, TimeSpan.FromHours(1))) return; // cap log growth under attack
                string path = System.IO.Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "error_log.txt");
                System.IO.File.AppendAllText(path, DateTime.Now + " - Unhandled (" + Request.HttpMethod + " " + Request.RawUrl + "): " +
                    (ex.GetBaseException()?.Message ?? ex.Message) + Environment.NewLine);
            }
            catch { }
        }

        protected void Session_End(object sender, EventArgs e)
        {

        }

        /*
        private async Task SafeSaveWildfires()
        {
            // Interlocked.Exchange checks if _isTaskRunning is 0. 
            // If it is, it sets it to 1 and returns 0 (allowing the code to proceed).
            if (Interlocked.Exchange(ref _isTaskRunning, 1) == 0)
            {
                try
                {
                    // This is where your actual logic is finally called
                    WildFireAlert processor = new WildFireAlert();
                    await processor.SaveWildfiresAsync();
                }
                catch (Exception ex)
                {
                    // Log the error
                    System.IO.File.AppendAllText(HttpRuntime.AppDomainAppPath + "App_Data/error.txt", ex.ToString());
                }
                finally
                {
                    // ALWAYS set it back to 0 so the next 20-minute cycle can run
                    Interlocked.Exchange(ref _isTaskRunning, 0);
                }
            }
        }
        */


        /*
        public async Task SaveWildfiresAsync()
        {
            try
            {
                string url = "https://services9.arcgis.com/RHVPKKiFTONKtxq3/arcgis/rest/services/USA_Wildfires_v1/FeatureServer/0/query?where=1=1&outFields=*&f=json";

                using (HttpClient client = new HttpClient())
                {
                    string json = await client.GetStringAsync(url);
                    JObject data = JObject.Parse(json);

                    if (data["features"] == null) return;

                    foreach (var feature in data["features"])
                    {
                        JObject attributes = (JObject)feature["attributes"];
                        JObject geometry = (JObject)feature["geometry"];

                        // Extract Data
                        string id = attributes["OBJECTID"]?.ToString() ?? Guid.NewGuid().ToString();
                        string firetype = attributes["IncidentTypeCategory"]?.ToString() ?? "Unknown";
                        string fireName = attributes["IncidentName"]?.ToString() ?? "Unknown";

                        // Acreage Logic
                        double? dailyAcres = (double?)attributes["DailyAcres"];
                        double? discoveryAcres = (double?)attributes["DiscoveryAcres"];
                        double? areaBurned = dailyAcres ?? discoveryAcres;
                        string areaAcresBurned = areaBurned.HasValue ? areaBurned.Value.ToString() : "Not Available";

                        // Containment Logic
                        double? percentContained = (double?)attributes["PercentContained"];
                        string statusContained = percentContained.HasValue ? $"{percentContained.Value}%" : "Not Available";

                        // Date Parsing (Handling Epoch/Unix)
                        DateTime? discoveryDate = null;
                        if (attributes["FireDiscoveryDateTime"] != null && attributes["FireDiscoveryDateTime"].Type != JTokenType.Null)
                        {
                            long epochMs = attributes["FireDiscoveryDateTime"].Value<long>();
                            DateTimeOffset utcTime = DateTimeOffset.FromUnixTimeMilliseconds(epochMs);
                            // Windows TZ ID. Use "America/Los_Angeles" if on Linux
                            TimeZoneInfo targetZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                            discoveryDate = TimeZoneInfo.ConvertTimeFromUtc(utcTime.UtcDateTime, targetZone);
                        }

                        if (discoveryDate.HasValue)
                        {
                            // Logic: Check if wildfire was detected in the last 3 hours
                            double hoursAgo = (DateTime.Now - discoveryDate.Value).TotalHours;
                            if (hoursAgo <= 3)
                            {
                                string status = "NEW wildfire(s) detected";
                                double x = (double?)geometry?["x"] ?? 0;
                                double y = (double?)geometry?["y"] ?? 0;

                                string wildfirename = firetype.Contains("WF") ? $"A wildfire (WF - {fireName}) " :
                                                    firetype.Contains("RX") ? $"Prescribed Fire (RX - {fireName}) " :
                                                    $"{firetype} - {fireName}";

                                string zipcode = (x != 0 && y != 0) ? await GetZipFromCoordinates(x, y) : "UNKNOWN";

                                // Get Wind (Ensure these helper methods are defined below)
                                WindInfo wind = await GetWindFromArcGisAsync(y, x);

                                // Save to MySQL
                                await SaveOrUpdateWildfire(id, wildfirename, areaAcresBurned, statusContained, discoveryDate, status, zipcode, y, x, wind.SpeedMph, wind.Direction, wind.Degree);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogException(ex);
            }
        }




        private async Task SaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {
            using (MySqlConnection conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();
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
                        wind_degree = VALUES(wind_degree);";

                using (MySqlCommand cmd = new MySqlCommand(sql, conn))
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
                    cmd.Parameters.AddWithValue("@wind_speed", (object)windSpeedMph ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@wind_direction", (object)windDirection ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@wind_degree", (object)windDegree ?? DBNull.Value);

                    await cmd.ExecuteNonQueryAsync();
                }
                conn.Close();
            }
        }
*/

        // --- HELPER METHODS ---
/*
        private void LogException(Exception ex)
        {
            try
            {
                string logPath = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "wildfire_log.txt");
                string errorText = $"{DateTime.Now}: ERROR: {ex.Message} {ex.StackTrace}\n";
                File.AppendAllText(logPath, errorText);
            }
            catch {"Fail silently if logging fails"}
        }
*/
/*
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
*/

/*
        private async Task<WindInfo> GetWindFromArcGisAsync(double lat, double lon)
        {
            try
            {
                // Using Open-Meteo (Free, No Key required)
                string url = $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&current=wind_speed_10m,wind_direction_10m&wind_speed_unit=mph";

                using (HttpClient client = new HttpClient())
                {
                    string json = await client.GetStringAsync(url); // 'await' fixes CS1998
                    JObject data = JObject.Parse(json);

                    var current = data["current"];
                    double speed = (double?)current?["wind_speed_10m"] ?? 0;
                    int degree = (int?)current?["wind_direction_10m"] ?? 0;

                    return new WindInfo
                    {
                        SpeedMph = speed,
                        Degree = degree,
                        Direction = GetDirectionFromDegree(degree)
                    };
                }
            }
            catch (Exception ex)
            {
                LogException(new Exception("Wind Data Fetch Failed", ex));
                return new WindInfo { SpeedMph = 0, Direction = "N/A", Degree = 0 };
            }
        }
        */

        // Helper to convert 0-360 degrees to N, S, E, W
        /*
        private string GetDirectionFromDegree(int degree)
        {
            string[] caridnals = { "N", "NE", "E", "SE", "S", "SW", "W", "NW", "N" };
            return caridnals[(int)Math.Round(((double)degree % 360) / 45)];
        }
        */
    }

    /*
    public class WindInfo
    {
        public double? SpeedMph { get; set; }
        public string Direction { get; set; }
        public int? Degree { get; set; }
    }
    */
}