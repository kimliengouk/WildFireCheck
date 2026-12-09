using System;
using System.Net;
using System.Net.Mail;
using System.Web;
using System.IO;
using System.Text;

namespace WildFireCheck
{
    public class EmailVerification
    {
        private const string SiteUrl = "https://www.wildfirecheck.com";
        private const string GuideUrl = "https://www.wildfirecheck.com/diy-wildfire-protection-system-complete-guide";
        private const string InstallUrl = "https://www.wildfirecheck.com/installation-service.html?utm_source=welcome&utm_medium=email#request";

        public static void SendEmailVerification(string recipient, string verificationCode)
        {
            string subject, html, text;
            BuildVerification(recipient, verificationCode, null, out subject, out html, out text);
            EmailTracker.SendTracked(recipient, "verify", subject, html, text);
        }

        /// <summary>
        /// Reminder for subscribers who never confirmed (sent from Admin → Subscribers). Same code and link as the
        /// original email, different wording. Returns false with the SMTP error if it couldn't be sent.
        /// </summary>
        public static bool SendVerificationReminder(string recipient, string verificationCode, DateTime? subscribedOn, out string error)
        {
            string subject, html, text;
            BuildVerification(recipient, verificationCode, subscribedOn ?? DateTime.MinValue, out subject, out html, out text);
            return EmailTracker.SendTracked(recipient, "reminder", subject, html, text, out error);
        }

        /// <param name="reminderSince">null = first verification email; a value = reminder (DateTime.MinValue if the sign-up date is unknown)</param>
        private static void BuildVerification(string recipient, string verificationCode, DateTime? reminderSince,
                                              out string subject, out string html, out string text)
        {
            bool reminder = reminderSince.HasValue;
            string since = reminder && reminderSince.Value > new DateTime(2000, 1, 1)
                ? " on " + reminderSince.Value.ToString("MMMM d", System.Globalization.CultureInfo.InvariantCulture) : "";
            string heading = reminder ? "One click left to turn on your wildfire alerts" : "Confirm your wildfire alerts";
            string intro = reminder
                ? "You signed up for WildFireCheck wildfire alerts" + since + ", but your email isn't confirmed yet. Until it is, we can't email you when a fire is detected near you. Click the button below to confirm. It takes one click."
                : "Thanks for signing up. Click the button below, or enter this code on the website, to start receiving alerts when a fire is detected near you.";
            string footNote = reminder
                ? "Didn't sign up, or changed your mind? Just ignore this email and you won't receive alerts. You can also reply &ldquo;unsubscribe&rdquo;."
                : "If you didn't sign up, you can ignore this email.";

            // Create the verification URL
            string verifyUrl = $"https://wildfirecheck.com/Verify?email={HttpUtility.UrlEncode(recipient)}&code={HttpUtility.UrlEncode(verificationCode)}";

            string inner = $@"
  <tr><td style=""padding:28px 28px 6px;"">
    <h1 style=""margin:0 0 10px;font:bold 24px/1.25 Arial,Helvetica,sans-serif;color:#1c1f23;"">{HttpUtility.HtmlEncode(heading)}</h1>
    <p style=""margin:0;font:16px/1.55 Arial,Helvetica,sans-serif;color:#474d55;"">{HttpUtility.HtmlEncode(intro)}</p>
  </td></tr>
  {(reminder ? "" : CodeBlock(verificationCode))}
  <tr><td align=""center"" style=""padding:{(reminder ? "22px" : "8px")} 28px 6px;"">
    <a href=""{verifyUrl}"" style=""display:inline-block;background:#ee5a2b;color:#ffffff;font:bold 15px/1 Arial,Helvetica,sans-serif;text-decoration:none;padding:15px 28px;border-radius:999px;"">{(reminder ? "Confirm my email" : "Verify my email")}</a>
  </td></tr>
  <tr><td style=""padding:14px 28px 4px;font:12px/1.6 Arial,Helvetica,sans-serif;color:#7a8089;text-align:center;"">
    Button not working? Paste this link into your browser:<br>
    <a href=""{verifyUrl}"" style=""color:#d4461a;word-break:break-all;"">{HttpUtility.HtmlEncode(verifyUrl)}</a>
  </td></tr>
  <tr><td style=""padding:24px 28px 6px;"">
    <div style=""background:#16181b;border-radius:14px;padding:20px 22px;"">
      <div style=""font:bold 16px/1.3 Arial,Helvetica,sans-serif;color:#ffffff;margin-bottom:6px;"">Help strengthen your community's wildfire safety network</div>
      <div style=""font:14px/1.55 Arial,Helvetica,sans-serif;color:#bdb8b1;margin-bottom:14px;"">Wildfires move fast. When more households are prepared, the whole neighborhood is safer. Learn how to set up your own home protection system.</div>
      <a href=""{GuideUrl}"" style=""font:bold 14px/1 Arial,Helvetica,sans-serif;color:#ff9a6e;text-decoration:none;"">Read the DIY protection guide &rarr;</a>
    </div>
  </td></tr>
  <tr><td style=""padding:12px 28px 6px;"">
    <div style=""background:#fdf0ea;border:1px solid #fbdccf;border-radius:14px;padding:20px 22px;"">
      <div style=""font:bold 16px/1.3 Arial,Helvetica,sans-serif;color:#1c1f23;margin-bottom:6px;"">Rather have it set up for you?</div>
      <div style=""font:14px/1.55 Arial,Helvetica,sans-serif;color:#474d55;margin-bottom:14px;"">We help homeowners in Orange County, Los Angeles County and nearby install 360&deg; pre-soak sprinklers they can turn on from their phone. Request a free site evaluation online. It takes about a minute.</div>
      <a href=""{InstallUrl}"" style=""display:inline-block;background:#ee5a2b;color:#ffffff;font:bold 14px/1 Arial,Helvetica,sans-serif;text-decoration:none;padding:12px 20px;border-radius:999px;"">Request installation help</a>
    </div>
  </td></tr>";

            inner += $@"
  <tr><td style=""padding:18px 28px 0;font:12px/1.6 Arial,Helvetica,sans-serif;color:#7a8089;text-align:center;"">{footNote}</td></tr>";

            subject = reminder ? "Reminder: confirm your WildFireCheck wildfire alerts" : "Confirm your WildFireCheck alerts";
            // Reminders arrive when the person is no longer on the sign-up page, so they get only the button/link (no code to type)
            html = Wrap(inner, reminder ? "Your wildfire alerts aren't on yet. Confirm your email with one click." : "Your WildFireCheck code is " + verificationCode);
            text = (reminder
                       ? $"{heading}\n\n{intro}\n\nConfirm your email: {verifyUrl}\n\n"
                       : $"{heading}\n\n{intro}\n\nYour verification code: {verificationCode}\n\nOr verify here: {verifyUrl}\n\n") +
                   $"DIY protection guide: {GuideUrl}\n\nRather have it set up for you? Request installation help: {InstallUrl}\n\n" +
                   (reminder ? "Didn't sign up, or changed your mind? Ignore this email and you won't receive alerts. You can also reply \"unsubscribe\"." : "If you didn't sign up, you can ignore this email.");
        }


