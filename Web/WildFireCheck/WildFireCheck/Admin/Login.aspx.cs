using System;
using System.Web;
using System.Web.Security;
using System.Web.UI;

namespace WildFireCheck
{
    public partial class AdminLogin : Page
    {
        private string ResetToken => (Request.QueryString["reset"] ?? "").Trim();

        protected void Page_Load(object sender, EventArgs e)
        {
            Response.Cache.SetCacheability(HttpCacheability.NoCache);
            Response.Cache.SetNoStore();
            Response.AddHeader("X-Robots-Tag", "noindex, nofollow");

            if (Request.QueryString["logout"] == "1")
            {
                if (User != null && User.Identity.IsAuthenticated) AdminAuth.Log("Logout: " + User.Identity.Name + " from " + VisitorTracker.ClientIp(Request));
                FormsAuthentication.SignOut();
                Response.Redirect("~/Admin/Login.aspx", false);
                Context.ApplicationInstance.CompleteRequest();
                return;
            }

            // "Set your password" link (new admin invite, owner reset, or forgot password)
            if (ResetToken.Length > 0)
            {
                pnlLogin.Visible = false;
                AdminAccount acct = null;
                try { acct = AdminUsers.FindByResetToken(ResetToken); }
                catch (Exception ex) { AdminAuth.Log("Reset link lookup failed: " + ex.Message); }
                if (acct == null) { pnlBadLink.Visible = true; return; }
                pnlReset.Visible = true;
                litResetUser.Text = acct.Username;
                return;
            }

            if (Request.QueryString["forgot"] == "1")
            {
                pnlLogin.Visible = false;
                pnlForgot.Visible = true;
                return;
            }

            if (!AdminAuth.IsConfigured)
            {
                pnlLogin.Visible = false;
                pnlSetup.Visible = true;
                return;
            }

            if (!IsPostBack)
            {
                if (Request.QueryString["set"] == "1") lblInfo.Text = "Your password is saved. Sign in with it below.";
                if (User != null && User.Identity.IsAuthenticated)
                {
                    if (AdminAuth.Current(Context) != null)
                    {
                        Response.Redirect("~/Admin/", false);
                        Context.ApplicationInstance.CompleteRequest();
                        return;
                    }
                    // The sign-in cookie is valid but the account can't be checked (usually the database is unreachable).
                    // Sign out here; redirecting back to /Admin/ would bounce between the two pages.
                    FormsAuthentication.SignOut();
                    lblError.Text = "Your admin account couldn't be checked, probably because the database isn't reachable. " +
                                    "Sign in with the owner account from Web.config to open Settings and test the database connection.";
                }
            }
        }

        protected void btnLogin_Click(object sender, EventArgs e)
        {
            string ip = VisitorTracker.ClientIp(Request);
            string login = txtUser.Text.Trim();
            int minutes;
            if (AdminAuth.IsLockedOut(ip, login, out minutes))
            {
                lblError.Text = "Too many failed attempts. Try again in " + minutes + " minute(s).";
                return;
            }

            var acct = AdminAuth.Authenticate(login, txtPass.Text);
            if (acct != null)
            {
                AdminAuth.RegisterSuccess(ip, login);
                AdminAuth.Log("Login OK: " + acct.Username + (acct.IsBuiltIn ? " (built-in)" : "") + " from " + ip);
                if (!acct.IsBuiltIn) AdminUsers.RecordLogin(acct.Id, ip);
                AdminAuth.SignIn(Context, acct);
                string returnUrl = Request.QueryString["ReturnUrl"];
                if (string.IsNullOrEmpty(returnUrl) || !returnUrl.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase) || returnUrl.StartsWith("//"))
                    returnUrl = "~/Admin/";
                Response.Redirect(returnUrl, false);
                Context.ApplicationInstance.CompleteRequest();
                return;
            }

