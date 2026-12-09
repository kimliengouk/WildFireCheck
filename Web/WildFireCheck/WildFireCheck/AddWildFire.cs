using System;
using System.Net.Http;
using System.Threading.Tasks;
using MySql.Data.MySqlClient;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Web;
using System.Configuration;

namespace WildFireCheck
{
    public class AddWildFire
    {
        // Static HttpClient is better for performance and prevents socket leaks
        private static readonly HttpClient client = new HttpClient();
        //private readonly string connStr = "(removed: use the connection string in Web.config)";
        string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        public async Task SaveWildfiresAsync()
        {
            try
            {
                //string url = "https://services9.arcgis.com/RHVPKKiFTONKtxq3/arcgis/rest/services/USA_Wildfires_v1/FeatureServer/0/query?where=1=1&outFields=*&f=json";
                // This query filters for records where FireDiscoveryDateTime is within the last 24 hours
                string url = "https://services9.arcgis.com/RHVPKKiFTONKtxq3/arcgis/rest/services/USA_Wildfires_v1/FeatureServer/0/query" +
                             "?where=FireDiscoveryDateTime > CURRENT_TIMESTAMP - INTERVAL '24' HOUR" +
                             "&outFields=*&f=json";

                string json = await client.GetStringAsync(url);
                JObject data = JObject.Parse(json);

                if (data["features"] == null) return;

                foreach (var feature in data["features"])
                {
                    JObject attributes = (JObject)feature["attributes"];
                    JObject geometry = (JObject)feature["geometry"];

                    string id = attributes["OBJECTID"]?.ToString() ?? Guid.NewGuid().ToString();
                    string firetype = attributes["IncidentTypeCategory"]?.ToString() ?? "Unknown";

                    // Logic for Area Burned
                    double? dailyAcres = (double?)attributes["DailyAcres"];
                    double? discoveryAcres = (double?)attributes["DiscoveryAcres"];
                    double? areaBurned = dailyAcres ?? discoveryAcres;
                    string areaAcresBurned = areaBurned.HasValue ? areaBurned.Value.ToString() : "Not Available";

                    // Logic for Containment
                    double? percentContained = (double?)attributes["PercentContained"];
                    string statusContained = percentContained.HasValue ? $"{percentContained.Value}%" : "Not Available";

                    string fireName = attributes["IncidentName"]?.ToString() ?? "Unknown";

                    // --- Date Handling ---
                    DateTime? discoveryDate = null;
                    if (attributes["FireDiscoveryDateTime"] != null && attributes["FireDiscoveryDateTime"].Type != JTokenType.Null)
                    {
                        long epochMs = attributes["FireDiscoveryDateTime"].Value<long>();
                        DateTimeOffset utcTime = DateTimeOffset.FromUnixTimeMilliseconds(epochMs);

                        // Use try-catch for TimeZone to avoid crashes if ID is slightly different on different OS
                        TimeZoneInfo targetZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                        discoveryDate = TimeZoneInfo.ConvertTimeFromUtc(utcTime.UtcDateTime, targetZone);
                    }

                    // --- Status Calculation ---
                    string status = "There was a past wildfire";
                    if (discoveryDate.HasValue)
                    {
                        //double hoursAgo = (DateTime.Now - discoveryDate.Value).TotalHours; // Comparing against local PT now
                        // 1. Get raw UTC time from the source
                        long epochMs = attributes["FireDiscoveryDateTime"].Value<long>();
                        DateTime discoveryUtc = DateTimeOffset.FromUnixTimeMilliseconds(epochMs).UtcDateTime;

                        // 2. Compare UTC to UTC (This is the "Secret Sauce" for Live servers)
                        double hoursAgo = (DateTime.UtcNow - discoveryUtc).TotalHours;

                        if (hoursAgo <= 3)
                        {
                            status = "NEW wildfire(s) detected";

                            // 3. ONLY NOW convert to Pacific for your display/database needs
                            // Now it is safe to convert to your display timezone
                            TimeZoneInfo targetZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                            discoveryDate = TimeZoneInfo.ConvertTimeFromUtc(discoveryUtc, targetZone);

                            double x = geometry?["x"] != null ? (double)geometry["x"] : 0;
                            double y = geometry?["y"] != null ? (double)geometry["y"] : 0;

                            string wildfireDisplay = firetype.Contains("WF") ? $"A wildfire (WF - {fireName})" :
                                                   firetype.Contains("RX") ? $"Prescribed Fire (RX - {fireName})" :
                                                   $"{firetype} - {fireName}";

                            // Helper Method Calls (Assuming these exist in your project)
                            string zipcode = (x != 0 && y != 0) ? await GetZipFromCoordinates(x, y) : "UNKNOWN";
                            WindInfo wind = await GetWindFromArcGisAsync(y, x);


                            

                            // Database Save
                            //await SaveOrUpdateWildfire(id, wildfireDisplay, areaAcresBurned, statusContained, discoveryDate, status, zipcode, y, x, wind.SpeedMph, wind.Direction, wind.Degree);

                            // Inside your loop where you call SaveOrUpdateWildfire
                            try
                            {
                                await SaveOrUpdateWildfire(id, wildfireDisplay, areaAcresBurned, statusContained, discoveryDate, status, zipcode, y, x, wind.SpeedMph, wind.Direction, wind.Degree);                             
                            }
                            catch (Exception ex)
                            {
                                string failid = "FAILED on ID " + id + ": " + ex.Message + "<br/>";
                                // In Global.asax/Class library, Server.MapPath is often null. Use HttpRuntime.
                                string logDir = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data");
                                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);

                                string logPath = Path.Combine(logDir, "error_log.txt");
                                string errorText = $"{DateTime.UtcNow:u} ERROR: {failid}\n";
                                File.AppendAllText(logPath, errorText);
                            }

                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // In Global.asax/Class library, Server.MapPath is often null. Use HttpRuntime.
                string logDir = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data");
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);

                string logPath = Path.Combine(logDir, "error_log.txt");
                string errorText = $"{DateTime.UtcNow:u} ERROR: {ex}\n";
                File.AppendAllText(logPath, errorText);
            }
        }

        // Placeholders for your existing logic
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


        public async Task ResetWildfireGrid()
        {
            try
            {
                using (MySqlConnection conn = new MySqlConnection(connStr))
                {
                    conn.Open();
                    string deleteQuery = "DELETE FROM wildfire_alerts";
                    //string deleteQuery = "DELETE FROM wildfire_alerts";
                    using (var deleteCmd = new MySqlCommand(deleteQuery, conn))
                    {
                        await deleteCmd.ExecuteNonQueryAsync();
                    }

                    conn.Close();
                }
            }
            catch (Exception ex)
            {
                // In Global.asax/Class library, Server.MapPath is often null. Use HttpRuntime.
                string logDir = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data");
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);

                string logPath = Path.Combine(logDir, "wildfire_log.txt");
                string errorText = $"{DateTime.UtcNow:u} ERROR: {ex}\n";
                File.AppendAllText(logPath, errorText);
            }
        }
        private async Task OnlySaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {

            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                string insert = "INSERT INTO wildfire_alerts (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree) VALUES (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @wind_speed, @wind_direction, @wind_degree)";
                //string insert = "INSERT INTO wildfire_alerts (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude) VALUES (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude)";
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
        private async Task ReadAndWriteSaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {
            using (MySqlConnection conn = new MySqlConnection(connStr))
            {
                try
                {
                    await conn.OpenAsync();

                    // 1. Check if the wildfire exists using a DataReader
                    string checkQuery = "SELECT discovery_time FROM wildfire_alerts WHERE id = @id AND fire_name = @fireName";
                    bool exists = false;
                    DateTime? existingDiscoveryTime = null;

                    using (MySqlCommand checkCmd = new MySqlCommand(checkQuery, conn))
                    {
                        checkCmd.Parameters.AddWithValue("@id", id);
                        checkCmd.Parameters.AddWithValue("@fireName", fireName);

                        using (var reader = await checkCmd.ExecuteReaderAsync())
                        {
                            if (await reader.ReadAsync())
                            {
                                exists = true;
                                // Retrieve existing discovery time if you want to ensure it never changes on update
                                if (reader["discovery_time"] != DBNull.Value)
                                    existingDiscoveryTime = Convert.ToDateTime(reader["discovery_time"]);
                            }
                        } // Reader closes here automatically
                    }

                    if (exists)
                    {
                        // 2. Folder/Fire exists, update it
                        // We update dynamic fields like acres, containment, and weather
                        string updateQuery = @"UPDATE wildfire_alerts 
                                       SET area_acres_burned = @areaAcresBurned, 
                                           percent_contained = @percentContained, 
                                           status = @status, 
                                           wind_speed = @windSpeed, 
                                           wind_direction = @windDirection, 
                                           wind_degree = @windDegree, 
                                           added_date = @addedDate 
                                       WHERE id = @id AND fire_name = @fireName";

                        using (MySqlCommand updateCmd = new MySqlCommand(updateQuery, conn))
                        {
                            BindParameters(updateCmd, id, fireName, area_acres_burned, percent_contained, existingDiscoveryTime ?? discoveryTime, status, zipcode, latitude, longitude, windSpeedMph, windDirection, windDegree);
                            await updateCmd.ExecuteNonQueryAsync();
                        }
                    }
                    else
                    {
                        // 3. Fire does not exist, insert new record
                        string insertQuery = @"INSERT INTO wildfire_alerts 
                                       (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree, added_date) 
                                       VALUES 
                                       (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @windSpeed, @windDirection, @windDegree, @addedDate)";

                        using (MySqlCommand insertCmd = new MySqlCommand(insertQuery, conn))
                        {
                            BindParameters(insertCmd, id, fireName, area_acres_burned, percent_contained, discoveryTime, status, zipcode, latitude, longitude, windSpeedMph, windDirection, windDegree);
                            await insertCmd.ExecuteNonQueryAsync();
                        }
                    }
                }
                catch (Exception ex)
                {
                    // In Global.asax/Class library, Server.MapPath is often null. Use HttpRuntime.
                    string logDir = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data");
                    if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);

                    string logPath = Path.Combine(logDir, "wildfire_log.txt");
                    string errorText = $"{DateTime.UtcNow:u} ERROR: {ex}\n";
                    File.AppendAllText(logPath, errorText);
                }
            }
        }

