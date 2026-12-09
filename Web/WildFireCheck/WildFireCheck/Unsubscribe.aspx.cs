using System;
using System.IO;
using System.Web;

namespace WildFireCheck
{
    /// <summary>
    /// /Unsubscribe?e=…&amp;t=… (the link at the bottom of alert and message emails, see Unsubscribe.cs).
    /// Opening the link only shows the choices; nothing changes until the person clicks a button,
    /// because email security scanners open every link in an email automatically.
    /// A POST with "List-Unsubscribe=One-Click" (the Unsubscribe button Gmail / Yahoo / Apple Mail show) unsubscribes right away.
    /// </summary>
    public partial class UnsubscribePage : System.Web.UI.Page
    {
        private string _email;

        protected void Page_Load(object sender, EventArgs e)
        {
            Response.Cache.SetCacheability(HttpCacheability.NoCache);
            Response.AddHeader("X-Robots-Tag", "noindex, nofollow");

            _email = Unsubscribe.Norm(Request.QueryString["e"]);
            string token = (Request.QueryString["t"] ?? "").Trim();

            if (_email.Length == 0 || token.Length == 0)
            {
                ShowError("Use the link in your email", "To unsubscribe, click the Unsubscribe link at the bottom of any WildFireCheck email. Or email info@wildfirecheck.com and we'll remove you.");
                return;
            }
            if (!RequestGuard.Allow("unsub:" + RequestGuard.ClientIp(Request), 30, TimeSpan.FromMinutes(15)))
            {
                ShowError("Too many attempts", "Please wait a few minutes and try the link again.");
                return;
            }
            if (!Unsubscribe.IsValid(_email, token))
            {
                ShowError("This link isn't valid", "The unsubscribe link looks incomplete. Please click it again in your email, or email info@wildfirecheck.com and we'll remove you.");
                return;
            }

            // One-click unsubscribe from the mail app (RFC 8058): no page, just do it
            if (Request.HttpMethod == "POST" && string.Equals(Request.Form["List-Unsubscribe"], "One-Click", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var st0 = Unsubscribe.Lookup(_email);
                    Unsubscribe.Apply(_email, st0.Subscribed && st0.UsesApp ? "emails" : "all", "one-click");
                    Response.Clear();
                    Response.ContentType = "text/plain";
                    Response.Write("Unsubscribed");
                }
                catch (Exception ex)
                {
                    LogError("One-click unsubscribe (" + _email + "): " + ex);
                    Response.Clear();
                    Response.StatusCode = 500;
                }
                Context.ApplicationInstance.CompleteRequest();
                return;
            }

            if (IsPostBack) return; // a button was clicked: handled below
            try { ShowChoices(Unsubscribe.Lookup(_email)); }
            catch (Exception ex)
            {
                LogError("Unsubscribe page (" + _email + "): " + ex);
                ShowError("Something went wrong", "We couldn't load your subscription right now. Please try again in a few minutes, or email info@wildfirecheck.com and we'll remove you.");
            }
        }

        private void ShowChoices(Unsubscribe.State st)
        {
            string who = "<span class=\"unsub-email\">" + HttpUtility.HtmlEncode(_email) + "</span>";
            pnlChoose.Visible = true;
            litIcon.Text = "<div class='icon'>✉</div>";

            if (!st.Subscribed && st.Suppressed)
            {
                pnlChoose.Visible = false;
                pnlDone.Visible = true;
                litIcon.Text = "<div class='icon status-success'>✔</div>";
                litTitle.Text = "You're already unsubscribed";
                lblStatus.Text = who + " won't get wildfire alerts or emails from WildFireCheck.";
                return;
            }

            litTitle.Text = "Unsubscribe from WildFireCheck?";
            if (!st.Subscribed)
            {
                lblStatus.Text = who + " isn't signed up for wildfire alerts. Unsubscribe to make sure WildFireCheck never emails this address.";
                btnAll.Text = "Unsubscribe";
                return;
            }
            if (st.UsesApp && st.EmailsOn)
            {
                lblStatus.Text = who + " gets wildfire alerts by email and in the WildFireCheck phone app. What would you like to stop?";
                btnEmails.Visible = true;
                btnAll.Text = "Stop all alerts";
                btnAll.CssClass = "btn btn-lg";
                litAllNote.Text = "<p class=\"fine\">&ldquo;Stop all alerts&rdquo; removes your sign-up, so the app stops alerting you too.</p>";
                return;
            }
            if (st.UsesApp && !st.EmailsOn)
            {
                lblStatus.Text = "Emails to " + who + " are already off. Fire alerts still appear in the WildFireCheck app. Do you want to stop those too?";
                btnAll.Text = "Stop all alerts";
                return;
            }
            lblStatus.Text = "You'll stop getting wildfire alert emails at " + who + ".";
            btnAll.Text = "Unsubscribe";
        }

        protected void btnEmails_Click(object sender, EventArgs e) => Do("emails");
        protected void btnAll_Click(object sender, EventArgs e) => Do("all");

        private void Do(string mode)
        {
            if (string.IsNullOrEmpty(_email) || !Unsubscribe.IsValid(_email, Request.QueryString["t"])) return;
            try
            {
                string message = Unsubscribe.Apply(_email, mode, "page");
                pnlChoose.Visible = false;
                pnlDone.Visible = true;
                litIcon.Text = "<div class='icon status-success'>✔</div>";
                litTitle.Text = "You're unsubscribed";
                lblStatus.Text = HttpUtility.HtmlEncode(message);
            }
            catch (Exception ex)
            {
                LogError("Unsubscribe (" + _email + ", " + mode + "): " + ex);
                ShowError("Something went wrong", "We couldn't unsubscribe you right now. Please try again in a few minutes, or email info@wildfirecheck.com and we'll remove you.");
            }
        }

        private void ShowError(string title, string message)
        {
            pnlChoose.Visible = false;
            pnlDone.Visible = false;
            litIcon.Text = "<div class='icon status-error'>✖</div>";
            litTitle.Text = HttpUtility.HtmlEncode(title);
            lblStatus.Text = HttpUtility.HtmlEncode(message);
        }

        private static void LogError(string text)
        {
            try
            {
                string path = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "error_log.txt");
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ERROR: " + text + Environment.NewLine);
            }
            catch { }
        }
    }
}
