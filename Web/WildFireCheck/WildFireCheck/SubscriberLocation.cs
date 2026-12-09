using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.Caching;
using MySql.Data.MySqlClient;
using Newtonsoft.Json.Linq;

namespace WildFireCheck
{
    /// <summary>
    /// Where a subscriber's alerts are measured from, and how far out they want alerts.
    ///
    /// Sign-up asks for a ZIP code and a radius (5, 10, 25 or 50 miles). The ZIP is turned into latitude/longitude
    /// (the centre of the ZIP area) here on the server. "Use my current location" sends the exact point instead.
    ///
    /// users_subscribe gets two columns (added automatically):
    ///   alert_radius     INT, miles (5/10/25/50; existing subscribers 10)
    ///   location_source  'zip' (ZIP centre), 'gps' (current location) or NULL/'address' (older sign-ups with a street address)
    /// </summary>
    public static class SubscriberLocation
    {
        public static readonly int[] RadiusChoices = { 5, 10, 25, 50 };
        public const int DefaultRadius = 10;
        public const int MaxRadius = 50;

        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim NominatimGate = new SemaphoreSlim(1, 1);
        private static DateTime _lastNominatimUtc = DateTime.MinValue;
        private static volatile bool _colsReady;

        public class ZipPoint
        {
            public string Zip;
            public double Lat, Lon;
            public string Place; // "Yorba Linda, CA"
        }

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            c.DefaultRequestHeaders.Add("User-Agent", "WildFireCheck/1.0 (https://www.wildfirecheck.com; info@wildfirecheck.com)");
            return c;
        }

