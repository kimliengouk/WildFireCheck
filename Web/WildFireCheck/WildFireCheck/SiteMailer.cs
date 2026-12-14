using System;
using System.Configuration;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Web;

namespace WildFireCheck
{
    /// <summary>
    /// The ONE place that sends email (alerts, verification codes, chat codes, install requests).
    ///
    /// Settings (Web.config appSettings; defaults match the old hard-coded values):
    ///   Smtp:Host, Smtp:Port, Smtp:User, Smtp:Password, Smtp:EnableSsl, Smtp:From
    ///   Smtp:AllowCertNameMismatch  (default true) – shared hosts often present a certificate issued for the
    ///       server's own name (e.g. gator1234.hostgator.com) instead of mail.yourdomain.com. When true, a certificate
    ///       that is otherwise valid (trusted chain, not expired) is accepted even if the NAME differs — for the SMTP
    ///       connection only. The real certificate name is written to App_Data/smtp_error.log: put that name in
    ///       Smtp:Host and set this to false for full checking.
    /// Failures are logged with full details to App_Data/smtp_error.log.
    /// </summary>
    public static class SiteMailer
    {
        // Admin → Settings wins over Web.config (SiteSettings.cs)
        private static string S(string key, string fallback) => SiteSettings.GetOrConfig(key, fallback);

        public static string Host => S("Smtp:Host", "mail.wildfirecheck.com");
        public static int Port { get { int p; return int.TryParse(S("Smtp:Port", "587"), out p) ? p : 587; } }
        private static string User => S("Smtp:User", "info@wildfirecheck.com");
        private static string Password => S("Smtp:Password", "");
        private static bool EnableSsl => !"false".Equals(S("Smtp:EnableSsl", "true"), StringComparison.OrdinalIgnoreCase);
        /// <summary>"direct" (default): the site's own SMTP login (SmtpDirect.cs). "builtin": .NET SmtpClient.</summary>
        private static bool UseBuiltIn => "builtin".Equals(S("Smtp:Client", "direct"), StringComparison.OrdinalIgnoreCase);
        private static bool AllowNameMismatch => !"false".Equals(S("Smtp:AllowCertNameMismatch", "true"), StringComparison.OrdinalIgnoreCase);

        public static string FromAddress => S("Smtp:From", "info@wildfirecheck.com");
        public static string OwnerAddress => S("Smtp:Owner", "info@wildfirecheck.com");
        /// <summary>Sender name shown in inboxes ("WildFireCheck"; alerts add " Alerts").</summary>
        public static string FromName => S("Smtp:FromName", "WildFireCheck");
        public static string UserName => User;

        private static string SenderName(string requested)
        {
            string brand = FromName;
            if (string.IsNullOrWhiteSpace(requested)) return brand;
            // Callers ask for "WildFireCheck" or "WildFireCheck Alerts"/"WildFireCheck Website": swap in the saved name
            return requested.StartsWith("WildFireCheck", StringComparison.Ordinal) ? brand + requested.Substring("WildFireCheck".Length) : requested;
        }

        // SmtpClient.Send runs the TLS handshake on the calling thread, so this flag tells the certificate
        // callback "this handshake is our SMTP connection".
        [ThreadStatic] private static bool _inSmtp;
        [ThreadStatic] private static string _certNote;