            AdminAuth.RegisterFailure(ip, login);
            AdminAuth.Log("Login FAILED: '" + login + "' from " + ip);
            lblError.Text = "Incorrect username or password.";
        }

        protected void btnForgot_Click(object sender, EventArgs e)
        {
            string ip = VisitorTracker.ClientIp(Request);
            string login = txtForgot.Text.Trim();
            // Same answer whether or not the account exists, so this can't be used to discover usernames.
            const string generic = "If that account exists and has an email address, a reset link is on its way. Check your inbox (and spam folder).";

            if (!RequestGuard.Allow("admforgot-ip:" + ip, 5, TimeSpan.FromHours(1)) ||
                !RequestGuard.Allow("admforgot-u:" + login.ToLowerInvariant(), 3, TimeSpan.FromHours(1)))
            {
                lblForgot.CssClass = "form-msg is-err";
                lblForgot.Text = "Too many requests. Please try again later.";
                return;
            }
            if (login.Length == 0) { lblForgot.CssClass = "form-msg is-err"; lblForgot.Text = "Enter your username or email."; return; }

            try
            {
                var acct = AdminAuth.IsBuiltInName(login) ? null : AdminUsers.FindByLogin(login);
                if (acct != null && !acct.Disabled && AdminUsers.ValidEmail(acct.Email))
                {
                    string token = AdminUsers.IssueReset(acct.Id, AdminUsers.ForgotHours, false);
                    string err;
                    bool sent = AdminUsers.SendLink(acct, AdminUsers.SetPasswordUrl(Request, token), "forgot", out err);
                    AdminAuth.Log("Password reset link requested for " + acct.Username + " from " + ip + (sent ? "" : " (email FAILED: " + err + ")"));
                }
                else
                {
                    AdminAuth.Log("Password reset requested for unknown/ineligible '" + login + "' from " + ip);
                }
            }
            catch (Exception ex) { AdminAuth.Log("Forgot password error: " + ex.Message); }

            lblForgot.CssClass = "form-msg is-ok";
            lblForgot.Text = generic;
            txtForgot.Text = "";
        }

        protected void btnReset_Click(object sender, EventArgs e)
        {
            string ip = VisitorTracker.ClientIp(Request);
            if (!RequestGuard.Allow("admreset-ip:" + ip, 10, TimeSpan.FromMinutes(15))) { lblReset.Text = "Too many attempts. Please wait a few minutes."; return; }

            var acct = AdminUsers.FindByResetToken(ResetToken);
            if (acct == null) { pnlReset.Visible = false; pnlBadLink.Visible = true; return; }

            string p1 = txtReset1.Text, p2 = txtReset2.Text;
            string problem = AdminAuth.CheckPolicy(p1, acct.Username);
            if (problem != null) { lblReset.Text = problem; return; }
            if (p1 != p2) { lblReset.Text = "The two passwords don't match."; return; }

            AdminUsers.SetPassword(acct.Id, p1);
            AdminAuth.Forget(acct.Username);
            AdminAuth.Log("Password set via link for " + acct.Username + " from " + ip);
            Response.Redirect("~/Admin/Login.aspx?set=1", false);
            Context.ApplicationInstance.CompleteRequest();
        }

        protected void btnMakeHash_Click(object sender, EventArgs e)
        {
            if (AdminAuth.IsConfigured) return; // setup only works before a password exists
            string p1 = txtNewPass.Text, p2 = txtNewPass2.Text;
            string problem = AdminAuth.CheckPolicy(p1, AdminAuth.Username);
            if (problem != null) { lblSetupError.Text = problem; return; }
            if (p1 != p2) { lblSetupError.Text = "The two passwords don't match."; return; }

            string hash = AdminAuth.HashPassword(p1);
            litHash.Text = "<add key=\"AdminUsername\" value=\"" + AdminAuth.Username + "\" />\n<add key=\"AdminPasswordHash\" value=\"" + hash + "\" />";
            pnlHash.Visible = true;
        }
    }
}
