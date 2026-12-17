# WildFireCheck Admin Panel – setup

URL: https://www.wildfirecheck.com/Admin/

## 1. Create your admin password (one time)
1. Publish the site.
2. Open https://www.wildfirecheck.com/Admin/Login.aspx
   Because no password is configured yet, it shows "Set up admin password".
3. Enter a password (12+ characters) twice and click "Create password hash".
   Nothing is saved; the page only shows two lines.
4. In Web.config, inside <appSettings>, replace the two Admin lines with the ones shown:
     <add key="AdminUsername" value="admin" />
     <add key="AdminPasswordHash" value="pbkdf2$150000$...$..." />
   (You can change "admin" to any username you like.)
5. Publish again, then sign in at /Admin/.

To change the password later: set AdminPasswordHash to "" (empty), publish, and repeat steps 2–5.
This built-in account is your "backup key": it always works, even if the database is down.

## 1b. More admins, password resets, forgot password
Owners see "Admin users" in the sidebar.
- Add admin: enter a username, their email and a role.
    Owner = everything, including adding/resetting/removing admins.
    Admin = everything except managing admins.
  They get a one-time link (valid 48 hours) to choose their own password. Passwords are never emailed.
  The link is also shown on screen with a Copy button, in case the email doesn't arrive.
- Reset password: their old password stops working, they're signed out, and you get a new one-time link.
- Disable / Enable, change role, Delete: take effect immediately (the person is signed out).
- Forgot password: on the sign-in page, "Forgot your password?" emails a 1-hour reset link
  (database admins with an email address only). The old password keeps working until the link is used.
- My account (sidebar, bottom): change your own password and the email used for reset links.
- The built-in Web.config account can't be reset by email. Reset it as described above, or sign in as another owner.
- Recommended: create a personal owner account for everyday use and keep the built-in account as a backup.


## 2. Security notes
- After 5 wrong passwords, that IP is locked out for 15 minutes.
- Logins, failed logins, deletions and manual data refreshes are written to App_Data/admin_log.txt.
- If the whole site runs on HTTPS, set requireSSL="true" on the <forms> element in Web.config.

## 3. What each screen shows
- Overview: live visitors, visitors today, 14-day page-view chart, most-checked ZIP codes, referrers, top pages,
  wildfire/subscriber/alert totals and the latest alert matches. Refreshes every minute.
- Live visitors: who is on the site right now (active in the last 90 seconds): page, area they checked, device,
  browser, where they came from, time on site. Refreshes every 10 seconds. Resets if the site restarts.
- Wildfires: every fire in wildfire_alerts with search, filters (24h / 7 days / triggered alerts), sortable columns,
  Google Maps links, and a "Refresh fire data now" button.
- Subscribers: search, filters (Verified / Pending / email not opened / clicked / failed), alerts sent per person,
  email tracking (Last email, Delivery, Opened, Clicked), History (every email sent to that person),
  Send reminder, Remove (also cancels unsent alerts and deletes their email records), and Export CSV
  (exports the columns that are shown).
- Every table has a **Columns** button: tick the columns you want, and drag them (or use ↑ ↓) to change the order.
  You can also drag a column header left or right. The choice is remembered in that browser; "Reset to default" undoes it.

### Overview: send a message to app / web users
- **Phone app**: saved to the person's bell in the iPhone/Android app and sent as a phone notification (needs an app account).
- **Web app (email)**: sent as an email, tracked under Subscribers → History. **Both** sends both.

### Alerts sent
- One row per subscriber/fire match: **Matched**, **Sent** (time it went out), **Delivery** (email Sent / Failed / Email off),
  **Opened**, **Clicked** and **Phone** (how many phones got the notification). Filters for failed / not opened / opened / clicked.
- Alerts sent before this update show only "Sent".

### Community: a group's members and live chat
- Community → click a group name or **Open**: every member (role, joined, posts, last read, phone app, notifications) and the
  group's chat, updated live every 5 seconds, including deleted / hidden messages. Delete, restore and ban from there.

### Settings (owners only): email sending
- Change the **Send from** address, **Sender name**, **Notify me at** address and the mail server account (server, port, SSL,
  username, password) without editing Web.config. A value saved here replaces Web.config; an empty field uses Web.config.
- The password is stored encrypted with the site's machineKey (if the machineKey changes, enter the password again).
- Use **Send test email** after a change. Your mail server must allow sending from the new address.

### Alert sign-up: ZIP code + radius
- People sign up with their email, a **ZIP code** and an **alert radius** (5, 10, 25 or 50 miles). No street address.
- The server turns the ZIP into latitude/longitude (the centre of the ZIP area). **Use my current location** saves the exact point instead.
- Admin → Subscribers shows **Radius** and **Lat / Long** (with "ZIP centre", "Current location" or "Street address"). Older sign-ups keep their address and a 10-mile radius.
- Matching (AlertMatcher.cs): each subscriber gets alerts for fires discovered in the last 3 days within their own radius, one alert per fire.

### Email tracking: what the columns mean
- **Delivery – Sent**: your mail server accepted the email. **Failed**: it refused it; hover to see the reason.
- **Opened**: an estimate. A tiny invisible image in the email is loaded when the person views it. Mail apps that
  block images record no open, and Apple Mail loads images automatically (so it can show "Opened" without reading).
