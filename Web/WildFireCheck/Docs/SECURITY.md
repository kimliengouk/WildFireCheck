# WildFireCheck – security & flood protection

## What the site now does by itself
- **Rate limits per visitor IP** (RequestGuard.cs): 40 requests / 10 s, 150 / minute, 60 POSTs / minute for pages and
  handlers (images/CSS/JS are not counted). Over the limit → "429 Too many requests". Sustained abuse → banned 15 min.
  Signed-in admins and localhost are never limited. Settings: `Guard:*` in Web.config (`Guard:Enabled=false` turns it off).
- **Scanner blocking**: probes for wp-login.php, .env, .git, phpmyadmin, backup files, etc. get an instant 404;
  5 probes → banned.
- **Form limits**: sign-up 4/hour per IP and 2 per 15 min per email; code checks 8–10 per 15 min; community updates
  5 per 10 min; DIY guide code re-send once per 30 min per email; installation requests 5/hour; visitor beacons 40/min.
  Bots that fill hidden "honeypot" fields are silently ignored.
- **Caching**: the nearest-fires list is cached 60 s per location, so floods hit memory, not MySQL.
- **Request size**: 4 MB max body; long URLs rejected.
- **Background jobs**: fire refresh, matching and alert sending can't overlap (no duplicate alert emails);
  fixed a timer that could silently stop; TLS certificate checking re-enabled (TLS 1.2).
- **Headers**: HSTS (on HTTPS), nosniff, frame protection, referrer policy, basic Content-Security-Policy,
  Server/X-Powered-By/X-AspNet-Version removed. Cookies are HttpOnly, SameSite=Lax, and Secure on HTTPS.
- **Logs** (App_Data, never served): security_log.txt (bans), error_log.txt (unhandled errors, capped), admin_log.txt.

## Strongly recommended (outside the code)
1. **Put Cloudflare (free plan) in front of the site.** Application code can't stop a large network-level DDoS;
   Cloudflare absorbs it before it reaches your server. After switching DNS to Cloudflare, set
   `<add key="TrustProxyHeaders" value="cloudflare" />` in Web.config so limits use the real visitor IP.
   Useful Cloudflare settings: Bot Fight Mode on; a rate-limiting rule for /InstallRequest.ashx and /Admin/*.
2. **Change the passwords that have been stored in source files** (MySQL in Web.config, SMTP "utf8mb4" in the .cs
   files) and keep Web.config out of any public repository.
3. **Admin password**: 12+ characters, unique. Logins lock for 15 min after 5 failures per IP.
4. If your host offers IIS "Dynamic IP Restrictions", it can be enabled as an extra layer (not required).

## If you are ever blocked yourself
Limits reset within a minute; a ban lasts 15 minutes. Signing in to /Admin exempts you. Restarting the app clears all bans.

## Crawlers, scrapers and scanners (CrawlerGuard.cs)

Only the search engines ticked in **Admin > Settings > Search engines & crawlers** may crawl the site (Google and Bing by default).
The check runs on every request, including .html pages and images (the `CrawlerGuard` module in Web.config).

- Google, Bing, Apple, Yandex and Baidu are verified by DNS (reverse + forward lookup), so a scraper can't pretend to be Googlebot.
- Anything that identifies as a bot, script, SEO tool, AI crawler or scanner (curl, python, HeadlessChrome, AhrefsBot, GPTBot, ...) gets 403.
- Requests with no user agent get 403 (can be turned off).
- More than 60 pages a minute from one IP (scrapers posing as browsers) blocks that IP for 15 minutes (0 = off).
- Extra block / allow lists: IP addresses, ranges (1.2.3.0/24) or user-agent words.
- robots.txt is generated from the same settings while protection is on (the robots.txt file on disk is used when it is off).
- Always let through: /.well-known/ (SSL certificate renewal) and EmailTrack.ashx (email open tracking).
- Every block is written to App_Data/security_log.txt; the last 100 are listed in Admin > Settings.
- Not affected: normal visitors and the iPhone / Android apps.
- Google PageSpeed / Lighthouse tests are blocked too; add "Lighthouse" to "Always allow" when you want to run one.

## Chat videos and GIFs (CommunityMedia.cs)

- The file type is checked from the file's first bytes (MP4/MOV, WebM, GIF), never from its name.
- Videos: up to 50 MB and 3 minutes. Every metadata box in MP4/MOV files (udta, meta, uuid, XMP) is renamed to "free"
  and filled with zeros, which removes the GPS location phones store in videos. The iPhone app also converts videos
  to H.264 MP4 without metadata before uploading.
- GIFs: up to 10 MB; a size x frames limit rejects GIF "bombs". A still GIF is treated as a photo (re-encoded).
- Limits per person: 6 videos an hour / 15 a day, plus the photo limits.
- Web.config allows 55 MB uploads only for CommunityApi.ashx; the rest of the site keeps the 4 MB limit.
- Voice messages (phone apps): sound-only MP4/M4A (no video track), up to 10 MB and 5 minutes, same metadata wipe; stored as .m4a.
- Voice messages (website): 16-bit PCM WAV recorded in the browser (16 kHz mono, plays everywhere), up to 10 MB / 5 minutes;
  the server rebuilds the file with only its "fmt " and "data" parts. Web.config allows the microphone for this site only (Permissions-Policy microphone=(self)).
- Files are stored in App_Data/community-images and served by CommunityImage.ashx only while the message is visible.

## Unsubscribe links (Unsubscribe.cs, Unsubscribe.aspx)

- Alert and message emails carry a personal link: /Unsubscribe?e=EMAIL&t=SIGNATURE. The signature (HMAC with a random
  secret stored in site_settings as Unsub:Secret) means a link only works for its own address.
- Opening the link changes nothing until the person clicks a button (email scanners open links automatically).
- The List-Unsubscribe and List-Unsubscribe-Post headers (RFC 8058) give Gmail, Yahoo and Apple Mail a one-click
  Unsubscribe button; it posts to the same link. Gmail and Yahoo require this for senders of bulk email.
- Unsubscribed addresses are kept in email_unsubscribes so admin messages aren't emailed to them; signing up again clears it.

## Rate limits and admins (2026-12-08)

- Signed-in admins (valid .WFCADMIN cookie) and the /Admin/ pages are never blocked by RequestGuard bans or by
  CrawlerGuard. The admin sign-in page keeps its own lockout after repeated failed attempts.
- Rate limits count per person when they are signed in to chat (website cookie or phone-app token), not only per IP,
  so a household, office or school behind one internet connection doesn't share one allowance. The IP as a whole
  still has a ceiling of 4x the per-person limits. Anonymous visitors are counted per IP as before.
- A ban or block lives in memory only: recycling the IIS app pool (or saving Web.config) clears it at once.

