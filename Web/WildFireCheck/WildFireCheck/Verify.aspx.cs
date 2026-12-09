using System;
using System.Collections.Generic;
using System.Data;
using System.Net.Http;
using System.Net.Mail;
using System.Threading.Tasks;
using System.Web.UI;
using System.Web.UI.WebControls;
using MySql.Data.MySqlClient;
using Newtonsoft.Json.Linq;
using System.Configuration;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Linq;
using System.Net;
using System.IO;
using System.Web;
using System.Text;

namespace WildFireCheck
{
    public partial class Verify : System.Web.UI.Page
    {
        string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;
        protected void Page_Load(object sender, EventArgs e)
        {
            if (IsPostBack) return;
            Response.Cache.SetCacheability(HttpCacheability.NoCache);

            string email = (Request.QueryString["email"] ?? "").Trim();
            string code = (Request.QueryString["code"] ?? "").Trim();

            if (email.Length == 0 || code.Length == 0)
            {
                ShowError("Invalid link", "This verification link is missing required information. Please use the link from your email.");
                return;
            }
            // SECURITY: limit guesses per connection (codes are 6 digits)
            if (!RequestGuard.Allow("verifylink:" + RequestGuard.ClientIp(Request), 10, TimeSpan.FromMinutes(15)))
            {
                ShowError("Too many attempts", "Please wait 15 minutes and try the link again.");
                return;
            }
            ProcessVerification(email, code);
        }

        private void ProcessVerification(string email, string code)
        {
            try
            {
                using (var conn = new MySqlConnection(connStr))
                {
                    conn.Open();

                    // Already verified? Clicking the link twice (or an old email) shouldn't look like a failure.
                    using (var check = new MySqlCommand("SELECT confirm_email, verify_email FROM users_subscribe WHERE email_address = @Email LIMIT 1", conn))
                    {
                        check.Parameters.AddWithValue("@Email", email);
                        using (var r = check.ExecuteReader())
                        {
                            if (!r.Read())
                            {
                                ShowError("Email not found", "We couldn't find a subscription for this email. It may have been removed. You can sign up again on the home page.");
                                return;
                            }
                            string confirmed = r.IsDBNull(0) ? "" : Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture);
                            if (confirmed == "1" || confirmed.Equals("True", StringComparison.OrdinalIgnoreCase))
                            {
                                ShowSuccess("Already verified", "Your email is confirmed and your wildfire alerts are on. Nothing else to do.");
                                return;
                            }
                            string stored = r.IsDBNull(1) ? "" : Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture).Trim();
                            if (stored.Length == 0 || !string.Equals(stored, code, StringComparison.Ordinal))
                            {
                                ShowError("This link has expired", "This verification code isn't valid anymore. A newer email may have been sent, so please use the latest one, or sign up again on the home page to get a new code.");
                                return;
                            }
                        }
                    }

                    using (var cmd = new MySqlCommand("UPDATE users_subscribe SET confirm_email = 1 WHERE email_address = @Email AND verify_email = @Code", conn))
                    {
                        cmd.Parameters.AddWithValue("@Email", email);
                        cmd.Parameters.AddWithValue("@Code", code);
                        cmd.ExecuteNonQuery();
                    }
                    Unsubscribe.Clear(conn, email); // signed up again: emails allowed again
                }
                ShowSuccess("Email verified!", "Your subscription is now active. You'll get an email if a wildfire is detected near your registered location.");
            }
            catch (Exception ex)
            {
                // Record the real cause (the visitor only sees a friendly message)
                LogError("Verify page (" + email + "): " + ex);
                ShowError("Something went wrong", "We couldn't confirm your email right now. Please try the link again in a few minutes. If it keeps happening, email info@wildfirecheck.com.");
            }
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

        private void ShowSuccess(string title, string message)
        {
            litIcon.Text = "<div class='icon status-success'>✔</div>";
            lblTitle.Text = title;
            lblStatus.Text = message;
            lblStatus.CssClass = "status-success";
        }

        private void ShowError(string title, string message)
        {
            litIcon.Text = "<div class='icon status-error'>✖</div>";
            lblTitle.Text = title;
            lblStatus.Text = message;
            lblStatus.CssClass = "status-error";
        }
    }
}