- **Clicked**: reliable. Links to wildfirecheck.com pass through `/EmailTrack.ashx` first, then go straight on.
- **Spam folder**: no sender can see this. "Not opened" after 2 days is the best hint.
- Tracked: verification, reminders, wildfire alerts and installation-request confirmations. Records are kept
  13 months (`email_log` table, created automatically). Turn it off with `EmailTrack:Enabled = false` in Web.config.
- Alerts sent: latest 500 subscriber/fire matches with distance, risk and sent/pending status.
- Community updates: latest 500 public fire updates with Delete.

## 4. Visitor tracking
- Public pages load /style/js/wfc-track.js, which pings /Track.ashx (page view, every 30s while visible, on leave).
- Daily stats go to a new table, site_visits (created automatically). No IP addresses are stored in the database;
  the live view shows a masked IP (e.g. 76.88.12.x) kept in memory only.
- Bots are ignored. Your own browser is excluded after you open the admin panel once.

## Subscribers tab (2026-11-19)

- **Click a subscriber** (the email, or anywhere on the row) for details: sign-up date and IP (with a "Look up" link to ipinfo.io),
  ZIP and place, radius, lat/long, phone app and chat use, recent alerts and recent emails.
- **Remove**: removing a *pending* (never confirmed) subscriber can email them that they were removed and can sign up again
  (checkbox, on by default). Verified subscribers are never emailed on removal.
- **Removal list**: everyone removed by an admin, or who unsubscribed with the email link or in the app. Keeps only email, ZIP,
  dates, reason and whether the removal email went out; deleted after 12 months, or when the person signs up again.
- **Send all reminders**: emails the verification reminder to every pending subscriber who can be reminded now, in one go
  (skips anyone reminded in the last 7 days, anyone reminded 3 times already, and sign-ups older than a year; one every 3 seconds).
- **Email policy update** (owners only): emails all confirmed subscribers (optionally pending ones too) about a privacy policy
  update. The subject and message can be edited; a "Read the privacy policy" button and an Unsubscribe link are added.
  People who turned emails off or unsubscribed are skipped. The date of the last send is shown so it isn't sent twice.

## Subscribers → Rules: Unconfirmed category (2026-12-14)

- **Rules** button on the Subscribers tab. One rule, on by default, runs once a day (with the daily clean-up) or with **Run now** (owners).
- **Step 1, move to Unconfirmed**: a pending sign-up that has had 3 reminders (setting) moves to the **Unconfirmed** category
  7 days (setting) after the last reminder. Unconfirmed sign-ups get no more reminders ("Send all reminders" skips them).
  The Status column shows *Unconfirmed*, since when, and the delete date; the **Unconfirmed** filter lists them.
- **Step 2, delete**: Unconfirmed sign-ups are deleted after 12 months (setting; 0 = never), added to the Removal list
  (reason "Email not confirmed (deleted by rule)") and, if ticked, emailed once that they were removed and can sign up again.
- If the person confirms, or signs up again (new verification code), they leave the category automatically with a fresh reminder count.
- **Manual move**: tick the checkbox on pending rows (the header box selects the whole page), then **Move to Unconfirmed**
  (delete countdown starts that day) or **Move back to Pending** (fresh reminder count, so the rule doesn't move them straight back).
  Verified subscribers have no checkbox and are never changed.
- The dialog shows how many are Unconfirmed now, how many would move / be deleted, and the last run. "Run now" asks to confirm when it would delete anyone.
- The privacy policy (Unconfirmed sign-ups) describes the default numbers. If you change them, update privacy-policy.html too.
- Database: adds `unconfirmed_at` and `unconfirmed_code` to `users_subscribe` automatically (needs ALTER permission, like the reminder columns).

## Schedule tab: automatic verification reminders (2026-12-17)

- New **Schedule** tab (all admins can see it; only the owner can change it or use **Run now**).
- **When**: every N days (default 3) from a start date, or on a list of chosen dates; at a set time, **Pacific time**.
- **Limit**: at most N reminders per person (default 3). If they still haven't confirmed X days after the last one,
  they move to **Unconfirmed**. These two numbers are the same settings as Subscribers → Rules.
- Each run: first moves anyone past the limit to Unconfirmed, then emails the next reminder to everyone pending who is
  below the limit and wasn't reminded since the last run (one email every 3 seconds in the background).
- **Status** shows the next run, pending sign-ups by number of reminders, Unconfirmed, and what a run would do now.
  **History** keeps the last 30 runs (moved, queued, sent, failed).
- The timer checks every 5 minutes. If the site was asleep at the scheduled time, the run still happens when it wakes,
  within 12 hours; a time slot never runs twice. Saving the schedule doesn't fire a time that has already passed today.
- Code: `ReminderSchedule.cs` (started in Global.asax). Settings are stored in `site_settings` (keys `Schedule:*`).

## Settings: Database connection (2026-12-09)

- Shows the server, database and user from Web.config (never the password) and tests a fresh connection
  (10-second limit) every time the Settings tab opens, or with "Test connection".
- When it works: connect/query time, MySQL version, database clock, open connections, and the main tables with row counts.
- When it fails: the MySQL error with what to check in plain English (wrong password or Remote MySQL access, unknown
  database, too many connections, server unreachable, SSL), plus the last database errors from App_Data/error_log.txt.
- "Reset connection pool" closes the site's open database connections so it starts fresh (helps after the database restarted).
- Owners only. The built-in Web.config owner login works even when the database is down, so this page stays reachable.
- Settings saved in the database are now reloaded with a 3-second limit, and other requests keep using the last values
  meanwhile, so a database outage no longer slows down every page.