        private async Task SaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {
            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                // Use COUNT(*) for a definitive true/false check
                string checkSql = "SELECT COUNT(*) FROM wildfire_alerts WHERE id = @id AND fire_name = @fireName";
                bool exists = false;

                using (var checkCmd = new MySqlCommand(checkSql, conn))
                {
                    checkCmd.Parameters.AddWithValue("@id", id);
                    checkCmd.Parameters.AddWithValue("@fireName", fireName);
                    exists = Convert.ToInt32(await checkCmd.ExecuteScalarAsync()) > 0;
                }

                string sql;
                if (exists)
                {
                    // UPDATE: Only change fields that might fluctuate
                    sql = @"UPDATE wildfire_alerts SET area_acres_burned = @areaAcresBurned, percent_contained = @percentContained, status = @status, wind_speed = @wind_speed, wind_direction = @wind_direction, wind_degree = @wind_degree, added_date = @added_date WHERE id = @id AND fire_name = @fireName";

                    using (var cmd = new MySqlCommand(sql, conn))
                    {
                        BindParameters(cmd, id, fireName, area_acres_burned, percent_contained, discoveryTime, status, zipcode, latitude, longitude, windSpeedMph, windDirection, windDegree);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
                else
                {
                    // INSERT: Fresh record
                    sql = @"INSERT INTO wildfire_alerts 
                    (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree, added_date) 
                    VALUES 
                    (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @wind_speed, @wind_direction, @wind_degree, @added_date)";

                    using (var cmd = new MySqlCommand(sql, conn))
                    {
                        BindParameters(cmd, id, fireName, area_acres_burned, percent_contained, discoveryTime, status, zipcode, latitude, longitude, windSpeedMph, windDirection, windDegree);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                
            }
        }

        // Helper method to avoid duplicating parameter code
        private void BindParameters(MySqlCommand cmd, string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {
            // Ensure ID and Name are never null (they are your keys)
            cmd.Parameters.AddWithValue("@id", id ?? string.Empty);
            cmd.Parameters.AddWithValue("@fireName", fireName ?? "Unknown Fire");

            // Handle strings: if empty or null, provide a default or DBNull
            cmd.Parameters.AddWithValue("@areaAcresBurned", string.IsNullOrEmpty(area_acres_burned) ? "Not Available" : area_acres_burned);
            cmd.Parameters.AddWithValue("@percentContained", string.IsNullOrEmpty(percent_contained) ? "Not Available" : percent_contained);
            cmd.Parameters.AddWithValue("@status", status ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@zipcode", zipcode ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@wind_direction", windDirection ?? (object)DBNull.Value);

            // Handle Nullable Numerics/Dates correctly
            cmd.Parameters.AddWithValue("@discoveryTime", (object)discoveryTime ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@latitude", latitude);
            cmd.Parameters.AddWithValue("@longitude", longitude);
            cmd.Parameters.AddWithValue("@wind_speed", (object)windSpeedMph ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@wind_degree", (object)windDegree ?? DBNull.Value);

            // Dynamic Timezone handling
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            cmd.Parameters.AddWithValue("@added_date", TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
        }
        private async Task ORI_SaveOrUpdateWildfire(string id, string fireName, string area_acres_burned, string percent_contained, DateTime? discoveryTime, string status, string zipcode, double latitude, double longitude, double? windSpeedMph, string windDirection, int? windDegree)
        {
            using (var conn = new MySqlConnection(connStr))
            {
                await conn.OpenAsync();

                // We use fire_name as the trigger for the update
                string sql = @"
            INSERT INTO wildfire_alerts 
                (id, fire_name, area_acres_burned, percent_contained, discovery_time, status, zipcode, latitude, longitude, wind_speed, wind_direction, wind_degree, added_date) 
            VALUES 
                (@id, @fireName, @areaAcresBurned, @percentContained, @discoveryTime, @status, @zipcode, @latitude, @longitude, @wind_speed, @wind_direction, @wind_degree, @added_date)
            ON DUPLICATE KEY UPDATE 
                area_acres_burned = VALUES(area_acres_burned),
                percent_contained = VALUES(percent_contained),
                status = VALUES(status),
                wind_speed = VALUES(wind_speed),
                wind_direction = VALUES(wind_direction),
                wind_degree = VALUES(wind_degree),
                added_date = VALUES(added_date),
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

                    TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                    DateTime westCoastTime = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);

                    cmd.Parameters.AddWithValue("@added_date", westCoastTime);
                    //cmd.Parameters.AddWithValue("@added_date", DateTime.Now);

                    await cmd.ExecuteNonQueryAsync();
                }
                await conn.CloseAsync();
            }
        }
    }
}