        public static void DIYSendEmailVerification(string recipient, string verificationCode)
        {
            string inner = $@"
  <tr><td style=""padding:28px 28px 6px;"">
    <h1 style=""margin:0 0 10px;font:bold 24px/1.25 Arial,Helvetica,sans-serif;color:#1c1f23;"">Your DIY guide access code</h1>
    <p style=""margin:0;font:16px/1.55 Arial,Helvetica,sans-serif;color:#474d55;"">Enter this code with your email address to unlock the DIY Wildfire Protection System guide.</p>
  </td></tr>
  {CodeBlock(verificationCode)}
  <tr><td align=""center"" style=""padding:8px 28px 6px;"">
    <a href=""{GuideUrl}"" style=""display:inline-block;background:#ee5a2b;color:#ffffff;font:bold 15px/1 Arial,Helvetica,sans-serif;text-decoration:none;padding:15px 28px;border-radius:999px;"">Open the guide</a>
  </td></tr>";

            Send(recipient, "Your WildFireCheck access code", Wrap(inner, "Your access code is " + verificationCode),
                 $"Your WildFireCheck access code: {verificationCode}\n\nOpen the guide: {GuideUrl}");
        }

        // ------------------------------------------------------------------
        // Template helpers
        // ------------------------------------------------------------------
        private static string CodeBlock(string code)
        {
            return $@"
  <tr><td align=""center"" style=""padding:22px 28px 18px;"">
    <div style=""display:inline-block;background:#fdf0ea;border:1px dashed #f3b39b;border-radius:14px;padding:16px 28px;font:bold 30px/1 'Courier New',monospace;letter-spacing:8px;color:#b13a14;"">{HttpUtility.HtmlEncode(code)}</div>
  </td></tr>";
        }

        private static string Wrap(string innerRows, string preheader)
        {
            return $@"<!DOCTYPE html><html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><title>WildFireCheck</title></head>
<body style=""margin:0;padding:0;background:#f4efe9;"">
<div style=""display:none;max-height:0;overflow:hidden;"">{HttpUtility.HtmlEncode(preheader)}</div>
<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f4efe9;"">
<tr><td align=""center"" style=""padding:24px 12px;"">
<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""max-width:560px;background:#ffffff;border-radius:16px;overflow:hidden;border:1px solid #e9e2d9;"">
  <tr><td style=""height:4px;background:#ee5a2b;font-size:0;line-height:0;"">&nbsp;</td></tr>
  <tr><td style=""padding:20px 28px;border-bottom:1px solid #eee7de;"">
    <a href=""{SiteUrl}/""><img src=""{SiteUrl}/Media/wildfirecheck-log.png"" width=""150"" alt=""WildFireCheck"" style=""display:block;border:0;""></a>
  </td></tr>
  {innerRows}
  <tr><td style=""padding:22px 28px 26px;font:12px/1.6 Arial,Helvetica,sans-serif;color:#7a8089;"">
    If you didn't request this, you can safely ignore this email.<br>
    WildFireCheck &middot; Yorba Linda, CA 92887 &middot; <a href=""mailto:info@wildfirecheck.com"" style=""color:#d4461a;"">info@wildfirecheck.com</a>
  </td></tr>
</table>
</td></tr>
</table>
</body></html>";
        }

        private static void Send(string recipient, string subject, string htmlBody, string textBody)
        {
            // All mail goes through SiteMailer (shared settings, certificate handling and error logging)
            SiteMailer.Send(recipient, subject, htmlBody, textBody);
        }
    }
}
