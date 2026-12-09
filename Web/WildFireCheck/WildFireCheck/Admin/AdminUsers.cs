using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Web;
using MySql.Data.MySqlClient;

namespace WildFireCheck
{
    /// <summary>
    /// Extra admin accounts (table admin_users). Owners manage them in /Admin → "Admin users".
    /// Passwords are never emailed: new admins and password resets get a one-time "set your password" link.
    /// Only a SHA-256 of that link's token is stored, and it expires.
    /// </summary>
    public static class AdminUsers
    {
        public static readonly string[] Roles = { "owner", "admin" };
        public const int InviteHours = 48;
        public const int ForgotHours = 1;

        private static string ConnStr => ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;
        private static volatile bool _tableReady;
        private static readonly Regex UserRx = new Regex(@"^[A-Za-z0-9._-]{3,40}$", RegexOptions.Compiled);
        private static readonly Regex EmailRx = new Regex(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$", RegexOptions.Compiled);

        public static MySqlConnection Open()
        {
            var c = new MySqlConnection(ConnStr);
            c.Open();
            if (!_tableReady) EnsureTable(c);
            return c;
        }

        public static void EnsureTable(MySqlConnection conn)
        {
            const string sql = @"CREATE TABLE IF NOT EXISTS admin_users (
                id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                username VARCHAR(60) NOT NULL,
                email VARCHAR(190) NOT NULL DEFAULT '',
                password_hash VARCHAR(200) NOT NULL DEFAULT '',
                role VARCHAR(20) NOT NULL DEFAULT 'admin',
                stamp VARCHAR(40) NOT NULL,
                disabled TINYINT(1) NOT NULL DEFAULT 0,
                reset_hash CHAR(64) NULL,
                reset_expires DATETIME NULL,
                created_at DATETIME NOT NULL,
                created_by VARCHAR(60) NULL,
                password_changed_at DATETIME NULL,
                last_login_at DATETIME NULL,
                last_login_ip VARCHAR(64) NULL,
                UNIQUE KEY ux_admin_users_username (username),
                KEY ix_admin_users_email (email),
                KEY ix_admin_users_reset (reset_hash)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";
            using (var cmd = new MySqlCommand(sql, conn)) cmd.ExecuteNonQuery();
            _tableReady = true;
        }

        // ---------- Validation ----------
        public static string CheckUsername(string u)
        {
            u = (u ?? "").Trim();
            if (!UserRx.IsMatch(u)) return "Usernames are 3–40 characters: letters, numbers, dot, dash or underscore.";
            if (AdminAuth.IsBuiltInName(u)) return "That username is used by the built-in account.";
            return null;
        }

        public static bool ValidEmail(string e) => !string.IsNullOrEmpty(e) && e.Length <= 190 && EmailRx.IsMatch(e);

        // ---------- Reads ----------
        public static AdminAccount Find(string username)
        {
            using (var c = Open()) return One(c, "SELECT * FROM admin_users WHERE username = @u", P("@u", (username ?? "").Trim()));
        }

        public static AdminAccount FindById(int id)
        {
            using (var c = Open()) return One(c, "SELECT * FROM admin_users WHERE id = @id", P("@id", id));
        }

        /// <summary>Username, or email if exactly one active admin uses it.</summary>
        public static AdminAccount FindByLogin(string login)
        {
            login = (login ?? "").Trim();
            using (var c = Open())
            {
                var a = One(c, "SELECT * FROM admin_users WHERE username = @u", P("@u", login));
                if (a != null || login.IndexOf('@') < 0) return a;
                using (var cmd = new MySqlCommand("SELECT * FROM admin_users WHERE email = @e AND disabled = 0 LIMIT 2", c))
                {
                    cmd.Parameters.Add(P("@e", login));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) return null;
                        var first = Map(r);
                        return r.Read() ? null : first; // ambiguous email -> must use username
                    }
                }
            }
        }

        public static List<Dictionary<string, object>> List()
        {
            var list = new List<Dictionary<string, object>>();
            using (var c = Open())
            using (var cmd = new MySqlCommand(@"SELECT id, username, email, role, disabled, created_at, created_by, password_changed_at,
                                                       last_login_at, last_login_ip, (password_hash = '') AS no_password,
                                                       (reset_expires IS NOT NULL AND reset_expires > UTC_TIMESTAMP()) AS link_active
                                                FROM admin_users ORDER BY username", c))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    var d = new Dictionary<string, object>();
                    for (int i = 0; i < r.FieldCount; i++)
                    {
                        object v = r.IsDBNull(i) ? null : r.GetValue(i);
                        if (v is DateTime) v = ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z";
                        d[r.GetName(i)] = v;
                    }
                    list.Add(d);
                }
            }
            return list;
        }

