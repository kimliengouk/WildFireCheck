<%@ Page Language="C#" AutoEventWireup="true" CodeBehind="Default.aspx.cs" Inherits="WildFireCheck.WildFireAlert" Async="true" %>
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>Wildfire Near Me – Live Fire Map &amp; Free Email Alerts | WildFireCheck</title>
    <meta name="description" content="Is there a wildfire near you? Check a live fire map by ZIP code or location and get free email alerts when a new fire is detected near your ZIP code. Built in Yorba Linda, California." />
    <link rel="canonical" href="https://www.wildfirecheck.com/" />
    <meta name="robots" content="index, follow, max-image-preview:large" />
    <meta name="theme-color" content="#16110e" />

    <%-- Social sharing --%>
    <meta property="og:type" content="website" />
    <meta property="og:site_name" content="WildFireCheck" />
    <meta property="og:url" content="https://www.wildfirecheck.com/" />
    <meta property="og:title" content="Wildfire near me? Live map &amp; free email alerts – WildFireCheck" />
    <meta property="og:description" content="Check for wildfires near your ZIP code and get a free email when a new fire is detected near your ZIP code." />
    <meta property="og:image" content="https://www.wildfirecheck.com/Media/og-image.jpg" />
    <meta property="og:image:width" content="1200" />
    <meta property="og:image:height" content="630" />
    <meta property="og:image:alt" content="WildFireCheck – free wildfire alerts near your home" />
    <meta property="og:locale" content="en_US" />
    <meta name="twitter:card" content="summary_large_image" />
    <meta name="twitter:title" content="Wildfire near me? Live map &amp; free email alerts" />
    <meta name="twitter:description" content="Check for wildfires near your ZIP code and get a free email when a fire is detected near your ZIP code." />
    <meta name="twitter:image" content="https://www.wildfirecheck.com/Media/og-image.jpg" />

    <%-- Local / geo signals --%>
    <meta name="geo.region" content="US-CA" />
    <meta name="geo.placename" content="Yorba Linda, California" />
    <meta name="geo.position" content="33.8886;-117.8131" />
    <meta name="ICBM" content="33.8886, -117.8131" />

    <%-- Icons + installable web app --%>
    <link rel="icon" href="/Media/wildfirecheckicon.ico" sizes="any" />
    <link rel="icon" href="/Media/icon-192.png" type="image/png" sizes="192x192" />
    <link rel="apple-touch-icon" href="/Media/apple-touch-icon.png" />
    <link rel="manifest" href="/site.webmanifest" />

    <%-- PERF: warm up connections used right after first paint --%>
    <link rel="preconnect" href="https://fonts.googleapis.com" />
    <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin="anonymous" />
    <link rel="preconnect" href="https://services9.arcgis.com" crossorigin="anonymous" />
    <link rel="preconnect" href="https://js.arcgis.com" crossorigin="anonymous" />
    <link rel="dns-prefetch" href="https://nominatim.openstreetmap.org" />
    <link rel="dns-prefetch" href="https://basemaps-api.arcgis.com" />

    <%-- PERF: site CSS is small and cached for a year; web fonts load without blocking render --%>
    <link rel="stylesheet" href="/style/css/wfc.css?v=20261026c" />
    <link rel="preload" as="style" href="https://fonts.googleapis.com/css2?family=Inter:wght@400;500;600;700&amp;family=Manrope:wght@700;800&amp;display=swap" onload="this.onload=null;this.rel='stylesheet'" />
    <noscript><link rel="stylesheet" href="https://fonts.googleapis.com/css2?family=Inter:wght@400;500;600;700&amp;family=Manrope:wght@700;800&amp;display=swap" /></noscript>

    <%-- Server control IDs handed to the client script + early stubs for ASP.NET startup scripts --%>
    <script>
        window.WFC = {
            hdnLat: '<%= hdnLat.ClientID %>',
            hdnLon: '<%= hdnLon.ClientID %>',
            hdnRadius: '<%= hdnRadius.ClientID %>',
            subZip: '<%= txtZip.ClientID %>',
            subLat: '<%= hdnLatitude.ClientID %>',
            subLon: '<%= hdnLongitude.ClientID %>',
            refreshBtn: '<%= btnInternalRefresh.ClientID %>',
            selectedFire: '<%= hdnSelectedFireName.ClientID %>',
            commentBox: '<%= txtComment.ClientID %>',
            timer: '<%= Timer1.ClientID %>',
            defaultRadius: 5
        };
        window.closeCommentModal = function () { };
        window.wfcShowFires = function () { };
        window.WFCApp = { busy: function () { return true; } };
    </script>
    <script src="/style/js/wfc-app.js?v=20261026c" defer></script>
    <script src="/style/js/wfc-smoke.js?v=20261021" defer></script>

    <%-- Structured data: organization, website, web app and FAQ (mirrors the visible FAQ section) --%>
    <script type="application/ld+json">
    {
      "@context": "https://schema.org",
      "@graph": [
        {
          "@type": "Organization",
          "@id": "https://www.wildfirecheck.com/#org",
          "name": "WildFireCheck",
          "url": "https://www.wildfirecheck.com/",
          "logo": "https://www.wildfirecheck.com/Media/icon-512.png",
          "email": "info@wildfirecheck.com",
          "description": "Community-run wildfire awareness platform providing a live wildfire map and free email alerts when a fire is detected near a subscriber's home.",
          "address": { "@type": "PostalAddress", "addressLocality": "Yorba Linda", "addressRegion": "CA", "postalCode": "92887", "addressCountry": "US" },
          "areaServed": [ { "@type": "State", "name": "California" }, { "@type": "Country", "name": "United States" } ]
        },
        {
          "@type": "WebSite",
          "@id": "https://www.wildfirecheck.com/#website",
          "url": "https://www.wildfirecheck.com/",
          "name": "WildFireCheck",
          "inLanguage": "en-US",
          "publisher": { "@id": "https://www.wildfirecheck.com/#org" },
          "potentialAction": {
            "@type": "SearchAction",
            "target": "https://www.wildfirecheck.com/?zip={zip}",
            "query-input": "required name=zip"
          }
        },
        {
          "@type": "WebApplication",
          "name": "WildFireCheck wildfire map and alerts",
          "url": "https://www.wildfirecheck.com/",
          "applicationCategory": "UtilitiesApplication",
          "operatingSystem": "Any (web browser)",
          "isAccessibleForFree": true,
          "offers": { "@type": "Offer", "price": "0", "priceCurrency": "USD" },
          "featureList": "Wildfire search by ZIP code or current location; adjustable search radius; nearest reported fires with acres burned, containment and wind; free email alerts within 5–50 miles of a ZIP code; community fire updates",
          "provider": { "@id": "https://www.wildfirecheck.com/#org" }
        },
        {
          "@type": "FAQPage",
          "mainEntity": [
            { "@type": "Question", "name": "How do I check if there is a wildfire near me?",
              "acceptedAnswer": { "@type": "Answer", "text": "Enter your ZIP code or tap “Use my current location” on WildFireCheck.com. The site checks active U.S. fire incidents and burn perimeters reported in the last 7 days within the radius you choose (1–100 miles) and lists the closest reported fires." } },
            { "@type": "Question", "name": "When will I get a wildfire email alert?",
              "acceptedAnswer": { "@type": "Answer", "text": "After you subscribe and verify your email, WildFireCheck emails you when a newly detected fire is within the radius you chose (5, 10, 25 or 50 miles) of your ZIP code or location. Each alert includes distance and direction, wind, acres burned and containment." } },
            { "@type": "Question", "name": "Is WildFireCheck free?",
              "acceptedAnswer": { "@type": "Answer", "text": "Yes. The map and email alerts are free. The project is community-run and supported by voluntary donations." } },
            { "@type": "Question", "name": "Is a WildFireCheck alert an official evacuation notice?",
              "acceptedAnswer": { "@type": "Answer", "text": "No. Alerts are informational and based on public data that can be delayed. Also register for your county’s official emergency alerts (for example AlertOC in Orange County or Alert LA County) and always follow evacuation orders from local authorities." } },
            { "@type": "Question", "name": "Which areas does WildFireCheck cover?",
              "acceptedAnswer": { "@type": "Answer", "text": "Any U.S. location where fires are reported to national wildfire systems. The project was built in Yorba Linda, California, and is used most in Southern California, including Orange County and Los Angeles County." } }
          ]
        }
      ]
    }
    </script>
    <script src="/style/js/wfc-track.js?v=20261020" defer></script>
