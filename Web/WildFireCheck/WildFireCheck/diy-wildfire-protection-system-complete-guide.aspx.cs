using System;
using System.Web.UI;
using MySql.Data.MySqlClient;
using System.Configuration;

namespace WildFireCheck
{
    // Updated class name to match the 'Inherits' attribute above
    public partial class DiyWildfireGuide : Page
    {
        string connStr = ConfigurationManager.ConnectionStrings["usersearch_on_site_data_wildfirecon"].ConnectionString;

        protected void Page_Load(object sender, EventArgs e)
        {
            if (Session["IsVerified"] != null && (bool)Session["IsVerified"] == true)
            {
                ShowContent();
            }
        }

        protected void btnVerify_Click(object sender, EventArgs e)
        {
            string email = txtEmail.Text.Trim();
            string code = txtCode.Text.Trim();

            // SECURITY: limit guesses per connection (codes are 6 digits)
            if (!RequestGuard.Allow("diyunlock:" + RequestGuard.ClientIp(Request), 10, TimeSpan.FromMinutes(15)))
            {
                lblStatus.Text = "Too many attempts. Please wait 15 minutes and try again.";
                return;
            }
            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(code))
            {
                lblStatus.Text = "Enter your email and verification code.";
                return;
            }

            if (CheckUserAccess(email, code))
            {
                Session["IsVerified"] = true;
                ShowContent();
            }
            else
            {
                HandleFailedLogin(email);
            }
        }

        private bool CheckUserAccess(string email, string code)
        {
            using (MySqlConnection conn = new MySqlConnection(connStr))
            {
                string sql = "SELECT COUNT(*) FROM users_subscribe WHERE email_address = @email AND verify_email = @code AND confirm_email = 1";

                // Use 'using' for the command too to clean up memory
                using (MySqlCommand cmd = new MySqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@email", email);
                    cmd.Parameters.AddWithValue("@code", code);

                    conn.Open();

                    // Get the result first
                    int count = Convert.ToInt32(cmd.ExecuteScalar());

                    // Explicitly close (optional but good for clarity)
                    conn.Close();

                    return count > 0;
                }
            } // Connection is automatically Disposed/Closed here even if code crashes
        }



        private void HandleFailedLogin(string email)
        {
            using (MySqlConnection conn = new MySqlConnection(connStr))
            {
                string sql = "SELECT verify_email FROM users_subscribe WHERE email_address = @email AND confirm_email = 1";
                MySqlCommand cmd = new MySqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("@email", email);
                conn.Open();
                object result = cmd.ExecuteScalar();

                if (result != null)
                {
                    // SECURITY: re-send the code at most once per 30 minutes per address (stops email bombing)
                    if (RequestGuard.Allow("diyresend:" + email.ToLowerInvariant(), 1, TimeSpan.FromMinutes(30)))
                    {
                        EmailVerification.DIYSendEmailVerification(email, result.ToString());
                        lblStatus.Text = "Incorrect code. A fresh copy of your code has been sent to your email. Please check your spam folder if you don't see it.";
                    }
                    else
                    {
                        lblStatus.Text = "Incorrect code. We recently emailed your code; please check your inbox and spam folder.";
                    }
                }
                else
                {
                    lblStatus.Text = "Email not found. Please go to Home Page and subscribe for access.";
                }
                conn.Close();
            }
            
        }

        private void ShowContent()
        {
            pnlLogin.Visible = false;
            pnlContent.Visible = true;
        }
    }
}