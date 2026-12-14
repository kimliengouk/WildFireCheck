using System;
using System.Configuration;
using System.Threading;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Daily clean-up that keeps the promises made in privacy-policy.html:
    ///  • visit statistics (site_visits) older than 13 months are deleted
    ///  • email delivery records (email_log: sent / opened / clicked) older than 13 months are deleted
    ///  • text of deleted community messages is erased 30 days after deletion
    ///  • expired community sign-in sessions and stale admin password links are removed
    ///  • Subscribers → Rules: pending sign-ups move to Unconfirmed, and are deleted after 12 months (SubscriberRules.cs)
    /// Runs 10 minutes after start-up, then every 24 hours. Each step is independent; a missing table is skipped.
    /// </summary>
    public static class DataRetention
    {
        private static Timer _timer; // static field so it isn't garbage collected
        private static int _running;

        public static void Start()
        {
            if (_timer != null) return;
            _timer = new Timer(_ => Run(), null, TimeSpan.FromMinutes(10), TimeSpan.FromHours(24));
        }

        public static void Run()
        {
            if (Interlocked.Exchange(ref _running, 1) == 1) return;
            try
            {
                var cs = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"];
                if (cs == null) return;
                using (var conn = new MySqlConnection(cs.ConnectionString))
                {
                    conn.Open();
                    Step(conn, "visits", "DELETE FROM site_visits WHERE visit_time < DATE_SUB(UTC_TIMESTAMP(), INTERVAL 13 MONTH)");
                    Step(conn, "email log", "DELETE FROM email_log WHERE sent_at < DATE_SUB(UTC_TIMESTAMP(), INTERVAL 13 MONTH)");
                    try { SubscriberRules.RunScheduled(conn); } catch (Exception ex) { AdminAuth.Log("Subscriber rule (daily): " + ex.Message); }
                    Step(conn, "removal list", "DELETE FROM subscriber_removals WHERE removed_at < DATE_SUB(UTC_TIMESTAMP(), INTERVAL 12 MONTH)");
                    Step(conn, "deleted messages", "UPDATE chat_messages SET body = '' WHERE deleted = 1 AND body <> '' AND deleted_at < DATE_SUB(UTC_TIMESTAMP(), INTERVAL 30 DAY)");
                    Step(conn, "chat sessions", "DELETE FROM chat_sessions WHERE expires_at < UTC_TIMESTAMP()");
                    Step(conn, "admin links", "UPDATE admin_users SET reset_hash = NULL, reset_expires = NULL WHERE reset_expires IS NOT NULL AND reset_expires < DATE_SUB(UTC_TIMESTAMP(), INTERVAL 7 DAY)");
                }
            }
            catch (Exception ex) { AdminAuth.Log("Data retention: " + ex.Message); }
            finally { Interlocked.Exchange(ref _running, 0); }
        }

        private static void Step(MySqlConnection conn, string name, string sql)
        {
            try
            {
                using (var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 120 })
                {
                    int n = cmd.ExecuteNonQuery();
                    if (n > 0) AdminAuth.Log("Data retention: " + name + " – " + n + " row(s) cleaned");
                }
            }
            catch (MySqlException ex) when (ex.Number == 1146) { /* table doesn't exist yet */ }
            catch (Exception ex) { AdminAuth.Log("Data retention (" + name + "): " + ex.Message); }
        }
    }
}