        /// <summary>
        /// Installed once in Global.asax (Application_Start). Normal strict validation for everything
        /// (ArcGIS, geocoding, …); the only exception is a name-only mismatch on our own SMTP connection.
        /// </summary>
        public static bool ValidateServerCertificate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None) return true;
            if (_inSmtp && errors == SslPolicyErrors.RemoteCertificateNameMismatch && AllowNameMismatch)
            {
                _certNote = "Accepted mail certificate for '" + (cert != null ? cert.Subject : "?") + "' (connecting to '" + Host +
                            "'). For full checking, set Smtp:Host to the certificate's name and Smtp:AllowCertNameMismatch to false.";
                return true;
            }
            if (_inSmtp) _certNote = "Mail server certificate rejected (" + errors + "): " + (cert != null ? cert.Subject : "no certificate");
            return false;
        }

        /// <summary>Send an email. Returns false (and logs) on failure; never throws.</summary>
        public static bool Send(string to, string subject, string html, string text, string replyTo = null, string fromName = "WildFireCheck")
        {
            string error;
            return TrySend(to, subject, html, text, out error, replyTo, fromName);
        }

        /// <param name="unsubscribeUrl">Adds List-Unsubscribe headers, so Gmail, Yahoo and Apple Mail show their own "Unsubscribe" button.</param>
        public static bool TrySend(string to, string subject, string html, string text, out string error, string replyTo = null, string fromName = "WildFireCheck",
                                   string unsubscribeUrl = null)
        {
            error = null;
            _certNote = null;
            try
            {
                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(FromAddress, SenderName(fromName));
                    mail.To.Add(to);
                    if (!string.IsNullOrWhiteSpace(replyTo)) mail.ReplyToList.Add(new MailAddress(replyTo));
                    mail.Subject = subject;
                    mail.SubjectEncoding = Encoding.UTF8;
                    if (!string.IsNullOrEmpty(unsubscribeUrl))
                    {
                        mail.Headers.Add("List-Unsubscribe", "<" + unsubscribeUrl + ">, <mailto:" + FromAddress + "?subject=unsubscribe>");
                        mail.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
                    }
                    mail.IsBodyHtml = true;
                    mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(text ?? "", Encoding.UTF8, "text/plain"));
                    mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html ?? "", Encoding.UTF8, "text/html"));

                    if (UseBuiltIn)
                    {
                        using (var smtp = new SmtpClient(Host, Port))
                        {
                            smtp.Credentials = new NetworkCredential(User, Password);
                            smtp.EnableSsl = EnableSsl;
                            smtp.Timeout = 30000;
                            _inSmtp = true;
                            try { smtp.Send(mail); }
                            finally { _inSmtp = false; }
                        }
                    }
                    else
                    {
                        // Own SMTP conversation: logs in with PLAIN or LOGIN and reports the server's real answer
                        _inSmtp = true;
                        try { SmtpDirect.Send(mail, Host, Port, User, Password, EnableSsl, ValidateServerCertificate); }
                        finally { _inSmtp = false; }
                    }
                }
                if (_certNote != null) Log("NOTE: " + _certNote);
                return true;
            }
            catch (Exception ex)
            {
                // Inner exceptions hold the real cause (e.g. "The remote certificate is invalid…", "5.7.8 authentication failed")
                var sb = new StringBuilder(ex.Message);
                for (var inner = ex.InnerException; inner != null; inner = inner.InnerException) sb.Append(" → ").Append(inner.Message);
                if (_certNote != null) sb.Append(" | ").Append(_certNote);
                error = sb.ToString();
                Log("FAILED to " + to + " (\"" + subject + "\") via " + Host + ":" + Port + ": " + error);
                return false;
            }
        }

        public static void Log(string message)
        {
            try
            {
                string logPath = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "smtp_error.log");
                File.AppendAllText(logPath, DateTime.Now + ": " + message + Environment.NewLine);
            }
            catch { }
        }

        /// <summary>Last line of the SMTP log, for the admin overview.</summary>
        public static string LastLogLine()
        {
            try
            {
                string logPath = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "smtp_error.log");
                if (!File.Exists(logPath)) return null;
                var lines = File.ReadAllLines(logPath);
                for (int i = lines.Length - 1; i >= 0; i--) if (!string.IsNullOrWhiteSpace(lines[i])) return lines[i];
            }
            catch { }
            return null;
        }

        /// <summary>Simple branded wrapper (table layout, inline styles) for transactional emails.</summary>
        /// <param name="unsubscribeFor">Adds a personal Unsubscribe link to the footer (alerts and messages; not codes or receipts).</param>
        public static string Wrap(string title, string innerHtml, string preheader, string unsubscribeFor = null)
        {
            return @"<!DOCTYPE html><html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><title>WildFireCheck</title></head>
<body style=""margin:0;padding:0;background:#f4efe9;"">
<div style=""display:none;max-height:0;overflow:hidden;"">" + HttpUtility.HtmlEncode(preheader ?? "") + @"</div>
<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f4efe9;""><tr><td align=""center"" style=""padding:24px 12px;"">
<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""max-width:580px;background:#ffffff;border-radius:16px;overflow:hidden;border:1px solid #e9e2d9;"">
  <tr><td style=""height:4px;background:#ee5a2b;font-size:0;line-height:0;"">&nbsp;</td></tr>
  <tr><td style=""padding:20px 28px;border-bottom:1px solid #eee7de;"">
    <a href=""https://www.wildfirecheck.com/""><img src=""https://www.wildfirecheck.com/Media/wildfirecheck-log.png"" width=""150"" alt=""WildFireCheck"" style=""display:block;border:0;""></a>
  </td></tr>
  <tr><td style=""padding:26px 28px 6px;"">
    <h1 style=""margin:0 0 12px;font:bold 22px/1.25 Arial,Helvetica,sans-serif;color:#1c1f23;"">" + HttpUtility.HtmlEncode(title) + @"</h1>
    " + innerHtml + @"
  </td></tr>
  <tr><td style=""padding:20px 28px 26px;font:12px/1.6 Arial,Helvetica,sans-serif;color:#7a8089;"">
    WildFireCheck &middot; Yorba Linda, CA 92887 &middot; <a href=""mailto:info@wildfirecheck.com"" style=""color:#d4461a;"">info@wildfirecheck.com</a> &middot; 714-800-9246 &middot; <a href=""https://www.wildfirecheck.com/privacy-policy.html"" style=""color:#7a8089;"">Privacy policy</a>" +
    (unsubscribeFor == null ? "" : "<br>" + Unsubscribe.FooterHtml(unsubscribeFor)) + @"
  </td></tr>
</table></td></tr></table></body></html>";
        }

        public static string Row(string label, string value)
        {
            return "<tr><td style=\"padding:8px 0;border-bottom:1px solid #eee7de;font:13px/1.4 Arial,Helvetica,sans-serif;color:#7a8089;width:38%;vertical-align:top;\">" + HttpUtility.HtmlEncode(label) +
                   "</td><td style=\"padding:8px 0;border-bottom:1px solid #eee7de;font:bold 14px/1.45 Arial,Helvetica,sans-serif;color:#1c1f23;\">" +
                   (string.IsNullOrWhiteSpace(value) ? "&mdash;" : HttpUtility.HtmlEncode(value).Replace("\n", "<br>")) + "</td></tr>";
        }
    }
}
