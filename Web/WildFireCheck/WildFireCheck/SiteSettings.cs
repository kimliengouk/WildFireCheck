using System;
using System.Collections.Generic;
using System.Configuration;
using System.Text;
using System.Web.Security;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Settings changed from Admin → Settings (stored in the site_settings table). A value saved here wins over the
    /// same key in Web.config appSettings; deleting it ("Use Web.config") falls back to Web.config again.
    /// Secret values (the SMTP password) are encrypted with the site's machineKey before they are stored.
    /// Values are cached for 60 seconds, and reloaded right away after a save.
    /// </summary>
    public static class SiteSettings
    {
        private static readonly object Lock = new object();
        private static Dictionary<string, string> _cache;
        private static DateTime _loadedUtc = DateTime.MinValue;
        private static volatile bool _tableReady;
        private const string Purpose = "WildFireCheck.SiteSettings";

        public static readonly HashSet<string> SecretKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Smtp:Password" };

        private static string ConnStr
        {
            get
            {
                var cs = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"];
                return cs == null ? null : cs.ConnectionString;
            }
        }

        /// <summary>The admin value for this key, or null when none is saved (then Web.config is used).</summary>
        public static string Get(string key)
        {
            var all = Load();
            string v;
            return all != null && all.TryGetValue(key, out v) ? v : null;
        }

        /// <summary>Admin value if saved, else Web.config appSettings, else the fallback.</summary>
        public static string GetOrConfig(string key, string fallback)
        {
            string v = Get(key);
            if (string.IsNullOrWhiteSpace(v)) v = ConfigurationManager.AppSettings[key];
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
        }

        public static bool IsSet(string key) => Get(key) != null;

        /// <summary>
        /// Settings are read on almost every request (crawler protection, email), so a slow or unreachable database must
        /// not hold the site up: the reload gives up after 3 seconds, and while one request reloads, the others keep
        /// using the last values instead of waiting.
        /// </summary>
        private static Dictionary<string, string> Load()
        {
            if (_cache != null && (DateTime.UtcNow - _loadedUtc).TotalSeconds < 60) return _cache;
            var stale = _cache;
            bool taken = false;
            if (stale != null)
            {
                System.Threading.Monitor.TryEnter(Lock, ref taken);
                if (!taken) return stale; // someone else is reloading: use the last values
            }
            else System.Threading.Monitor.Enter(Lock, ref taken);
            try
            {
                if (_cache != null && (DateTime.UtcNow - _loadedUtc).TotalSeconds < 60) return _cache;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string quick = ConnStr;
                    try { quick = new MySqlConnectionStringBuilder(ConnStr) { ConnectionTimeout = 3 }.ConnectionString; } catch { }
                    using (var c = new MySqlConnection(quick))
                    {
                        c.Open();
                        EnsureTable(c);
                        using (var cmd = new MySqlCommand("SELECT k, v FROM site_settings", c))
                        using (var r = cmd.ExecuteReader())
                            while (r.Read())
                            {
                                string k = r.GetString(0), v = r.IsDBNull(1) ? null : r.GetString(1);
                                if (v != null && SecretKeys.Contains(k)) v = Unprotect(v);
                                if (v != null) map[k] = v;
                            }
                    }
                }
                catch (Exception ex)
                {
                    // Database unreachable: keep the last good values (or none = Web.config only)
                    if (_cache != null) { _loadedUtc = DateTime.UtcNow; return _cache; }
                    try { SiteMailer.Log("Settings could not be loaded (using Web.config): " + ex.Message); } catch { }
                }
                _cache = map;
                _loadedUtc = DateTime.UtcNow;
                return _cache;
            }
            finally { if (taken) System.Threading.Monitor.Exit(Lock); }
        }

        /// <summary>Saves values (null or "" deletes the key, so Web.config applies again).</summary>
        public static void Save(IDictionary<string, string> values, string by)
        {
            using (var c = new MySqlConnection(ConnStr))
            {
                c.Open();
                EnsureTable(c);
                foreach (var kv in values)
                {
                    if (string.IsNullOrEmpty(kv.Value))
                    {
                        using (var d = new MySqlCommand("DELETE FROM site_settings WHERE k = @k", c))
                        {
                            d.Parameters.AddWithValue("@k", kv.Key);
                            d.ExecuteNonQuery();
                        }
                        continue;
                    }
                    string v = SecretKeys.Contains(kv.Key) ? Protect(kv.Value) : kv.Value;
                    using (var u = new MySqlCommand(@"INSERT INTO site_settings (k, v, updated_at, updated_by) VALUES (@k, @v, UTC_TIMESTAMP(), @by)
                                                      ON DUPLICATE KEY UPDATE v = VALUES(v), updated_at = VALUES(updated_at), updated_by = VALUES(updated_by)", c))
                    {
                        u.Parameters.AddWithValue("@k", kv.Key);
                        u.Parameters.AddWithValue("@v", v);
                        u.Parameters.AddWithValue("@by", by ?? "");
                        u.ExecuteNonQuery();
                    }
                }
            }
            lock (Lock) { _cache = null; _loadedUtc = DateTime.MinValue; } // reload on next read
        }

        public static void EnsureTable(MySqlConnection c)
        {
            if (_tableReady) return;
            using (var cmd = new MySqlCommand(@"CREATE TABLE IF NOT EXISTS site_settings (
                    k VARCHAR(80) NOT NULL PRIMARY KEY,
                    v TEXT NULL,
                    updated_at DATETIME NOT NULL,
                    updated_by VARCHAR(100) NULL
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4", c))
                cmd.ExecuteNonQuery();
            _tableReady = true;
        }

        private static string Protect(string plain)
        {
            byte[] p = MachineKey.Protect(Encoding.UTF8.GetBytes(plain), Purpose);
            return "enc:" + Convert.ToBase64String(p);
        }

        private static string Unprotect(string stored)
        {
            if (stored == null || !stored.StartsWith("enc:", StringComparison.Ordinal)) return stored;
            try { return Encoding.UTF8.GetString(MachineKey.Unprotect(Convert.FromBase64String(stored.Substring(4)), Purpose)); }
            catch { return null; } // machineKey changed: the password has to be entered again
        }
    }
}