        // ------------------------------------------------------------------ radius
        /// <summary>Snaps any number to the nearest allowed choice (5/10/25/50); missing/invalid → 10.</summary>
        public static int NormalizeRadius(string value)
        {
            double r;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out r) || r <= 0) return DefaultRadius;
            int best = DefaultRadius; double diff = double.MaxValue;
            foreach (int c in RadiusChoices) { double d = Math.Abs(c - r); if (d < diff) { diff = d; best = c; } }
            return best;
        }

        public static bool IsZip(string zip) => zip != null && Regex.IsMatch(zip.Trim(), @"^\d{5}$");

        /// <summary>"CA 92887", "92887-1234", "Yorba Linda, CA 92887" → "92887" (or null)</summary>
        public static string FiveDigit(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var m = Regex.Match(s, @"\b(\d{5})(?:-\d{4})?\b");
            return m.Success ? m.Groups[1].Value : null;
        }

        // ------------------------------------------------------------------ geocoding
        /// <summary>ZIP code → centre point. Cached for 30 days. Returns null if the ZIP can't be found.</summary>
        public static async Task<ZipPoint> LookupZipAsync(string zip)
        {
            zip = (zip ?? "").Trim();
            if (!IsZip(zip)) return null;
            string key = "wfc:zip:" + zip;
            var cached = HttpRuntime.Cache[key] as ZipPoint;
            if (cached != null) return cached;

            JArray list;
            try
            {
                string json = await Nominatim("https://nominatim.openstreetmap.org/search?postalcode=" + zip + "&country=us&format=json&limit=1&addressdetails=1").ConfigureAwait(false);
                list = JArray.Parse(json);
            }
            catch (Exception ex) { SiteMailer.Log("ZIP lookup failed for " + zip + ": " + ex.Message); return null; }
            if (list.Count == 0) return null;

            var hit = list[0];
            double lat, lon;
            if (!double.TryParse((string)hit["lat"], NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                !double.TryParse((string)hit["lon"], NumberStyles.Float, CultureInfo.InvariantCulture, out lon)) return null;

            var p = new ZipPoint { Zip = zip, Lat = lat, Lon = lon, Place = PlaceName(hit["address"] as JObject) };
            HttpRuntime.Cache.Insert(key, p, null, DateTime.UtcNow.AddDays(30), Cache.NoSlidingExpiration);
            return p;
        }

        /// <summary>Point → its 5-digit ZIP code and place name (for "Use my current location"). Null if not found.</summary>
        public static async Task<ZipPoint> ZipFromPointAsync(double lat, double lon)
        {
            try
            {
                string json = await Nominatim("https://nominatim.openstreetmap.org/reverse?format=json&zoom=18&addressdetails=1&lat=" +
                                              lat.ToString("0.######", CultureInfo.InvariantCulture) + "&lon=" + lon.ToString("0.######", CultureInfo.InvariantCulture)).ConfigureAwait(false);
                var o = JObject.Parse(json);
                var addr = o["address"] as JObject;
                string zip = FiveDigit(addr == null ? null : (string)addr["postcode"]);
                if (zip == null) return null;
                return new ZipPoint { Zip = zip, Lat = lat, Lon = lon, Place = PlaceName(addr) };
            }
            catch (Exception ex) { SiteMailer.Log("Reverse ZIP lookup failed: " + ex.Message); return null; }
        }

        /// <summary>Nominatim allows one request per second: requests from this site are queued accordingly.</summary>
        private static async Task<string> Nominatim(string url)
        {
            await NominatimGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var wait = _lastNominatimUtc.AddMilliseconds(1100) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait).ConfigureAwait(false);
                _lastNominatimUtc = DateTime.UtcNow;
                return await Http.GetStringAsync(url).ConfigureAwait(false);
            }
            finally { NominatimGate.Release(); }
        }

        private static readonly Dictionary<string, string> States = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"Alabama","AL"},{"Alaska","AK"},{"Arizona","AZ"},{"Arkansas","AR"},{"California","CA"},{"Colorado","CO"},{"Connecticut","CT"},{"Delaware","DE"},
            {"District of Columbia","DC"},{"Florida","FL"},{"Georgia","GA"},{"Hawaii","HI"},{"Idaho","ID"},{"Illinois","IL"},{"Indiana","IN"},{"Iowa","IA"},
            {"Kansas","KS"},{"Kentucky","KY"},{"Louisiana","LA"},{"Maine","ME"},{"Maryland","MD"},{"Massachusetts","MA"},{"Michigan","MI"},{"Minnesota","MN"},
            {"Mississippi","MS"},{"Missouri","MO"},{"Montana","MT"},{"Nebraska","NE"},{"Nevada","NV"},{"New Hampshire","NH"},{"New Jersey","NJ"},
            {"New Mexico","NM"},{"New York","NY"},{"North Carolina","NC"},{"North Dakota","ND"},{"Ohio","OH"},{"Oklahoma","OK"},{"Oregon","OR"},
            {"Pennsylvania","PA"},{"Rhode Island","RI"},{"South Carolina","SC"},{"South Dakota","SD"},{"Tennessee","TN"},{"Texas","TX"},{"Utah","UT"},
            {"Vermont","VT"},{"Virginia","VA"},{"Washington","WA"},{"West Virginia","WV"},{"Wisconsin","WI"},{"Wyoming","WY"}
        };

        private static string PlaceName(JObject a)
        {
            if (a == null) return null;
            string city = (string)a["city"] ?? (string)a["town"] ?? (string)a["village"] ?? (string)a["hamlet"] ?? (string)a["suburb"] ?? (string)a["county"];
            string state = (string)a["state"];
            string st;
            if (state != null && States.TryGetValue(state, out st)) state = st;
            string s = string.Join(", ", new[] { city, state }).Trim(' ', ',');
            return s.Length == 0 ? null : s;
        }

        // ------------------------------------------------------------------ database
        /// <summary>Adds alert_radius / location_source to users_subscribe once. False if they can't be added.</summary>
        public static bool EnsureColumns(MySqlConnection c)
        {
            if (_colsReady) return true;
            try
            {
                using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users_subscribe' AND COLUMN_NAME = 'alert_radius'", c))
                {
                    if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                        using (var alter = new MySqlCommand("ALTER TABLE users_subscribe ADD COLUMN alert_radius INT NOT NULL DEFAULT 10, ADD COLUMN location_source VARCHAR(10) NULL", c))
                            alter.ExecuteNonQuery();
                }
                _colsReady = true;
            }
            catch (Exception ex) { AdminAuth.Log("users_subscribe.alert_radius: " + ex.Message); }
            return _colsReady;
        }

        /// <summary>
        /// The text stored with each alert (wildfire_user_distance.home_address) and used in emails:
        /// a street address for older sign-ups, "ZIP 92887" for ZIP sign-ups, "GPS 92887" for current-location sign-ups.
        /// </summary>
        public static string AlertLabel(string source, string address, string zip)
        {
            string z = FiveDigit(zip);
            if (string.Equals(source, "gps", StringComparison.OrdinalIgnoreCase)) return z == null ? "GPS" : "GPS " + z;
            if (string.Equals(source, "zip", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(address)) return z == null ? "" : "ZIP " + z;
            return address.Trim();
        }

        /// <summary>Reads an AlertLabel back: kind = "zip" / "gps" / "address", plus the ZIP.</summary>
        public static string LabelKind(string label, out string zip)
        {
            zip = null;
            var m = Regex.Match(label ?? "", @"^(ZIP|GPS)(?:\s+(\d{5}))?$");
            if (!m.Success) return "address";
            zip = m.Groups[2].Success ? m.Groups[2].Value : null;
            return m.Groups[1].Value == "GPS" ? "gps" : "zip";
        }

        /// <summary>"your home at 1 Oak St", "the ZIP 92887 area", "your saved location (ZIP 92887)"</summary>
        public static string Describe(string label, bool capital = false)
        {
            string zip;
            string kind = LabelKind(label, out zip);
            string s;
            if (kind == "zip") s = zip == null ? "your area" : "the ZIP " + zip + " area";
            else if (kind == "gps") s = zip == null ? "your saved location" : "your saved location (ZIP " + zip + ")";
            else s = string.IsNullOrWhiteSpace(label) || label == "Unknown" ? "your home" : "your home at " + label.Trim();
            return capital && s.Length > 0 ? char.ToUpperInvariant(s[0]) + s.Substring(1) : s;
        }
    }
}
