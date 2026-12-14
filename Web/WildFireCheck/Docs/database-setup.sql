-- =====================================================================
-- WildFireCheck: new tables for the 2026 redesign
-- The website creates these automatically the first time they're needed.
-- Run this script yourself ONLY if your host doesn't allow the site's MySQL
-- user to create tables (you'd see "CREATE command denied" in App_Data/error_log.txt
-- or admin_log.txt). Safe to run more than once.
-- Tables: site_visits, install_requests, chat_users, chat_sessions, chat_groups, chat_members, chat_messages, chat_reports, admin_users
-- =====================================================================

CREATE TABLE IF NOT EXISTS site_visits (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    visit_time DATETIME NOT NULL,
    visitor_id VARCHAR(40) NOT NULL,
    page VARCHAR(255) NULL,
    referrer VARCHAR(255) NULL,
    zip VARCHAR(10) NULL,
    device VARCHAR(20) NULL,
    INDEX ix_site_visits_time (visit_time),
    INDEX ix_site_visits_visitor (visitor_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS install_requests (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    created_at DATETIME NOT NULL,
    name VARCHAR(100) NOT NULL,
    phone VARCHAR(40) NULL,
    email VARCHAR(190) NULL,
    contact_pref VARCHAR(20) NULL,
    zip VARCHAR(10) NULL,
    need VARCHAR(40) NULL,
    best_time VARCHAR(20) NULL,
    message TEXT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'New',
    updated_at DATETIME NULL,
    ip VARCHAR(64) NULL,
    source_page VARCHAR(255) NULL,
    INDEX ix_install_requests_created (created_at),
    INDEX ix_install_requests_status (status)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS chat_users (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    email VARCHAR(190) NOT NULL,
    display_name VARCHAR(40) NULL,
    code_hash VARCHAR(64) NULL,
    code_expires DATETIME NULL,
    code_attempts INT NOT NULL DEFAULT 0,
    created_at DATETIME NOT NULL,
    verified_at DATETIME NULL,
    last_ip VARCHAR(64) NULL,
    banned TINYINT NOT NULL DEFAULT 0,
    UNIQUE KEY ux_chat_users_email (email)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS chat_sessions (
    token_hash CHAR(64) NOT NULL PRIMARY KEY,
    user_id INT NOT NULL,
    created_at DATETIME NOT NULL,
    expires_at DATETIME NOT NULL,
    INDEX ix_chat_sessions_user (user_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS chat_groups (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    slug VARCHAR(80) NOT NULL,
    slug_old VARCHAR(12) NULL,
    name VARCHAR(60) NOT NULL,
    description VARCHAR(300) NULL,
    place_label VARCHAR(80) NULL,
    latitude DOUBLE NOT NULL,
    longitude DOUBLE NOT NULL,
    radius_mi DOUBLE NOT NULL,
    created_by INT NOT NULL,
    created_at DATETIME NOT NULL,
    last_message_at DATETIME NULL,
    hidden TINYINT NOT NULL DEFAULT 0,
    deleted TINYINT NOT NULL DEFAULT 0,
    UNIQUE KEY ux_chat_groups_slug (slug),
    KEY ix_chat_groups_slug_old (slug_old),
    INDEX ix_chat_groups_geo (latitude, longitude)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS chat_members (
    group_id INT NOT NULL,
    user_id INT NOT NULL,
    role VARCHAR(10) NOT NULL DEFAULT 'member',
    joined_at DATETIME NOT NULL,
    removed TINYINT NOT NULL DEFAULT 0,
    PRIMARY KEY (group_id, user_id),
    INDEX ix_chat_members_user (user_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS chat_messages (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    group_id INT NOT NULL,
    user_id INT NOT NULL,
    body TEXT NOT NULL,
    created_at DATETIME NOT NULL,
    deleted TINYINT NOT NULL DEFAULT 0,
    deleted_at DATETIME NULL,
    deleted_by VARCHAR(20) NULL,
    report_count INT NOT NULL DEFAULT 0,
    hidden TINYINT NOT NULL DEFAULT 0,
    INDEX ix_chat_messages_group (group_id, id),
    INDEX ix_chat_messages_reports (report_count)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS chat_reports (
    message_id BIGINT NOT NULL,
    user_id INT NOT NULL,
    reason VARCHAR(200) NULL,
    created_at DATETIME NOT NULL,
    PRIMARY KEY (message_id, user_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Photo columns for community chat (always run this once after the CREATE statements above).
-- If you get "Duplicate column name 'image_id'", the columns already exist and you can ignore it.
ALTER TABLE chat_messages ADD COLUMN image_id VARCHAR(50) NULL, ADD COLUMN image_w INT NULL, ADD COLUMN image_h INT NULL, ADD INDEX ix_chat_messages_image (image_id);

-- Extra admin accounts (Admin -> "Admin users"). The built-in Web.config account is not stored here.
CREATE TABLE IF NOT EXISTS admin_users (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    username VARCHAR(60) NOT NULL,
    email VARCHAR(190) NOT NULL DEFAULT '',
    password_hash VARCHAR(200) NOT NULL DEFAULT '',
    role VARCHAR(20) NOT NULL DEFAULT 'admin',
    stamp VARCHAR(40) NOT NULL,
    disabled TINYINT(1) NOT NULL DEFAULT 0,
    reset_hash CHAR(64) NULL,
    reset_expires DATETIME NULL,
    created_at DATETIME NOT NULL,
    created_by VARCHAR(60) NULL,
    password_changed_at DATETIME NULL,
    last_login_at DATETIME NULL,
    last_login_ip VARCHAR(64) NULL,
    UNIQUE KEY ux_admin_users_username (username),
    KEY ix_admin_users_email (email),
    KEY ix_admin_users_reset (reset_hash)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Friendly group links (/community/canyon-box-park-neighbor). ONLY if chat_groups already existed before this update
-- and the app user can't run ALTER. The app normally does this itself on first start, and also renames existing links.
-- If you get "Duplicate column name 'slug_old'", it's already done.
-- ALTER TABLE chat_groups MODIFY slug VARCHAR(80) NOT NULL, ADD COLUMN slug_old VARCHAR(12) NULL, ADD INDEX ix_chat_groups_slug_old (slug_old);

-- Verification reminders (Admin -> Subscribers). The app adds these itself; run only if the app user cannot ALTER tables.
-- If you get "Duplicate column name", it is already done.
-- ALTER TABLE users_subscribe ADD COLUMN reminder_count INT NOT NULL DEFAULT 0, ADD COLUMN reminder_sent_at DATETIME NULL;
-- Subscribers → Rules (Unconfirmed category, 2026-12-14); also added automatically by the site:
-- ALTER TABLE users_subscribe ADD COLUMN unconfirmed_at DATETIME NULL, ADD COLUMN unconfirmed_code VARCHAR(100) NULL;

-- Mobile apps (iPhone/Android). Created automatically with the chat tables; listed here for hosts that block CREATE.
CREATE TABLE IF NOT EXISTS app_devices (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    user_id INT NOT NULL,
    platform VARCHAR(10) NOT NULL,
    token VARCHAR(255) NOT NULL,
    session_hash CHAR(64) NULL,
    created_at DATETIME NOT NULL,
    last_seen_at DATETIME NOT NULL,
    UNIQUE KEY ux_app_devices_token (token),
    KEY ix_app_devices_user (user_id),
    KEY ix_app_devices_session (session_hash)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS app_user_state (
    user_id INT NOT NULL PRIMARY KEY,
    alerts_seen_at DATETIME NULL,
    updated_at DATETIME NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- "Also send alerts by email" switch in the apps. The app adds it itself; run only if ALTER is blocked.
-- ALTER TABLE users_subscribe ADD COLUMN email_alerts TINYINT NOT NULL DEFAULT 1;

-- Email tracking (Admin -> Subscribers: Delivery / Opened / Clicked). Created automatically on the first email sent;
-- listed here for hosts that block CREATE. Rows older than 13 months are deleted automatically.
CREATE TABLE IF NOT EXISTS email_log (
    id            BIGINT AUTO_INCREMENT PRIMARY KEY,
    token         VARCHAR(40)  NOT NULL,
    email         VARCHAR(190) NOT NULL,
    kind          VARCHAR(20)  NOT NULL,
    subject       VARCHAR(250) NULL,
    sent_at       DATETIME     NOT NULL,
    status        VARCHAR(10)  NOT NULL,
    error         VARCHAR(500) NULL,
    opened_at     DATETIME     NULL,
    last_open_at  DATETIME     NULL,
    open_count    INT          NOT NULL DEFAULT 0,
    clicked_at    DATETIME     NULL,
    click_count   INT          NOT NULL DEFAULT 0,
    UNIQUE KEY ux_email_log_token (token),
    KEY ix_email_log_email (email, sent_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Messages sent from Admin -> Overview -> "Send a message to the app" (shown in the app's bell). Created automatically.
CREATE TABLE IF NOT EXISTS app_messages (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    email VARCHAR(190) NOT NULL,
    title VARCHAR(100) NOT NULL,
    body VARCHAR(600) NOT NULL,
    created_at DATETIME NOT NULL,
    sent_by VARCHAR(100) NULL,
    KEY ix_app_messages_email (email, created_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Chat notifications (per person, per group) and unread counts. The app adds these itself; run only if ALTER is blocked.
-- If you get "Duplicate column name", it's already done.
-- ALTER TABLE chat_members ADD COLUMN notify TINYINT NOT NULL DEFAULT 1, ADD COLUMN last_read_id BIGINT NOT NULL DEFAULT 0,
--     ADD COLUMN last_read_at DATETIME NULL, ADD COLUMN notified_at DATETIME NULL;
-- UPDATE chat_members m SET m.last_read_id = IFNULL((SELECT MAX(x.id) FROM chat_messages x WHERE x.group_id = m.group_id), 0);

-- Alert sign-up by ZIP code + radius (5/10/25/50 mi). The app adds these itself; run only if ALTER is blocked.
-- location_source: 'zip' = centre of the ZIP code, 'gps' = "Use my current location", NULL/'address' = older street-address sign-ups.
-- ALTER TABLE users_subscribe ADD COLUMN alert_radius INT NOT NULL DEFAULT 10, ADD COLUMN location_source VARCHAR(10) NULL;

-- Admin -> Settings (email sending). Created automatically; values here replace Web.config. The password is stored encrypted.
CREATE TABLE IF NOT EXISTS site_settings (
    k VARCHAR(80) NOT NULL PRIMARY KEY,
    v TEXT NULL,
    updated_at DATETIME NOT NULL,
    updated_by VARCHAR(100) NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Admin -> Alerts sent (when each alert went out, email status, phones reached). The app adds these itself; run only if ALTER is blocked.
-- ALTER TABLE wildfire_user_distance ADD COLUMN sent_at DATETIME NULL, ADD COLUMN email_token VARCHAR(40) NULL,
--     ADD COLUMN email_status VARCHAR(10) NULL, ADD COLUMN push_count INT NULL;

-- 2026-11-03: unsubscribe links in emails (created automatically by Unsubscribe.cs)
CREATE TABLE IF NOT EXISTS email_unsubscribes (
    email VARCHAR(190) NOT NULL PRIMARY KEY,
    mode VARCHAR(10) NOT NULL,            -- 'emails' (stop emails, keep phone alerts) or 'all' (sign-up removed)
    how VARCHAR(20) NULL,                 -- 'page' or 'one-click' (the mail app's own Unsubscribe button)
    unsubscribed_at DATETIME NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 2026-11-03: GIFs and videos in community chat (added automatically by CommunityApi.ashx.cs)
-- ALTER TABLE chat_messages ADD COLUMN media_type VARCHAR(10) NULL;   -- NULL = photo, 'gif', 'video'

-- 2026-11-19: removal list (Admin > Subscribers > Removal list). Created automatically by SubscriberRemovals.cs.
-- Kept 12 months (DataRetention.cs); no IP address or map location is stored here.
CREATE TABLE IF NOT EXISTS subscriber_removals (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    email VARCHAR(190) NOT NULL,
    zipcode VARCHAR(20) NULL,
    was_confirmed TINYINT NOT NULL DEFAULT 0,
    subscribed_at DATETIME NULL,
    reason VARCHAR(60) NOT NULL,           -- 'Email not confirmed', 'Removed by admin', 'Unsubscribed (email link)', ...
    removed_by VARCHAR(100) NULL,          -- admin username, 'self' (email link) or 'app'
    removed_at DATETIME NOT NULL,          -- UTC
    notice VARCHAR(10) NULL,               -- removal email: 'sent', 'failed' or NULL (none)
    KEY ix_subscriber_removals_email (email),
    KEY ix_subscriber_removals_at (removed_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