</head>
<body>

    <!-- Location risk bar (text/state set by wfc-app.js) -->
    <div id="alert-ast-desktop-header" class="risk-bar is-checking" role="status" aria-live="polite">
        <span class="dot" aria-hidden="true"></span>
        <span id="riskText">Checking wildfire activity near you…</span>
    </div>

    <!-- Navigation -->
    <header class="site-nav" id="siteNav">
        <div class="wrap">
            <a class="brand" href="/" title="WildFireCheck home">
                <img src="/Media/wildfirecheck-log.png" width="158" height="38" alt="WildFireCheck" />
            </a>
            <nav class="nav-links" aria-label="Main">
                <a href="#live">Live map</a>
                <a href="/community.html">Community</a>
                <a href="#subscribe">Email alerts</a>
                <a href="#protect">Protect your home</a>
                <a href="/wildfire-home-protection-resources.html">Resources</a>
            </nav>
            <div class="nav-actions">
                <button type="button" class="btn btn-ghost" data-open-modal="aboutPopup">
                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10z"/></svg>
                    Support
                </button>
                <a class="btn btn-primary" href="#subscribe">Get alerts</a>
            </div>
            <button type="button" class="nav-toggle" id="navToggle" aria-label="Open menu" aria-expanded="false">
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M4 7h16M4 12h16M4 17h16"/></svg>
            </button>
        </div>
    </header>

    <form id="wildfirealerform" runat="server">
        <asp:ScriptManager ID="ScriptManager1" runat="server" ScriptMode="Release" EnablePartialRendering="true"></asp:ScriptManager>
        <asp:HiddenField ID="hdnLat" runat="server" Value="0" />
        <asp:HiddenField ID="hdnLon" runat="server" Value="0" />
        <asp:HiddenField ID="hdnRadius" runat="server" Value="5" />
        <asp:Button ID="btnInternalRefresh" runat="server" OnClick="btnInternalRefresh_Click" style="display:none;" UseSubmitBehavior="false" />

        <main>
            <!-- ============ LIVE CHECK ============ -->
            <section id="live" class="live hero-smoke">
                <canvas id="smokeCanvas" class="smoke-canvas" aria-hidden="true"></canvas>
                <div class="wrap">
                    <div class="live-head">
                        <div>
                            <div class="eyebrow">Live wildfire check</div>
                            <h1>Is there a wildfire near you?</h1>
                            <p>Search a ZIP code or use your location. We check active U.S. fire incidents and burn perimeters reported in the last 7 days.</p>
                        </div>
                        <div class="live-updated"><span class="dot" aria-hidden="true"></span>Refreshes every 5 min</div>
                    </div>

                    <div class="live-grid">
                        <!-- Control + results panel -->
                        <aside class="panel" aria-label="Wildfire search">
                            <div class="panel-section">
                                <label class="field-label" for="zipInput">ZIP code</label>
                                <div class="search-row">
                                    <input type="text" id="zipInput" class="input" placeholder="e.g. 92887" inputmode="numeric" autocomplete="postal-code" />
                                    <button type="button" class="btn btn-dark" id="btnZip">
                                        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/></svg>
                                        Check
                                    </button>
                                </div>
                                <button type="button" class="btn locate-btn" id="btnLocate">
                                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="3"/><circle cx="12" cy="12" r="8"/><path d="M12 2v2M12 20v2M2 12h2M20 12h2"/></svg>
                                    Use my current location
                                </button>

                                <div class="radius">
                                    <div class="radius-top">
                                        <label for="radiusSlider">Search radius</label>
                                        <output id="radiusOut" for="radiusSlider"><span id="radiusValue">5</span> mi</output>
                                    </div>
                                    <input type="range" id="radiusSlider" class="range" min="1" max="100" value="5" step="1" />
                                    <div class="radius-scale"><span>1 mi</span><span>50</span><span>100 mi</span></div>
                                </div>
                            </div>

                            <!-- Results: status + fire list scroll together (visible scrollbar), controls above stay put -->
                            <div class="panel-results" id="panelResults" tabindex="0" aria-label="Fire results">
                            <div class="panel-section">
                                <div id="wildfireMessage" class="status is-checking" role="status" aria-live="polite">
                                    <div class="status-icon" aria-hidden="true">
                                        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M21 12a9 9 0 1 1-6.2-8.6"/></svg>
                                    </div>
                                    <div><strong>Finding your location…</strong>Allow location access, or search by ZIP code.</div>
                                </div>
                            </div>

                            <div class="fires-head">
                                <div class="fires-title">
                                    <h2>Reported fires <span class="count-pill" id="fireCount" hidden>0</span></h2>
                                    <div class="fires-sub" id="fireListSub">Last 7 days</div>
                                </div>
                                <div class="fires-sort" role="group" aria-label="Sort fires">
                                    <button type="button" data-sort="new" aria-pressed="true">Newest</button>
                                    <button type="button" data-sort="near" aria-pressed="false">Closest</button>
                                </div>
                            </div>
                            <div class="fires-scroll" id="fireList">
                                <div id="fireListPlaceholder" class="empty-state">
                                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 2c1 3.5 5 6 5 11a5 5 0 0 1-10 0c0-2.2 1-3.8 2-5 .3 1.6 1.2 2.6 2.3 3C10.6 8.6 11 5 12 2z"/></svg>
                                    <strong>No location yet</strong>
                                    Share your location or search a ZIP code to list the closest fires.
                                </div>

                                <asp:UpdatePanel ID="UpdatePanel1" runat="server" UpdateMode="Conditional">
                                    <Triggers>
                                        <asp:AsyncPostBackTrigger ControlID="btnInternalRefresh" EventName="Click" />
                                    </Triggers>
                                    <ContentTemplate>
                                        <asp:Timer ID="Timer1" runat="server" Interval="300000" OnTick="Timer1_Tick"></asp:Timer>
                                        <asp:GridView ID="newwildfirelist" runat="server" AutoGenerateColumns="False" CssClass="fire-grid" ShowHeader="False" EnableViewState="false" GridLines="None" BorderWidth="0" CellPadding="0" CellSpacing="0">
                                            <EmptyDataTemplate>
                                                <div class="empty-state">
                                                    <strong>No fires reported in the last 7 days</strong>
                                                    Nothing within your search radius. Try a larger radius, or subscribe and we'll email you if one is detected.
                                                </div>
                                            </EmptyDataTemplate>
                                            <Columns>
                                                <asp:TemplateField>
                                                    <ItemTemplate>
                                                        <article class="fire-card" tabindex="0"
                                                            data-time='<%# SortTime(Eval("discovery_time")) %>'
                                                            data-dist='<%# RawNum(Eval("distance")) %>'
                                                            data-lat='<%#: Eval("latitude") %>'
                                                            data-lng='<%#: Eval("longitude") %>'
                                                            data-fire='<%#: Eval("fire_name") %>'
                                                            data-comments='hiddenComments_<%# Container.DataItemIndex %>'>
                                                            <div class="fire-card-top">
                                                                <a href="#" class="fire-name js-focus"><%#: Eval("fire_name") %></a>
                                                                <span class="fire-dist"><%# Miles(Eval("distance")) %></span>
                                                            </div>
                                                            <div class="fire-meta">Discovered <%# When(Eval("discovery_time")) %> &middot; ZIP <%# Dash(Eval("zipcode")) %></div>
                                                            <div class="fire-stats">
                                                                <div class="fire-stat"><span>Acres</span><b><%# Acres(Eval("area_acres_burned")) %></b></div>
                                                                <div class="fire-stat"><span>Contained</span><b><%# Dash(Eval("percent_contained")) %></b></div>
                                                                <div class="fire-stat"><span>Wind</span><b><%# Wind(Eval("wind_speed"), Eval("wind_direction")) %></b></div>
                                                            </div>
                                                            <div class="fire-foot">
                                                                <div class="fire-updates"><%# GetLatestComments(Eval("fire_name").ToString()) %></div>
                                                                <a href="#" class="fire-comments-btn js-comments" aria-label="Community updates">
                                                                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M21 12a8 8 0 0 1-11.6 7.1L4 20l1-4.6A8 8 0 1 1 21 12z"/></svg>
                                                                    <%# GetCommentCount(Eval("fire_name").ToString()) %>
                                                                </a>
                                                            </div>
                                                            <div id="hiddenComments_<%# Container.DataItemIndex %>" hidden>
                                                                <%# GetAllCommentsForModal(Eval("fire_name").ToString()) %>
                                                            </div>
                                                        </article>
                                                    </ItemTemplate>
                                                </asp:TemplateField>
                                            </Columns>
                                        </asp:GridView>
                                    </ContentTemplate>
                                </asp:UpdatePanel>
                            </div>
                            </div>
                            <button type="button" class="results-more" id="resultsMore" hidden aria-label="Scroll down to see more fires">
                                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg>
                                More fires
                            </button>
                        </aside>

                        <!-- Map -->
                        <div class="map-card" id="mapCard">
                            <div id="viewDiv" aria-label="Wildfire map"></div>
                            <noscript><p class="map-note">Turn on JavaScript to see the live wildfire map.</p></noscript>
                            <div class="map-legend" aria-hidden="true">
                                <span><i style="background:#2f5fd0"></i>You</span>
                                <span><i style="background:rgba(238,90,43,.35);border:2px solid #ee5a2b"></i>Search radius</span>
                                <span><i style="background:#c62828"></i>Fire incident</span>
                            </div>
                        </div>
                    </div>
                </div>
            </section>

            <!-- ============ COMMUNITY (filled by wfc-app.js once a location is known) ============ -->
            <section id="community" class="section-tight" aria-labelledby="cmHomeTitle">
                <div class="wrap">
                    <div class="cm-home" style="margin-top:0">
                        <div class="cm-home-head">
                            <div>
                                <h3 id="cmHomeTitle">Neighborhood chats near you</h3>
                                <p id="cmHomeSub">Share what you're seeing and check on neighbors during fire season.</p>
                            </div>
                            <a class="btn btn-primary" href="/community.html" id="cmHomeBtn">Open community chat</a>
                        </div>
                        <div class="cm-home-list" id="cmHomeList"></div>
                    </div>
                </div>
            </section>

            <!-- ============ SUBSCRIBE ============ -->
            <section id="subscribe" class="section bg-surface">
                <div class="wrap subscribe-grid">
                    <div>
                        <div class="eyebrow">Free email alerts</div>
                        <h2>Know when a fire starts near your home</h2>
                        <p class="lead">Wildfires can spread fast. We watch national fire data around the clock and email you when a new fire is detected within the radius you choose around your ZIP code, with distance, wind and containment details.</p>
                        <ol class="steps">
                            <li><span class="n">1</span><div><b>Enter your email, ZIP code and alert radius</b><span>No street address needed. Or tap &ldquo;Use my current location&rdquo;.</span></div></li>
                            <li><span class="n">2</span><div><b>Confirm with the code we email you</b><span>One quick step so alerts reach the right inbox.</span></div></li>
                            <li><span class="n">3</span><div><b>Get alerted when a fire is within your radius</b><span>Email only. No app, no account, no spam.</span></div></li>
                        </ol>
                    </div>

                    <div class="sub-card">
                        <h2 class="sub-title"><asp:Label ID="lbMessageTittle" runat="server" Text="Subscribe to wildfire alerts"></asp:Label></h2>

                        <asp:UpdatePanel ID="upSubscribe2" runat="server" UpdateMode="Conditional">
                            <ContentTemplate>
                                <asp:Panel ID="lbSubscribeArea" runat="server" CssClass="sub-area" DefaultButton="btnSubscribe">
                                    <p class="sub-desc">Free. We email you only when a fire is detected near your ZIP code. No street address needed.</p>
                                    <asp:Label ID="Label1" runat="server" Visible="false"></asp:Label>

                                    <label class="field">
                                        <span class="field-label">Email address</span>
                                        <asp:TextBox ID="txtEmail" runat="server" TextMode="Email" CssClass="input" placeholder="you@example.com" autocomplete="email"></asp:TextBox>
                                        <asp:RequiredFieldValidator ID="rfvEmail" runat="server" ControlToValidate="txtEmail"
                                            ErrorMessage="Required" Display="Dynamic" CssClass="req" ValidationGroup="SubGroup" />
                                    </label>

                                    <div class="sub-row">
                                        <label class="field sub-zip">
                                            <span class="field-label">ZIP code</span>
                                            <asp:TextBox ID="txtZip" runat="server" CssClass="input" placeholder="92887" autocomplete="postal-code" inputmode="numeric" MaxLength="5"></asp:TextBox>
                                            <asp:RequiredFieldValidator ID="rfvZip" runat="server" ControlToValidate="txtZip"
                                                ErrorMessage="Required" Display="Dynamic" CssClass="req" ValidationGroup="SubGroup" />
                                        </label>
                                        <label class="field sub-radius">
                                            <span class="field-label">Alert radius</span>
                                            <asp:DropDownList ID="ddlRadius" runat="server" CssClass="input">
                                                <asp:ListItem Value="5" Selected="True">5 miles</asp:ListItem>
                                                <asp:ListItem Value="10">10 miles</asp:ListItem>
                                                <asp:ListItem Value="25">25 miles</asp:ListItem>
                                                <asp:ListItem Value="50">50 miles</asp:ListItem>
                                            </asp:DropDownList>
                                        </label>
                                    </div>
                                    <button type="button" class="sub-locate" id="btnSubLocate">
                                        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3"/><circle cx="12" cy="12" r="8"/></svg>
                                        <span>Use my current location</span>
                                    </button>
                                    <p class="sub-locmsg" id="subLocMsg" role="status" hidden></p>

                                    <asp:Button ID="btnSubscribe" runat="server" Text="Subscribe to alerts" CssClass="btn btn-primary btn-lg btn-block"
                                        OnClick="btnSubscribe_Click" ValidationGroup="SubGroup"
                                        OnClientClick="if (!WFCApp.busy(this, 'SubGroup', 'Sending code…')) return false;" />

                                    <%-- spam trap: hidden from people; bots that fill it are ignored --%>
                                    <div class="hp" aria-hidden="true"><label>Leave this empty <input type="text" name="wfc_hp" tabindex="-1" autocomplete="off" /></label></div>
                                    <%-- filled by "Use my current location" (exact point); empty = use the ZIP code's centre --%>
                                    <asp:HiddenField ID="hdnLatitude" runat="server" />
                                    <asp:HiddenField ID="hdnLongitude" runat="server" />
                                </asp:Panel>

                                <asp:Panel ID="lbConfirmArea" runat="server" Visible="false" CssClass="sub-area" DefaultButton="bttsubmit">
                                    <p class="sub-desc">Check your inbox (and spam folder) for an email from WildFireCheck. Enter the 6-digit code below, or click the link in the email.</p>
                                    <label class="field">
                                        <span class="field-label">Verification code</span>
                                        <asp:TextBox ID="confirmCode" runat="server" CssClass="input code-input" placeholder="••••••" autocomplete="one-time-code" MaxLength="12"></asp:TextBox>
                                    </label>
                                    <asp:Button ID="bttsubmit" runat="server" Text="Verify &amp; activate alerts" CssClass="btn btn-primary btn-lg btn-block"
                                        OnClick="btnSubmit_Click" CausesValidation="false" OnClientClick="if (!WFCApp.busy(this, null, 'Verifying…')) return false;" />
                                    <p class="sub-alt"><asp:LinkButton ID="lnkChangeEmail" runat="server" OnClick="lnkChangeEmail_Click" CausesValidation="false">Use a different email</asp:LinkButton></p>
                                </asp:Panel>

                                <asp:Label ID="lblMessage" runat="server" CssClass="form-msg"></asp:Label>
                            </ContentTemplate>
                        </asp:UpdatePanel>

                        <p class="fine">
                            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/></svg>
                            Your location is never shared (<a href="/privacy-policy.html">privacy policy</a>). Alerts are informational. Always follow official evacuation orders from local authorities.
                        </p>
                    </div>
                </div>
            </section>

            <!-- ============ PROTECT ============ -->
            <section id="protect" class="section">
                <div class="wrap">
                    <div class="section-head">
                        <div class="eyebrow">Be ready before it starts</div>
                        <h2>Protect your home from wildfire</h2>
                        <p>Early warning is step one. These tools and guides help you act on it.</p>
                    </div>

                    <div class="cards">
                        <a class="card" href="/wildfire-alerts.html">
                            <div class="card-icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="5" width="18" height="14" rx="2"/><path d="m3 7 9 6 9-6"/></svg></div>
                            <h3>Wildfire email alerts</h3>
                            <p>Timely notifications when a fire is detected near your location, with wind direction and distance to your home.</p>
                            <span class="card-link">How alerts work</span>
                        </a>
                        <a class="card" href="/presoak-system.html">
                            <div class="card-icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3s6 6.5 6 11a6 6 0 0 1-12 0c0-4.5 6-11 6-11z"/></svg></div>
                            <h3>360° pre-soak system</h3>
                            <p>Remotely start a 360° sprinkler system to wet down your home and yard. DIY install with no plumbing changes.</p>
                            <span class="card-link">Explore the system</span>
                        </a>
                        <a class="card" href="/installation-service.html#request">
                            <div class="card-icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.5 2.5-2.4-.6-.6-2.4z"/></svg></div>
                            <h3>Installation help</h3>
                            <p>Setup assistance for added convenience and coverage in wildfire-prone areas of Southern California.</p>
                            <span class="card-link">Request help</span>
                        </a>
                    </div>

                    <div class="guide-strip" style="margin-top:20px">
                        <div>
                            <h2>Build your own wildfire protection system</h2>
                            <p>A step-by-step DIY guide covering layout, water sources, sprinklers and smart controls. Free for verified subscribers.</p>
                        </div>
                        <div class="btns">
                            <a class="btn btn-primary" href="/diy-wildfire-protection-system-complete-guide">Read the DIY guide</a>
                            <a class="btn" href="/wildfire-home-protection-resources.html">Safety resources</a>
                        </div>
                    </div>

                    <div class="install-cta">
                        <div class="card-icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.5 2.5-2.4-.6-.6-2.4z"/></svg></div>
                        <div>
                            <h3>Need help installing a pre-soak system?</h3>
                            <p>Request a free site evaluation online. It takes about a minute, and we'll contact you by phone, text or email.</p>
                        </div>
                        <a class="btn btn-primary" href="/installation-service.html#request">Request a free consultation</a>
                    </div>
                </div>
            </section>

            <!-- ============ FAQ (mirrors FAQPage structured data in <head>) ============ -->
            <section id="faq" class="section-tight" aria-labelledby="faqTitle">
                <div class="wrap faq-wrap">
                    <div class="section-head">
                        <div class="eyebrow">Questions</div>
                        <h2 id="faqTitle">Wildfire alerts: common questions</h2>
                    </div>
                    <div class="faq">
                        <details open>
                            <summary>How do I check if there is a wildfire near me?</summary>
                            <p>Enter your ZIP code or tap &ldquo;Use my current location&rdquo; at the top of this page. We check active U.S. fire incidents and burn perimeters reported in the last 7 days within the radius you choose (1&ndash;100 miles) and list the closest reported fires. You can also share a direct link, for example <a href="/?zip=92887">wildfirecheck.com/?zip=92887</a>.</p>
                        </details>
                        <details>
                            <summary>When will I get a wildfire email alert?</summary>
                            <p>After you <a href="#subscribe">subscribe</a> and verify your email, we email you when a newly detected fire is within the radius you chose (5, 10, 25 or 50 miles) of your ZIP code or location. Each alert includes distance and direction, wind, acres burned and containment.</p>
                        </details>
                        <details>
                            <summary>Is WildFireCheck free?</summary>
                            <p>Yes. The map and email alerts are free. The project is community-run and supported by voluntary donations.</p>
                        </details>
                        <details>
                            <summary>Is an alert an official evacuation notice?</summary>
                            <p>No. Alerts are informational and based on public data that can be delayed. Also register for your county&rsquo;s official emergency alerts (for example AlertOC in Orange County or Alert LA County) and always follow evacuation orders from local authorities.</p>
                        </details>
                        <details>
                            <summary>Which areas are covered?</summary>
                            <p>Any U.S. location where fires are reported to national wildfire systems. WildFireCheck was built in Yorba Linda, California, and is used most across Southern California, including Orange County and Los Angeles County.</p>
                        </details>
                    </div>
                </div>
            </section>

            <!-- ============ SUPPORT ============ -->
            <section class="section-tight" style="padding-top:0">
                <div class="wrap">
                    <div class="support-band">
                        <div class="heart"><svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path d="M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10z"/></svg></div>
                        <div>
                            <h3>Community supported</h3>
                            <p>WildFireCheck is run by a local resident. Contributions cover hosting, wildfire data services and development. Donations are not tax-deductible.</p>
                        </div>
                        <button type="button" class="btn btn-dark" id="openAboutPopup" data-open-modal="aboutPopup">Support the project</button>
                    </div>
                </div>
            </section>
        </main>

        <!-- ============ COMMENT MODAL (server controls) ============ -->
        <div id="commentModal" class="modal" role="dialog" aria-modal="true" aria-labelledby="modalTitle">
            <div class="modal-box">
                <button type="button" class="modal-close" data-close-modal aria-label="Close">
                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12"/></svg>
                </button>
                <div class="modal-head">
                    <h3 id="modalTitle">Fire updates</h3>
                    <p>Community reports from nearby residents. Not verified. Always follow official sources.</p>
                </div>
                <div class="modal-body" id="modalCommentsBody"></div>
                <div class="modal-foot">
                    <asp:HiddenField ID="hdnSelectedFireName" runat="server" />
                    <asp:TextBox ID="txtComment" runat="server" TextMode="MultiLine" Rows="3" CssClass="input" aria-label="Your update" placeholder="Share what you're seeing: smoke, road closures, evacuation notices…" MaxLength="500"></asp:TextBox>
                    <asp:Button ID="btnSaveComment" runat="server" Text="Post update" CssClass="btn btn-primary btn-block" style="margin-top:10px"
                        OnClientClick="this.disabled=true; this.value='Posting…';" UseSubmitBehavior="false" OnClick="btnSaveComment_Click" />
                </div>
            </div>
        </div>
    </form>

    <!-- ============ SUPPORT / ABOUT MODAL (outside server form: contains PayPal form) ============ -->
    <div id="aboutPopup" class="modal" role="dialog" aria-modal="true" aria-labelledby="aboutTitle">
        <div class="modal-box">
            <button type="button" class="modal-close close-popup" data-close-modal aria-label="Close">
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12"/></svg>
            </button>
            <div class="modal-head">
                <h3 id="aboutTitle">Help keep WildFireCheck running</h3>
            </div>
            <div class="modal-body">
                <p>WildFireCheck is a community-run informational platform that helps you stay informed and prepared. It provides visibility into nearby wildfire activity, optional email notifications, and step-by-step resources like the <a href="/diy-wildfire-protection-system-complete-guide">DIY Wildfire Protection System Guide</a> and <a href="/wildfire-home-protection-resources.html">Wildfire Home Protection Resources</a>.</p>
                <p>Wildfires can change quickly, and no technology is perfect. WildFireCheck exists to support awareness, readiness and community resilience. Contributions directly support hosting, wildfire data services and ongoing development. Donations are not tax-deductible.</p>

                <form action="https://www.paypal.com/ncp/payment/464QZTLC5RHBQ" method="post" target="_blank">
                    <input type="hidden" name="currency_code" value="USD" />
                    <button type="submit" class="btn paypal-btn btn-lg btn-block">Donate with PayPal</button>
                </form>
                <div class="donate-options">
                    <div class="donate-qr"><img data-src="/Media/zelle-support.png" width="350" height="350" alt="Zelle QR code for donations" />Zelle</div>
                    <div class="donate-qr"><img data-src="/Media/venmo-support.png" width="350" height="350" alt="Venmo QR code for donations" />Venmo</div>
                </div>
            </div>
        </div>
    </div>

    <!-- ============ FOOTER ============ -->
    <footer class="site-footer">
        <div class="wrap">
            <div class="footer-grid">
                <div class="footer-brand">
                    <img src="/Media/wildfirecheck-log.png" width="150" height="36" alt="WildFireCheck" loading="lazy" />
                    <p>A community wildfire safety network. Built and maintained by a Yorba Linda resident, CA 92887.</p>
                </div>
                <div>
                    <h4>WildFireCheck</h4>
                    <ul>
                        <li><a href="#live">Live wildfire map</a></li>
                        <li><a href="/wildfire-alerts.html">Email alerts</a></li>
                        <li><a href="/presoak-system.html">360° pre-soak system</a></li>
                        <li><a href="/installation-service.html">Installation service</a></li>
                    </ul>
                </div>
                <div>
                    <h4>Learn &amp; contact</h4>
                    <ul>
                        <li><a href="/diy-wildfire-protection-system-complete-guide">DIY protection guide</a></li>
                        <li><a href="/community.html">Neighborhood community chat</a></li>
                        <li><a href="/wildfire-home-protection-resources.html">Home protection resources</a></li>
                        <li><a href="mailto:info@wildfirecheck.com?subject=WildFireCheck">info@wildfirecheck.com</a></li>
                    </ul>
                </div>
            </div>
            <div class="footer-bottom">
                <span>&copy; 2025&ndash;<%= DateTime.Now.Year %> WildFireCheck. All rights reserved.</span>
                <span class="footer-legal"><a href="/privacy-policy.html">Privacy policy</a> &middot; <a href="/community-guidelines.html">Community rules</a></span>
                <span>Informational only. Always follow official evacuation orders.</span>
            </div>
        </div>
    </footer>

    <button type="button" class="to-top" id="myBtn" aria-label="Back to top">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 19V5M5 12l7-7 7 7"/></svg>
    </button>

</body>
</html>
