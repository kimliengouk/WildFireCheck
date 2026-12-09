using System;
using System.Collections.Generic;
using System.Configuration;
using System.Web.Hosting;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Phone notifications for new Community Chat messages (iPhone / Android apps).
    ///
    /// Rules (so a busy chat doesn't buzz phones all evening):
    ///   • Only members of the group, never the person who wrote the message.
    ///   • Only if that member left notifications ON for the group (the bell switch in the group; on by default).
    ///   • At most one notification per group every 15 minutes ("Canyon Box Park Neighbor: 3 new messages"),
    ///     unless the person has opened the chat since the last one.
    ///   • Nothing if the person has already read the new messages (website or app).
    /// Chat notifications use their own Android channel ("chat") so people can silence chat without silencing fire alerts.
    ///
    /// Read tracking: chat_members.last_read_id / last_read_at are updated whenever a member loads the group's messages.
    /// Columns added once to chat_members: notify, last_read_id, last_read_at, notified_at.
    /// </summary>
    public static class ChatNotifier
    {
        public const int QuietMinutes = 15;
        private static volatile bool _ready;
        private static DateTime _lastTryUtc = DateTime.MinValue;
        private static readonly object Lock = new object();

        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        /// <summary>Adds the notification/read columns to chat_members once. False if they can't be added (no ALTER permission).</summary>
        public static bool EnsureColumns(MySqlConnection c)
        {
            if (_ready) return true;
            lock (Lock)
            {
                if (_ready) return true;
                if ((DateTime.UtcNow - _lastTryUtc).TotalMinutes < 5) return false; // don't retry a failing ALTER on every request
                _lastTryUtc = DateTime.UtcNow;
                try
                {
                    using (var chk = new MySqlCommand(@"SELECT COUNT(*) FROM information_schema.COLUMNS
                                                       WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'chat_members' AND COLUMN_NAME = 'last_read_id'", c))
                    {
                        if (Convert.ToInt32(chk.ExecuteScalar()) == 0)
                        {
                            using (var alter = new MySqlCommand(@"ALTER TABLE chat_members ADD COLUMN notify TINYINT NOT NULL DEFAULT 1,
                                    ADD COLUMN last_read_id BIGINT NOT NULL DEFAULT 0, ADD COLUMN last_read_at DATETIME NULL, ADD COLUMN notified_at DATETIME NULL", c))
                                alter.ExecuteNonQuery();
                            // Existing members: everything already posted counts as read (no flood of old "unread" messages)
                            using (var fill = new MySqlCommand(@"UPDATE chat_members m SET m.last_read_id =
                                    IFNULL((SELECT MAX(x.id) FROM chat_messages x WHERE x.group_id = m.group_id), 0)", c) { CommandTimeout = 120 })
                                fill.ExecuteNonQuery();
                        }
                    }
                    _ready = true;
                }
                catch (Exception ex) { AdminAuth.Log("Chat notifications: couldn't add columns to chat_members: " + ex.Message); }
                return _ready;
            }
        }

        /// <summary>The member has seen everything in this group (called when they load its messages).</summary>
        public static void MarkRead(MySqlConnection c, long groupId, int userId)
        {
            if (!EnsureColumns(c)) return;
            using (var cmd = new MySqlCommand(@"UPDATE chat_members SET last_read_id = @max, last_read_at = UTC_TIMESTAMP()
                                               WHERE group_id = @g AND user_id = @u AND removed = 0 AND last_read_id < @max", c))
            {
                long max;
                using (var q = new MySqlCommand("SELECT IFNULL(MAX(id), 0) FROM chat_messages WHERE group_id = @g", c))
                {
                    q.Parameters.AddWithValue("@g", groupId);
                    max = Convert.ToInt64(q.ExecuteScalar());
                }
                if (max == 0) return;
                cmd.Parameters.AddWithValue("@max", max);
                cmd.Parameters.AddWithValue("@g", groupId);
                cmd.Parameters.AddWithValue("@u", userId);
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>Unread chat messages across all the groups this person joined (Chat tab badge).</summary>
        public static int UnreadTotal(MySqlConnection c, int userId)
        {
            if (!EnsureColumns(c)) return 0;
            using (var cmd = new MySqlCommand(@"SELECT COUNT(*) FROM chat_messages x
                    JOIN chat_members m ON m.group_id = x.group_id AND m.user_id = @u AND m.removed = 0
                    JOIN chat_groups g ON g.id = x.group_id AND g.deleted = 0 AND g.hidden = 0
                    WHERE x.id > m.last_read_id AND x.user_id <> @u AND x.deleted = 0 AND x.hidden = 0", c))
            {
                cmd.Parameters.AddWithValue("@u", userId);
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        /// <summary>SQL for a per-group "unread" column (use inside SELECT … FROM chat_groups g; needs @me).</summary>
        public const string UnreadColumnSql = @"(SELECT COUNT(*) FROM chat_messages x JOIN chat_members m3 ON m3.group_id = x.group_id AND m3.user_id = @me AND m3.removed = 0
                    WHERE x.group_id = g.id AND x.id > m3.last_read_id AND x.user_id <> @me AND x.deleted = 0 AND x.hidden = 0)";

        /// <summary>Turns this person's notifications for one group on or off. Returns false if they aren't a member.</summary>
        public static bool SetNotify(MySqlConnection c, long groupId, int userId, bool on)
        {
            if (!EnsureColumns(c)) throw new InvalidOperationException("Notification settings aren't available yet.");
            using (var cmd = new MySqlCommand("UPDATE chat_members SET notify = @n WHERE group_id = @g AND user_id = @u AND removed = 0", c))
            {
                cmd.Parameters.AddWithValue("@n", on ? 1 : 0);
                cmd.Parameters.AddWithValue("@g", groupId);
                cmd.Parameters.AddWithValue("@u", userId);
                // MySQL reports 0 changed rows when the value is already the same, so check membership separately
                cmd.ExecuteNonQuery();
            }
            using (var q = new MySqlCommand("SELECT COUNT(*) FROM chat_members WHERE group_id = @g AND user_id = @u AND removed = 0", c))
            {
                q.Parameters.AddWithValue("@g", groupId);
                q.Parameters.AddWithValue("@u", userId);
                return Convert.ToInt32(q.ExecuteScalar()) > 0;
            }
        }

        /// <summary>null when the person isn't a member (or the columns aren't there).</summary>
        public static bool? GetNotify(MySqlConnection c, long groupId, int userId)
        {
            if (!EnsureColumns(c)) return null;
            using (var q = new MySqlCommand("SELECT notify FROM chat_members WHERE group_id = @g AND user_id = @u AND removed = 0", c))
            {
                q.Parameters.AddWithValue("@g", groupId);
                q.Parameters.AddWithValue("@u", userId);
                object v = q.ExecuteScalar();
                return v == null || v == DBNull.Value ? (bool?)null : Convert.ToInt32(v) != 0;
            }
        }

        // ------------------------------------------------------------------ sending
        /// <summary>Called after a message is saved. Sends in the background so posting stays fast. Never throws.</summary>
        /// <param name="media">null, "photo", "gif" or "video"</param>
        public static void QueueNewMessage(long groupId, int senderId, string senderName, string body, string media)
        {
            try
            {
                if (!PushNotifier.Enabled) return;
                HostingEnvironment.QueueBackgroundWorkItem(ct => Send(groupId, senderId, senderName, body, media));
            }
            catch (Exception ex) { PushNotifier.Log("Chat notify queue: " + ex.Message); }
        }

        private static void Send(long groupId, int senderId, string senderName, string body, string media)
        {
            try
            {
                string slug, groupName;
                var targets = new List<Tuple<int, string, int>>(); // user id, email, unread in this group
                using (var c = new MySqlConnection(ConnStr))
                {
                    c.Open();
                    if (!EnsureColumns(c)) return;
                    using (var q = new MySqlCommand("SELECT slug, name FROM chat_groups WHERE id = @g AND deleted = 0 AND hidden = 0", c))
                    {
                        q.Parameters.AddWithValue("@g", groupId);
                        using (var r = q.ExecuteReader())
                        {
                            if (!r.Read()) return;
                            slug = r["slug"].ToString();
                            groupName = r["name"].ToString();
                        }
                    }

                    var candidates = new List<Tuple<int, string, long>>();
                    using (var q = new MySqlCommand(@"SELECT m.user_id, u.email, m.last_read_id FROM chat_members m JOIN chat_users u ON u.id = m.user_id
                            WHERE m.group_id = @g AND m.removed = 0 AND m.notify = 1 AND m.user_id <> @s AND u.banned = 0
                              AND EXISTS (SELECT 1 FROM app_devices d WHERE d.user_id = m.user_id)
                              AND (m.notified_at IS NULL OR m.notified_at < DATE_SUB(UTC_TIMESTAMP(), INTERVAL " + QuietMinutes + @" MINUTE)
                                   OR (m.last_read_at IS NOT NULL AND m.last_read_at >= m.notified_at))
                            LIMIT 1000", c))
                    {
                        q.Parameters.AddWithValue("@g", groupId);
                        q.Parameters.AddWithValue("@s", senderId);
                        using (var r = q.ExecuteReader())
                            while (r.Read()) candidates.Add(Tuple.Create(Convert.ToInt32(r["user_id"]), r["email"].ToString(), Convert.ToInt64(r["last_read_id"])));
                    }

                    foreach (var m in candidates)
                    {
                        int unread;
                        using (var q = new MySqlCommand(@"SELECT COUNT(*) FROM chat_messages WHERE group_id = @g AND id > @last AND user_id <> @u AND deleted = 0 AND hidden = 0", c))
                        {
                            q.Parameters.AddWithValue("@g", groupId);
                            q.Parameters.AddWithValue("@last", m.Item3);
                            q.Parameters.AddWithValue("@u", m.Item1);
                            unread = Convert.ToInt32(q.ExecuteScalar());
                        }
                        if (unread == 0) continue; // already read it (e.g. has the chat open)
                        // Claim the slot first, so two messages posted at the same moment send only one notification
                        using (var u = new MySqlCommand(@"UPDATE chat_members SET notified_at = UTC_TIMESTAMP()
                                WHERE group_id = @g AND user_id = @u
                                  AND (notified_at IS NULL OR notified_at < DATE_SUB(UTC_TIMESTAMP(), INTERVAL " + QuietMinutes + @" MINUTE)
                                       OR (last_read_at IS NOT NULL AND last_read_at >= notified_at))", c))
                        {
                            u.Parameters.AddWithValue("@g", groupId);
                            u.Parameters.AddWithValue("@u", m.Item1);
                            if (u.ExecuteNonQuery() == 0) continue;
                        }
                        targets.Add(Tuple.Create(m.Item1, m.Item2, unread));
                    }
                }

                string who = string.IsNullOrWhiteSpace(senderName) ? "A neighbor" : senderName.Trim();
                string text = (body ?? "").Replace("\n", " ").Trim();
                string label = media == "voice" ? "🎤 Voice message" : media == "video" ? "🎬 Video" : media == "gif" ? "GIF" : media != null ? "📷 Photo" : null;
                if (text.Length == 0 && label != null) text = label;
                else if (label != null) text = (media == "voice" ? "🎤 " : media == "video" ? "🎬 " : media == "gif" ? "GIF · " : "📷 ") + text;
                if (text.Length > 120) text = text.Substring(0, 117) + "…";

                foreach (var t in targets)
                {
                    string line = t.Item3 > 1 ? t.Item3 + " new messages · " + who + ": " + text : who + ": " + text;
                    PushNotifier.SendToUser(t.Item1, t.Item2, groupName, line,
                        new Dictionary<string, string> { { "type", "chat" }, { "group", slug }, { "name", groupName } },
                        "chat", "chat-" + slug);
                }
            }
            catch (Exception ex) { PushNotifier.Log("Chat notify ERROR (group " + groupId + "): " + ex.Message); }
        }
    }
}
