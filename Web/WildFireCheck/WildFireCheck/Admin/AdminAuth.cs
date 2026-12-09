using System;
using System.Collections.Concurrent;
using System.Configuration;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Web;
using System.Web.Caching;
using System.Web.Security;

namespace WildFireCheck
{
    /// <summary>One admin login: either the built-in Web.config account or a row in admin_users.</summary>
    public class AdminAccount
    {
        public int Id;               // 0 = built-in account
        public string Username = "";
        public string Email = "";
        public string Role = "admin"; // "owner" (can manage admins) or "admin"
        public bool Disabled;
        public string Stamp = "";    // changes on password change/reset/role change -> old sessions are signed out
        public string PasswordHash = "";
        public bool IsBuiltIn => Id == 0;
        public bool IsOwner => Role == "owner";
    }

    /// <summary>
    /// Admin login helpers.
    ///  • Built-in owner account (break-glass): Web.config appSettings AdminUsername + AdminPasswordHash.
    ///    Its hash is created on /Admin/Login.aspx (setup mode). It always works, even if the database is down.
    ///  • Extra admins: MySQL table admin_users, managed by owners in /Admin → "Admin users" (see AdminUsers.cs).
    /// The sign-in cookie carries the account's "stamp"; every request re-checks it (Global.asax → Validate),
    /// so resetting a password, changing a role, disabling or deleting an account signs that person out at once.
    /// Failed logins are rate-limited per IP and per username (5 attempts, then a 15-minute lockout).
    /// </summary>
    public static class AdminAuth
    {
        private const int Iterations = 150000;
        private const int MaxFailures = 5;
        private static readonly TimeSpan LockoutTime = TimeSpan.FromMinutes(15);
        private const string ItemKey = "wfc.admin";

        private class Attempts { public int Failures; public DateTime FirstUtc; public DateTime LockedUntilUtc; }
        private static readonly ConcurrentDictionary<string, Attempts> _attempts = new ConcurrentDictionary<string, Attempts>();

        // Used when a username doesn't exist, so a wrong username takes as long as a wrong password.
        private static readonly Lazy<string> DummyHash = new Lazy<string>(() => HashPassword(Guid.NewGuid().ToString()));

        // ---------- Built-in account (Web.config) ----------
        public static string Username
        {
            get
            {
                string u = ConfigurationManager.AppSettings["AdminUsername"];
                return string.IsNullOrWhiteSpace(u) ? "admin" : u.Trim();
            }
        }

        public static string PasswordHash => (ConfigurationManager.AppSettings["AdminPasswordHash"] ?? "").Trim();

        public static bool IsConfigured => PasswordHash.StartsWith("pbkdf2$", StringComparison.Ordinal);

        public static bool IsBuiltInName(string name) =>
            string.Equals((name ?? "").Trim(), Username, StringComparison.OrdinalIgnoreCase);

        private static AdminAccount BuiltIn()
        {
            return new AdminAccount
            {
                Id = 0,
                Username = Username,
                Email = SiteMailer.OwnerAddress,
                Role = "owner",
                PasswordHash = PasswordHash,
                Stamp = "b" + Sha256Hex(PasswordHash).Substring(0, 20) // changes when the Web.config hash changes
            };
        }

        // ---------- Password policy ----------
        /// <summary>Returns an error message, or null if the password is acceptable.</summary>
        public static string CheckPolicy(string password, string username)
        {
            password = password ?? "";
            if (password.Length < 12) return "Use at least 12 characters.";
            if (password.Length > 200) return "That password is too long.";
            if (!string.IsNullOrEmpty(username) && password.IndexOf(username, StringComparison.OrdinalIgnoreCase) >= 0)
                return "The password can't contain the username.";
            return null;
        }

        // ---------- Hashing ----------
        public static string HashPassword(string password)
        {
            byte[] salt = new byte[16];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(salt);
            byte[] hash;
            using (var kdf = new Rfc2898DeriveBytes(password, salt, Iterations)) hash = kdf.GetBytes(32);
            return "pbkdf2$" + Iterations + "$" + Convert.ToBase64String(salt) + "$" + Convert.ToBase64String(hash);
        }

        public static bool VerifyPassword(string password, string stored)
        {
            try
            {
                var parts = (stored ?? "").Split('$');
                if (parts.Length != 4 || parts[0] != "pbkdf2") return false;
                int iter = int.Parse(parts[1]);
                byte[] salt = Convert.FromBase64String(parts[2]);
                byte[] expected = Convert.FromBase64String(parts[3]);
                byte[] actual;
                using (var kdf = new Rfc2898DeriveBytes(password ?? "", salt, iter)) actual = kdf.GetBytes(expected.Length);
                return FixedTimeEquals(actual, expected);
            }
            catch { return false; }
        }

        /// <summary>Checks a username (or email, for database admins) and password. Returns the account, or null.</summary>
        public static AdminAccount Authenticate(string login, string password)
        {
            login = (login ?? "").Trim();
            if (login.Length == 0 || login.Length > 190) { VerifyPassword(password, DummyHash.Value); return null; }

            // 1) Built-in account
            if (IsBuiltInName(login))
            {
                if (!IsConfigured) { VerifyPassword(password, DummyHash.Value); return null; }
                return VerifyPassword(password, PasswordHash) ? BuiltIn() : null;
            }

            // 2) Database admins
            AdminAccount acct = null;
            try { acct = AdminUsers.FindByLogin(login); }
            catch (Exception ex) { Log("Login lookup failed (database): " + ex.Message); }

            if (acct == null || acct.Disabled || string.IsNullOrEmpty(acct.PasswordHash))
            {
                VerifyPassword(password, DummyHash.Value);
                return null;
            }
            return VerifyPassword(password, acct.PasswordHash) ? acct : null;
        }