        // ---------- Writes ----------
        /// <summary>Creates an admin with no password and returns the one-time "set your password" token.</summary>
        public static string Create(string username, string email, string role, string createdBy, out int id)
        {
            string token = AdminAuth.RandomToken(32);
            using (var c = Open())
            {
                using (var cmd = new MySqlCommand(@"INSERT INTO admin_users (username, email, password_hash, role, stamp, created_at, created_by, reset_hash, reset_expires)
                                                    VALUES (@u, @e, '', @r, @s, UTC_TIMESTAMP(), @by, @h, DATE_ADD(UTC_TIMESTAMP(), INTERVAL @hrs HOUR))", c))
                {
                    cmd.Parameters.Add(P("@u", username.Trim()));
                    cmd.Parameters.Add(P("@e", (email ?? "").Trim()));
                    cmd.Parameters.Add(P("@r", role));
                    cmd.Parameters.Add(P("@s", NewStamp()));
                    cmd.Parameters.Add(P("@by", createdBy));
                    cmd.Parameters.Add(P("@h", AdminAuth.Sha256Hex(token)));
                    cmd.Parameters.Add(P("@hrs", InviteHours));
                    cmd.ExecuteNonQuery();
                    id = (int)cmd.LastInsertedId;
                }
            }
            return token;
        }

        /// <summary>
        /// Issues a new one-time link. With clearPassword (owner-initiated reset) the old password stops working
        /// and the person is signed out. "Forgot password" keeps the old password until the link is used,
        /// so nobody can lock an admin out just by requesting resets.
        /// </summary>
        public static string IssueReset(int id, int hours, bool clearPassword)
        {
            string token = AdminAuth.RandomToken(32);
            string sql = clearPassword
                ? "UPDATE admin_users SET reset_hash = @h, reset_expires = DATE_ADD(UTC_TIMESTAMP(), INTERVAL @hrs HOUR), password_hash = '', stamp = @s WHERE id = @id"
                : "UPDATE admin_users SET reset_hash = @h, reset_expires = DATE_ADD(UTC_TIMESTAMP(), INTERVAL @hrs HOUR) WHERE id = @id";
            using (var c = Open())
                Exec(c, sql, P("@h", AdminAuth.Sha256Hex(token)), P("@hrs", hours), P("@s", NewStamp()), P("@id", id));
            return token;
        }

        /// <summary>Returns the account for a valid, unexpired reset token (does not use it up).</summary>
        public static AdminAccount FindByResetToken(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length < 20 || token.Length > 100) return null;
            using (var c = Open())
                return One(c, "SELECT * FROM admin_users WHERE reset_hash = @h AND reset_expires > UTC_TIMESTAMP() AND disabled = 0",
                           P("@h", AdminAuth.Sha256Hex(token)));
        }

        /// <summary>Sets a new password, uses up any reset link and signs out all other sessions. Returns the new stamp.</summary>
        public static string SetPassword(int id, string newPassword)
        {
            string stamp = NewStamp();
            using (var c = Open())
                Exec(c, @"UPDATE admin_users SET password_hash = @p, stamp = @s, reset_hash = NULL, reset_expires = NULL,
                                 password_changed_at = UTC_TIMESTAMP() WHERE id = @id",
                     P("@p", AdminAuth.HashPassword(newPassword)), P("@s", stamp), P("@id", id));
            return stamp;
        }

        public static void Update(int id, string email, string role, bool disabled, bool rotateStamp)
        {
            using (var c = Open())
                Exec(c, "UPDATE admin_users SET email = @e, role = @r, disabled = @d" + (rotateStamp ? ", stamp = @s" : "") + " WHERE id = @id",
                     P("@e", email ?? ""), P("@r", role), P("@d", disabled ? 1 : 0), P("@s", NewStamp()), P("@id", id));
        }

        public static void SetEmail(int id, string email)
        {
            using (var c = Open()) Exec(c, "UPDATE admin_users SET email = @e WHERE id = @id", P("@e", email ?? ""), P("@id", id));
        }

        public static bool Delete(int id)
        {
            using (var c = Open()) return Exec(c, "DELETE FROM admin_users WHERE id = @id", P("@id", id)) > 0;
        }

        public static void RecordLogin(int id, string ip)
        {
            try
            {
                using (var c = Open())
                    Exec(c, "UPDATE admin_users SET last_login_at = UTC_TIMESTAMP(), last_login_ip = @ip WHERE id = @id", P("@ip", ip), P("@id", id));
            }
            catch { }
        }

        // ---------- Emails ----------
        public static string SetPasswordUrl(HttpRequest req, string token)
        {
            string host = req.Url.GetLeftPart(UriPartial.Authority);
            if (!req.IsLocal && host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) host = "https://" + host.Substring(7);
            return host + "/Admin/Login.aspx?reset=" + Uri.EscapeDataString(token);
        }

        /// <summary>Emails a set-password link. Returns false (with error) if sending failed.</summary>
        public static bool SendLink(AdminAccount acct, string url, string kind, out string error)
        {
            error = null;
            if (!ValidEmail(acct.Email)) { error = "No email address on this account."; return false; }

            string title, intro, hours;
            if (kind == "invite")
            {
                title = "You've been added as a WildFireCheck admin";
                intro = "An owner of WildFireCheck created an admin account for you. Choose your password to finish setting it up.";
                hours = InviteHours + " hours";
            }
            else if (kind == "forgot")
            {
                title = "Reset your WildFireCheck admin password";
                intro = "Someone (hopefully you) asked to reset the password for this admin account. If it wasn't you, ignore this email; your password stays the same.";
                hours = ForgotHours == 1 ? "1 hour" : ForgotHours + " hours";
            }
            else
            {
                title = "Your WildFireCheck admin password was reset";
                intro = "An owner of WildFireCheck reset the password on your admin account. Your old password no longer works. Choose a new one below.";
                hours = InviteHours + " hours";
            }

            string enc = HttpUtility.HtmlEncode(url);
            string inner =
                "<p style=\"margin:0 0 14px;font:15px/1.6 Arial,Helvetica,sans-serif;color:#30353b;\">" + HttpUtility.HtmlEncode(intro) + "</p>" +
                "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\">" + SiteMailer.Row("Username", acct.Username) + "</table>" +
                "<p style=\"margin:20px 0;\"><a href=\"" + enc + "\" style=\"display:inline-block;background:#ee5a2b;color:#fff;text-decoration:none;font:bold 15px Arial,Helvetica,sans-serif;padding:13px 22px;border-radius:10px;\">Set my password</a></p>" +
                "<p style=\"margin:0 0 8px;font:13px/1.6 Arial,Helvetica,sans-serif;color:#7a8089;\">This link works once and expires in " + hours + ". If the button doesn't work, copy this address into your browser:<br>" +
                "<span style=\"word-break:break-all;color:#30353b;\">" + enc + "</span></p>";
            string text = title + "\n\n" + intro + "\n\nUsername: " + acct.Username + "\nSet your password: " + url + "\n\nThis link works once and expires in " + hours + ".";
            return SiteMailer.TrySend(acct.Email, title, SiteMailer.Wrap(title, inner, "Set your admin password"), text, out error);
        }

        // ---------- Helpers ----------
        private static string NewStamp() => AdminAuth.RandomToken(15);

        private static AdminAccount One(MySqlConnection c, string sql, params MySqlParameter[] ps)
        {
            using (var cmd = new MySqlCommand(sql, c))
            {
                cmd.Parameters.AddRange(ps);
                using (var r = cmd.ExecuteReader()) return r.Read() ? Map(r) : null;
            }
        }

        private static AdminAccount Map(MySqlDataReader r)
        {
            return new AdminAccount
            {
                Id = Convert.ToInt32(r["id"]),
                Username = Convert.ToString(r["username"]),
                Email = Convert.ToString(r["email"]),
                Role = Convert.ToString(r["role"]) == "owner" ? "owner" : "admin",
                Disabled = Convert.ToInt32(r["disabled"]) != 0,
                Stamp = Convert.ToString(r["stamp"]),
                PasswordHash = Convert.ToString(r["password_hash"])
            };
        }

        private static MySqlParameter P(string n, object v) => new MySqlParameter(n, v ?? DBNull.Value);

        private static int Exec(MySqlConnection c, string sql, params MySqlParameter[] ps)
        {
            using (var cmd = new MySqlCommand(sql, c)) { cmd.Parameters.AddRange(ps); return cmd.ExecuteNonQuery(); }
        }
    }
}
