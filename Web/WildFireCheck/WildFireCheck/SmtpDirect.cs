using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Web;

namespace WildFireCheck
{
    /// <summary>
    /// Sends one email with the site's own SMTP conversation: EHLO, STARTTLS, AUTH (PLAIN or LOGIN), MAIL, RCPT, DATA.
    ///
    /// Why: .NET's SmtpClient can't log in with AUTH PLAIN, and when its login fails or isn't possible it carries on
    /// WITHOUT logging in. The server then answers "Authentication is required for relay", which hides the real cause.
    /// Here every step either succeeds or fails with the server's own words (passwords are never logged).
    ///
    /// The message itself is still built by System.Net.Mail (written to a temporary .eml file in App_Data and read back),
    /// so headers, encodings and HTML/text parts are exactly as before.
    /// Set Smtp:Client to "builtin" (Web.config or Admin → Settings) to go back to SmtpClient.
    /// </summary>
    internal static class SmtpDirect
    {
        public static void Send(MailMessage mail, string host, int port, string user, string password, bool startTls,
                                RemoteCertificateValidationCallback validate)
        {
            byte[] mime = ToMime(mail);
            var recipients = mail.To.Concat(mail.CC).Concat(mail.Bcc).Select(a => a.Address).ToList();
            string offered = "", loggedIn = "no";

            using (var tcp = new TcpClient())
            {
                var ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(20)))
                    throw new SmtpException("Couldn't connect to " + host + ":" + port + " (no answer within 20 seconds).");
                tcp.EndConnect(ar);
                tcp.ReceiveTimeout = 30000;
                tcp.SendTimeout = 30000;

                Stream s = tcp.GetStream();
                try
                {
                    Reply(s, null, null, 220);
                    const string helo = "EHLO wildfirecheck.com";
                    var caps = Reply(s, helo, helo, 250);

                    if (startTls)
                    {
                        if (!caps.Any(l => Text(l).Equals("STARTTLS", StringComparison.OrdinalIgnoreCase)))
                            throw new SmtpException("The mail server doesn't offer STARTTLS (secure connection) on port " + port + ".");
                        Reply(s, "STARTTLS", "STARTTLS", 220);
                        var ssl = new SslStream(s, false, validate);
                        ssl.AuthenticateAsClient(host);
                        s = ssl;
                        caps = Reply(s, helo, helo, 250);
                    }

                    offered = string.Join(" ", caps.Select(Text)
                        .Where(t => t.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase))
                        .Select(t => t.Substring(4).TrimStart('=', ' '))).ToUpperInvariant().Trim();

                    if (!string.IsNullOrEmpty(user))
                    {
                        loggedIn = Login(s, offered, user, password ?? "");
                    }

