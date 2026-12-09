<%@ Page Language="C#" AutoEventWireup="true" CodeBehind="Login.aspx.cs" Inherits="WildFireCheck.AdminLogin" %>
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <meta name="robots" content="noindex, nofollow" />
    <meta name="referrer" content="no-referrer" />
    <title>Admin sign in | WildFireCheck</title>
    <link rel="icon" href="/Media/wildfirecheckicon.ico" sizes="any" />
    <link rel="stylesheet" href="/style/css/wfc.css?v=20261026a" />
    <link rel="stylesheet" href="/style/css/admin.css?v=20261209a" />
</head>
<body class="admin-auth">
    <form id="form1" runat="server" autocomplete="on">
        <main class="auth-wrap">
            <a href="/" class="auth-brand"><img src="/Media/wildfirecheck-log.png" width="158" height="38" alt="WildFireCheck" /></a>

            <asp:Panel ID="pnlLogin" runat="server" CssClass="sub-card auth-card" DefaultButton="btnLogin">
                <h1 class="auth-title">Admin sign in</h1>
                <p class="sub-desc">Live visitors, wildfires and subscribers.</p>
                <asp:Label ID="lblInfo" runat="server" CssClass="form-msg is-ok auth-info" EnableViewState="false"></asp:Label>
                <label class="field">
                    <span class="field-label">Username or email</span>
                    <asp:TextBox ID="txtUser" runat="server" CssClass="input" autocomplete="username" autocapitalize="none" spellcheck="false" MaxLength="190"></asp:TextBox>
                </label>
                <label class="field">
                    <span class="field-label">Password</span>
                    <asp:TextBox ID="txtPass" runat="server" TextMode="Password" CssClass="input" autocomplete="current-password" MaxLength="200"></asp:TextBox>
                </label>
                <asp:Button ID="btnLogin" runat="server" Text="Sign in" CssClass="btn btn-primary btn-lg btn-block" OnClick="btnLogin_Click" />
                <asp:Label ID="lblError" runat="server" CssClass="form-msg is-err" EnableViewState="false"></asp:Label>
                <p class="auth-alt"><a href="/Admin/Login.aspx?forgot=1">Forgot your password?</a></p>
            </asp:Panel>

            <asp:Panel ID="pnlForgot" runat="server" CssClass="sub-card auth-card" Visible="false" DefaultButton="btnForgot">
                <h1 class="auth-title">Reset your password</h1>
                <p class="sub-desc">Enter your admin username or email. If the account has an email address, we'll send a link to choose a new password. The link expires in 1 hour.</p>
                <label class="field">
                    <span class="field-label">Username or email</span>
                    <asp:TextBox ID="txtForgot" runat="server" CssClass="input" autocomplete="username" autocapitalize="none" spellcheck="false" MaxLength="190"></asp:TextBox>
                </label>
                <asp:Button ID="btnForgot" runat="server" Text="Email me a reset link" CssClass="btn btn-primary btn-lg btn-block" OnClick="btnForgot_Click" />
                <asp:Label ID="lblForgot" runat="server" CssClass="form-msg" EnableViewState="false"></asp:Label>
                <p class="auth-note">Using the built-in <b>Web.config</b> account? Its password can't be reset by email. Clear <code>AdminPasswordHash</code> in <code>Web.config</code>, publish, and this page will let you create a new one. Another owner can also reset your password from <b>Admin users</b>.</p>
                <p class="auth-alt"><a href="/Admin/Login.aspx">&larr; Back to sign in</a></p>
            </asp:Panel>

            <asp:Panel ID="pnlReset" runat="server" CssClass="sub-card auth-card" Visible="false" DefaultButton="btnReset">
                <h1 class="auth-title">Choose your password</h1>
                <p class="sub-desc">For admin account <b><asp:Literal ID="litResetUser" runat="server" Mode="Encode"></asp:Literal></b>. Use 12 or more characters. A short sentence works well.</p>
                <label class="field">
                    <span class="field-label">New password</span>
                    <asp:TextBox ID="txtReset1" runat="server" TextMode="Password" CssClass="input" autocomplete="new-password" MaxLength="200"></asp:TextBox>
                </label>
                <label class="field">
                    <span class="field-label">Repeat new password</span>
                    <asp:TextBox ID="txtReset2" runat="server" TextMode="Password" CssClass="input" autocomplete="new-password" MaxLength="200"></asp:TextBox>
                </label>
                <asp:Button ID="btnReset" runat="server" Text="Save password" CssClass="btn btn-primary btn-lg btn-block" OnClick="btnReset_Click" />
                <asp:Label ID="lblReset" runat="server" CssClass="form-msg is-err" EnableViewState="false"></asp:Label>
            </asp:Panel>

            <asp:Panel ID="pnlBadLink" runat="server" CssClass="sub-card auth-card" Visible="false">
                <h1 class="auth-title">This link has expired</h1>
                <p class="sub-desc">Password links work once and expire. Request a new one, or ask an owner to reset your password from <b>Admin users</b>.</p>
                <a class="btn btn-primary btn-lg btn-block" href="/Admin/Login.aspx?forgot=1">Send a new link</a>
                <p class="auth-alt"><a href="/Admin/Login.aspx">&larr; Back to sign in</a></p>
            </asp:Panel>

            <asp:Panel ID="pnlSetup" runat="server" CssClass="sub-card auth-card" Visible="false">
                <h1 class="auth-title">Set up admin password</h1>
                <p class="sub-desc">No admin password is configured yet. Choose one below. This page creates a secure <b>hash</b> of it; it does not save anything. Paste the result into <code>Web.config</code> and publish.</p>
                <label class="field">
                    <span class="field-label">New password (12+ characters)</span>
                    <asp:TextBox ID="txtNewPass" runat="server" TextMode="Password" CssClass="input" autocomplete="new-password"></asp:TextBox>
                </label>
                <label class="field">
                    <span class="field-label">Repeat password</span>
                    <asp:TextBox ID="txtNewPass2" runat="server" TextMode="Password" CssClass="input" autocomplete="new-password"></asp:TextBox>
                </label>
                <asp:Button ID="btnMakeHash" runat="server" Text="Create password hash" CssClass="btn btn-primary btn-lg btn-block" OnClick="btnMakeHash_Click" />
                <asp:Label ID="lblSetupError" runat="server" CssClass="form-msg is-err" EnableViewState="false"></asp:Label>
                <asp:Panel ID="pnlHash" runat="server" Visible="false" CssClass="hash-out">
                    <p><b>Done.</b> In <code>Web.config</code>, inside <code>&lt;appSettings&gt;</code>, set these two lines, then publish:</p>
                    <pre><asp:Literal ID="litHash" runat="server" Mode="Encode"></asp:Literal></pre>
                    <p class="fine">After publishing, reload this page and sign in with that username and password.</p>
                </asp:Panel>
            </asp:Panel>
        </main>
    </form>
</body>
</html>
