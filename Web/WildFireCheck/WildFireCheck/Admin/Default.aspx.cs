using System;
using System.Web;
using System.Web.Security;
using System.Web.UI;

namespace WildFireCheck
{
    /// <summary>Admin dashboard shell. Data is loaded by /style/js/admin.js from AdminApi.ashx.</summary>
    public partial class AdminHome : Page
    {
        protected string AdminName = "";
        protected bool IsOwner;
        protected bool IsBuiltIn;

        protected void Page_Load(object sender, EventArgs e)
        {
            Response.Cache.SetCacheability(HttpCacheability.NoCache);
            Response.Cache.SetNoStore();
            Response.AddHeader("X-Robots-Tag", "noindex, nofollow");

            // Defense in depth: Web.config already blocks anonymous users for /Admin.
            if (User == null || !User.Identity.IsAuthenticated)
            {
                FormsAuthentication.RedirectToLoginPage();
                Context.ApplicationInstance.CompleteRequest();
                return;
            }
            var acct = AdminAuth.Current(Context);
            if (acct == null)
            {
                FormsAuthentication.SignOut();
                FormsAuthentication.RedirectToLoginPage();
                Context.ApplicationInstance.CompleteRequest();
                return;
            }
            AdminName = acct.Username;
            IsOwner = acct.IsOwner;
            IsBuiltIn = acct.IsBuiltIn;
        }
    }
}
