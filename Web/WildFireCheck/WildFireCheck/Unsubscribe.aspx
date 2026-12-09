<%@ Page Language="C#" AutoEventWireup="true" CodeBehind="Unsubscribe.aspx.cs" Inherits="WildFireCheck.UnsubscribePage" %>

<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>Unsubscribe | WildFireCheck</title>
    <meta name="description" content="Stop WildFireCheck wildfire alert emails." />
    <link rel="canonical" href="https://www.wildfirecheck.com/Unsubscribe" />
    <meta name="robots" content="noindex, nofollow" />
    <meta name="theme-color" content="#ee5a2b" />
    <meta property="og:type" content="article" />
    <meta property="og:site_name" content="WildFireCheck" />
    <meta property="og:url" content="https://www.wildfirecheck.com/Unsubscribe" />
    <meta property="og:title" content="Unsubscribe | WildFireCheck" />
    <meta property="og:description" content="Stop WildFireCheck wildfire alert emails." />
    <meta property="og:image" content="https://www.wildfirecheck.com/Media/og-image.jpg" />
    <meta name="twitter:card" content="summary_large_image" />
    <meta name="geo.region" content="US-CA" />
    <meta name="geo.placename" content="Yorba Linda, California" />
    <link rel="icon" href="/Media/wildfirecheckicon.ico" sizes="any" />
    <link rel="apple-touch-icon" href="/Media/apple-touch-icon.png" />
    <link rel="manifest" href="/site.webmanifest" />
    <link rel="preconnect" href="https://fonts.googleapis.com" />
    <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin="anonymous" />
    <link rel="stylesheet" href="/style/css/wfc.css?v=20261103a" />
    <script src="/style/js/wfc-track.js?v=20261020" defer></script>
    <link rel="preload" as="style" href="https://fonts.googleapis.com/css2?family=Inter:wght@400;500;600;700&amp;family=Manrope:wght@700;800&amp;display=swap" onload="this.onload=null;this.rel='stylesheet'" />
    <noscript><link rel="stylesheet" href="https://fonts.googleapis.com/css2?family=Inter:wght@400;500;600;700&amp;family=Manrope:wght@700;800&amp;display=swap" /></noscript>
</head>
<body>
    <header class="site-nav" id="siteNav">
        <div class="wrap">
            <a class="brand" href="/" title="WildFireCheck home"><img src="/Media/wildfirecheck-log.png" width="158" height="38" alt="WildFireCheck" /></a>
            <nav class="nav-links" aria-label="Main">
                <a href="/#live">Live map</a>
                <a href="/community.html">Community</a>
                <a href="/wildfire-alerts.html">Email alerts</a>
                <a href="/presoak-system.html">Pre-soak system</a>
                <a href="/wildfire-home-protection-resources.html">Resources</a>
            </nav>
            <div class="nav-actions">
                <a class="btn btn-primary" href="/#subscribe">Get alerts</a>
            </div>
            <button type="button" class="nav-toggle" aria-label="Open menu" aria-expanded="false" onclick="var n=document.getElementById('siteNav');this.setAttribute('aria-expanded',n.classList.toggle('is-open'))">
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M4 7h16M4 12h16M4 17h16"/></svg>
            </button>
        </div>
    </header>

    <form id="form1" runat="server">
        <main class="center-page">
            <div class="sub-card verify-card unsub-card">
                <asp:Literal ID="litIcon" runat="server"></asp:Literal>
                <h1><asp:Literal ID="litTitle" runat="server" Text="Unsubscribe"></asp:Literal></h1>
                <p><asp:Label ID="lblStatus" runat="server"></asp:Label></p>

                <asp:Panel ID="pnlChoose" runat="server" Visible="false" CssClass="unsub-choices">
                    <asp:Button ID="btnEmails" runat="server" CssClass="btn btn-primary btn-lg" Text="Stop emails, keep phone alerts" OnClick="btnEmails_Click" Visible="false" />
                    <asp:Button ID="btnAll" runat="server" CssClass="btn btn-primary btn-lg" Text="Unsubscribe" OnClick="btnAll_Click" />
                    <asp:Literal ID="litAllNote" runat="server"></asp:Literal>
                    <a href="/" class="btn btn-ghost btn-lg">Keep my alerts</a>
                </asp:Panel>

                <asp:Panel ID="pnlDone" runat="server" Visible="false">
                    <a href="/" class="btn btn-primary btn-lg">Go to the live map</a>
                    <p class="fine" style="margin-top:18px">Changed your mind? <a href="/#subscribe">Sign up for alerts again</a>. It takes a minute.</p>
                </asp:Panel>

                <p class="fine" style="margin-top:22px">Questions? Email <a href="mailto:info@wildfirecheck.com">info@wildfirecheck.com</a>.</p>
            </div>
        </main>
    </form>
</body>
</html>