        // ---------- Sign in / session check ----------
        public static void SignIn(HttpContext ctx, AdminAccount acct)
        {
            var now = DateTime.Now;
            var ticket = new FormsAuthenticationTicket(2, acct.Username, now, now.Add(FormsAuthentication.Timeout), false, acct.Stamp, FormsAuthentication.FormsCookiePath);
            var cookie = new HttpCookie(FormsAuthentication.FormsCookieName, FormsAuthentication.Encrypt(ticket))
            {
                HttpOnly = true,
                Path = FormsAuthentication.FormsCookiePath,
                Secure = FormsAuthentication.RequireSSL || ctx.Request.IsSecureConnection
            };
            ctx.Response.Cookies.Set(cookie);
            Forget(acct.Username);
        }

        /// <summary>
        /// Called from Global.asax PostAuthenticateRequest. If the cookie's account no longer exists, is disabled,
        /// or its password/role changed since sign-in, the request is treated as signed out.
        /// </summary>
        public static void Validate(HttpContext ctx)
        {
            var id = ctx.User == null ? null : ctx.User.Identity as FormsIdentity;
            if (id == null || !id.IsAuthenticated) return;

            var acct = Lookup(id.Name);
            if (acct == null || acct.Disabled || !string.Equals(acct.Stamp, id.Ticket.UserData, StringComparison.Ordinal))
            {
                ctx.User = new GenericPrincipal(new GenericIdentity(""), new string[0]);
                var gone = new HttpCookie(FormsAuthentication.FormsCookieName, "") { Expires = DateTime.UtcNow.AddDays(-1), Path = FormsAuthentication.FormsCookiePath, HttpOnly = true };
                ctx.Response.Cookies.Set(gone);
                return;
            }
            ctx.Items[ItemKey] = acct;
        }

        /// <summary>The signed-in admin for this request (null if not signed in).</summary>
        public static AdminAccount Current(HttpContext ctx)
        {
            if (ctx == null || ctx.User == null || !ctx.User.Identity.IsAuthenticated) return null;
            return ctx.Items[ItemKey] as AdminAccount ?? Lookup(ctx.User.Identity.Name);
        }

        /// <summary>Finds an account by username. Database rows are cached for 30 seconds.</summary>
        public static AdminAccount Lookup(string username)
        {
            if (string.IsNullOrEmpty(username)) return null;
            if (IsBuiltInName(username)) return IsConfigured ? BuiltIn() : null;

            string key = CacheKey(username);
            var cached = HttpRuntime.Cache[key] as AdminAccount;
            if (cached != null) return cached;
            try
            {
                var acct = AdminUsers.Find(username);
                if (acct != null)
                    HttpRuntime.Cache.Insert(key, acct, null, DateTime.UtcNow.AddSeconds(30), Cache.NoSlidingExpiration);
                return acct;
            }
            catch (Exception ex)
            {
                Log("Session check failed (database): " + ex.Message);
                return null;
            }
        }

        public static void Forget(string username) { if (!string.IsNullOrEmpty(username)) HttpRuntime.Cache.Remove(CacheKey(username)); }
        private static string CacheKey(string u) => "wfc.adm:" + u.Trim().ToLowerInvariant();

        // ---------- Rate limiting (per IP and per username) ----------
        public static bool IsLockedOut(string ip, string login, out int minutesLeft)
        {
            int a, b;
            bool l1 = Locked("ip:" + ip, out a), l2 = Locked("u:" + (login ?? "").Trim().ToLowerInvariant(), out b);
            minutesLeft = Math.Max(a, b);
            return l1 || l2;
        }

        public static bool IsLockedOut(string ip, out int minutesLeft) => Locked("ip:" + ip, out minutesLeft);

        private static bool Locked(string key, out int minutesLeft)
        {
            minutesLeft = 0;
            Attempts a;
            if (!_attempts.TryGetValue(key, out a)) return false;
            if (a.LockedUntilUtc > DateTime.UtcNow)
            {
                minutesLeft = (int)Math.Ceiling((a.LockedUntilUtc - DateTime.UtcNow).TotalMinutes);
                return true;
            }
            return false;
        }

        public static void RegisterFailure(string ip, string login = null)
        {
            Fail("ip:" + ip);
            if (!string.IsNullOrWhiteSpace(login)) Fail("u:" + login.Trim().ToLowerInvariant());
        }

        private static void Fail(string key)
        {
            var now = DateTime.UtcNow;
            var a = _attempts.GetOrAdd(key, k => new Attempts { FirstUtc = now });
            lock (a)
            {
                if (now - a.FirstUtc > LockoutTime) { a.Failures = 0; a.FirstUtc = now; }
                a.Failures++;
                if (a.Failures >= MaxFailures) { a.LockedUntilUtc = now + LockoutTime; a.Failures = 0; a.FirstUtc = now; }
            }
        }

        public static void RegisterSuccess(string ip, string login = null)
        {
            Attempts gone;
            _attempts.TryRemove("ip:" + ip, out gone);
            if (!string.IsNullOrWhiteSpace(login)) _attempts.TryRemove("u:" + login.Trim().ToLowerInvariant(), out gone);
        }

        // ---------- Helpers ----------
        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null) return false;
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public static string Sha256Hex(string s)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
                var sb = new StringBuilder(bytes.Length * 2);
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string RandomToken(int bytes)
        {
            var buf = new byte[bytes];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(buf);
            return Convert.ToBase64String(buf).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        // ---------- Audit log (App_Data is never served to the web) ----------
        public static void Log(string message)
        {
            try
            {
                string path = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "admin_log.txt");
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
            }
            catch { }
        }
    }
}
