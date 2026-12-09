# WildFireCheck — Go-Live Checklist

Work top to bottom. Tick each box before moving on.

## 1. Before publishing (on your PC)
- [ ] **Back up the live site**: download the current site files (via FTP/Plesk) and export the MySQL database.
- [ ] Open the solution in Visual Studio, set the configuration to **Release**, and **Build → Rebuild Solution**. Fix any compile errors. (This code was never compiled outside Visual Studio.)
- [ ] Run it locally (F5) and test:
  - [ ] Homepage loads, smoke animation plays, map loads, ZIP search finds fires
  - [ ] Subscribe → verification code email arrives → Verify page works
  - [ ] DIY guide page opens
  - [ ] Installation request form sends both emails
  - [ ] Community: sign in with email code, create a group, post a message and a photo
  - [ ] Admin: /Admin/Login.aspx, every tab opens
- [ ] After going live, sign in and create a personal **owner** account under Admin users (with your email), so you can use "Forgot password" later.
- [ ] **Admin password**: with AdminPasswordHash empty, /Admin/Login.aspx shows setup mode. Generate the hash, paste it into `Web.config` → `AdminPasswordHash`, set `AdminUsername`.
- [ ] **Change these passwords at your host. They've been stored in project files and zip copies, so treat them as exposed:**
  - [ ] MySQL user `giplu_kutbeilev` (wildfirecheck database) → new password in the `Web.config` connection string
  - [ ] Email `info@wildfirecheck.com` → new password in `Smtp:Password`
  - [ ] If they still exist: the old MySQL accounts and `info@firedynamics.com` email from the old project folder `WildFireCheck\WildFireCheck\`
- [ ] **Delete the old nested folder `WildFireCheck\WildFireCheck\`** (an older project copy with passwords in it) from your PC copy. It isn't published, but never upload it.
- [ ] The `machineKey` in `Web.config` is new. Don't reuse the old one. Everyone is signed out once after the deploy, which is expected.
- [ ] Check the `Smtp:*` settings: Host, Port, User, Password, EnableSsl, From, Owner.
- [x] `requireSSL="true"` is already set: admin sign-in only works over **https://**. Make sure the live site has HTTPS (step 3).
- [ ] Leave `Guard:TrustProxyHeaders` = `false`, unless you put Cloudflare in front of the site. In that case set it to `cloudflare`.

## 2. Database
- [ ] The app creates its new tables automatically on first use. If your host blocks CREATE/ALTER for the app user, run `Docs/database-setup.sql` once in phpMyAdmin.
- [ ] Run `Docs/recommended-indexes.sql` once. It speeds up queries.

## 3. Server / hosting panel
- [ ] Give the app pool identity **write permission on App_Data**. Logs and community photos are stored there.
- [ ] Application pool: .NET CLR v4, Integrated pipeline.
- [ ] Set Idle timeout = 0 and Start mode = AlwaysRunning, if the host allows it. Otherwise add a free uptime monitor (e.g. UptimeRobot) that pings the homepage every 5 minutes. This keeps the fire refresh and alert timers running.
- [ ] Valid HTTPS certificate installed and an http → https redirect turned on.
- [ ] If you get **HTTP 500.19** after upload, the host has locked a Web.config section. Send the error text to support or to me.

## 4. Deploy
1. [ ] Visual Studio → right-click project → **Publish** → FolderProfile (Release). App_Data is excluded on purpose, so live logs and photos are kept.
2. [ ] Upload `Docs/app_offline.htm` to the site root first. Visitors now see a "we're updating" page.
3. [ ] On the server, **delete the old `bin` folder** (it holds old DLLs such as `EYard.dll` that no longer belong), then upload the **entire** publish output, including the new `bin` folder.
3b. [ ] **Delete these old files from the server** (they're no longer part of the site; old pages break or expose old features):
   `about.aspx`, `help.aspx`, `onmap.aspx`, `pickme.aspx`, `qrcode.aspx`, `view.aspx`,
   `diy-wildfire-protection-system-complete-guide.html`, `kim--------diy-wildfire-protection-system-complete-guide.html` (an **unlocked copy of your DIY guide**),
   `count-down.html` (unless you still use it), and `log.txt` / `smtp_log.txt` in the site root if they're there (logs belong only in App_Data).
4. [ ] Make sure `App_Data` exists on the server. Create it if it's missing.
5. [ ] **Delete `app_offline.htm`**. The site comes back.

## 5. Smoke tests right after deploy (on the live site)
- [ ] Homepage, map and ZIP search work
- [ ] Admin login works → Overview → **Send test email** succeeds (if not, read `App_Data/smtp_error.log`)
- [ ] Subscribe with your own email → code arrives
- [ ] Submit an installation request → both emails arrive
- [ ] Community: post a message and a photo
- [ ] `App_Data/error_log.txt` and `security_log.txt` show nothing alarming
- [ ] Within about 10 minutes, Admin → Wildfires shows fresh data
- [ ] https://wildfirecheck.com/robots.txt and /sitemap/sitemap.xml open
- [ ] Browser DevTools console (F12): no red errors and no CSP warnings

## 6. First week
- [ ] Add the site to Google Search Console and submit the sitemap
- [ ] Set up SPF, DKIM and DMARC DNS records for the sending domain. This keeps alerts out of spam.
- [ ] Turn on automatic daily database backups at the host
- [ ] Optional: Cloudflare (free plan) for extra DDoS protection, then set `Guard:TrustProxyHeaders` = `cloudflare`
- [x] Privacy Policy (/privacy-policy.html) and Community rules (/community-guidelines.html) are included. Read them once and adjust anything that doesn't match how you run the site.

## Phone apps (optional, any time after go-live)
- [ ] iPhone and Android apps: follow `Docs/MOBILE-SETUP.md`. The server part is already in this website. To turn on phone notifications: add `App_Data/firebase-service-account.json`, then set `Push:Enabled` to `true`.

## Rollback
If something breaks badly: upload app_offline.htm, restore the backed-up files (and the database if you changed it), then delete app_offline.htm.