                    try
                    {
                        Reply(s, "MAIL FROM:<" + mail.From.Address + ">", "MAIL FROM", 250);
                        foreach (var r in recipients) Reply(s, "RCPT TO:<" + r + ">", "RCPT TO " + r, 250, 251);
                        Reply(s, "DATA", "DATA", 354);
                        WriteData(s, mime);
                        Reply(s, null, "message", 250);
                    }
                    catch (SmtpException ex)
                    {
                        throw new SmtpException(ex.Message + " [server offers login: " + (offered.Length == 0 ? "none" : offered) + "; logged in: " + loggedIn + "]");
                    }
                    try { Write(s, "QUIT"); } catch { }
                }
                finally { s.Dispose(); }
            }
        }

        /// <summary>Logs in with PLAIN or LOGIN. Returns the method used.</summary>
        private static string Login(Stream s, string offered, string user, string password)
        {
            var methods = offered.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (methods.Length == 0)
                throw new SmtpException("The mail server didn't offer a login after the secure connection was set up (no AUTH in its reply), so it can't send to outside addresses. " +
                                        "Check the mail server name, port 587 and that SSL is on.");
            try
            {
                if (methods.Contains("PLAIN"))
                {
                    Reply(s, "AUTH PLAIN " + B64("\0" + user + "\0" + password), "login (AUTH PLAIN)", 235);
                    return "yes (PLAIN)";
                }
                if (methods.Contains("LOGIN"))
                {
                    Reply(s, "AUTH LOGIN", "login (AUTH LOGIN)", 334);
                    Reply(s, B64(user), "login user name", 334);
                    Reply(s, B64(password), "login password", 235);
                    return "yes (LOGIN)";
                }
            }
            catch (SmtpException ex)
            {
                throw new SmtpException("The mail server rejected the login for " + user + ". Check this mailbox's password (try it in webmail) and enter it again in Admin → Settings. Server said: " + ex.Message);
            }
            throw new SmtpException("The mail server only offers these login methods: " + offered + " (the site supports PLAIN and LOGIN).");
        }

        // ---------------------------------------------------------------- SMTP plumbing

        /// <summary>Sends a command (unless null) and reads the reply; throws unless the reply code is one of <paramref name="ok"/>.</summary>
        private static List<string> Reply(Stream s, string command, string step, params int[] ok)
        {
            if (command != null) Write(s, command);
            var lines = new List<string>();
            while (true)
            {
                string line = ReadLine(s);
                if (line == null) throw new SmtpException("The mail server closed the connection" + (step == null ? "" : " at " + step) + ".");
                lines.Add(line);
                if (line.Length < 4 || line[3] != '-') break;
            }
            int code;
            if (!int.TryParse(lines[0].Length >= 3 ? lines[0].Substring(0, 3) : "", out code) || !ok.Contains(code))
                throw new SmtpException((step == null ? "Mail server" : "Mail server refused " + step) + ": " + string.Join(" ", lines).Trim());
            return lines;
        }

        /// <summary>Text of a reply line without the "250-" / "250 " prefix.</summary>
        private static string Text(string line) => line.Length > 4 ? line.Substring(4).Trim() : "";

        private static void Write(Stream s, string line)
        {
            var b = Encoding.ASCII.GetBytes(line + "\r\n");
            s.Write(b, 0, b.Length);
            s.Flush();
        }

        // Byte by byte on purpose: nothing may be read ahead before the switch to TLS.
        private static string ReadLine(Stream s)
        {
            var sb = new StringBuilder();
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0) return sb.Length == 0 ? null : sb.ToString();
                if (b == '\n') return sb.ToString().TrimEnd('\r');
                sb.Append((char)b);
                if (sb.Length > 4000) return sb.ToString();
            }
        }

        /// <summary>Message body with dot-stuffing (a line starting with "." gets a second "."), then the end marker.</summary>
        private static void WriteData(Stream s, byte[] mime)
        {
            using (var ms = new MemoryStream(mime.Length + 1024))
            {
                bool lineStart = true;
                foreach (byte b in mime)
                {
                    if (lineStart && b == (byte)'.') ms.WriteByte((byte)'.');
                    ms.WriteByte(b);
                    lineStart = b == (byte)'\n';
                }
                if (!lineStart) { ms.WriteByte((byte)'\r'); ms.WriteByte((byte)'\n'); }
                ms.Write(new[] { (byte)'.', (byte)'\r', (byte)'\n' }, 0, 3);
                var all = ms.ToArray();
                s.Write(all, 0, all.Length);
                s.Flush();
            }
        }

        private static string B64(string v) => Convert.ToBase64String(Encoding.UTF8.GetBytes(v));

        /// <summary>The message as System.Net.Mail would send it (written to a temporary pickup folder and read back).</summary>
        private static byte[] ToMime(MailMessage mail)
        {
            string dir = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "mailtmp", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (var pick = new SmtpClient("localhost"))
                {
                    pick.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
                    pick.PickupDirectoryLocation = dir;
                    pick.Send(mail);
                }
                string file = Directory.GetFiles(dir).First();
                byte[] bytes = File.ReadAllBytes(file);

                // The pickup format starts with X-Sender: / X-Receiver: lines for the local mail service: drop them.
                int pos = 0;
                while (StartsWith(bytes, pos, "X-Sender:") || StartsWith(bytes, pos, "X-Receiver:"))
                {
                    int nl = Array.IndexOf(bytes, (byte)'\n', pos);
                    if (nl < 0) break;
                    pos = nl + 1;
                }
                var result = new byte[bytes.Length - pos];
                Buffer.BlockCopy(bytes, pos, result, 0, result.Length);
                return result;
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static bool StartsWith(byte[] data, int pos, string prefix)
        {
            if (pos + prefix.Length > data.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (char.ToLowerInvariant((char)data[pos + i]) != char.ToLowerInvariant(prefix[i])) return false;
            return true;
        }
    }
}
