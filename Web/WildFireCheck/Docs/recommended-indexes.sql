-- WildFireCheck: recommended MySQL indexes (run once in phpMyAdmin / MySQL Workbench).
-- These speed up the queries the website runs most often. Safe to run on a live database.
-- If an index with the same name already exists, MySQL will report an error for that line; just skip it.

-- Fire list comments: one query loads all comments for the 50 nearest fires, newest first
CREATE INDEX ix_fire_comments_name_date ON fire_comments (fire_name, post_date);

-- Duplicate-post check when someone submits an update
CREATE INDEX ix_fire_comments_ip_date ON fire_comments (user_ip, post_date);

-- Subscribe / verify lookups
CREATE INDEX ix_users_subscribe_email ON users_subscribe (email_address);
CREATE INDEX ix_users_subscribe_code  ON users_subscribe (verify_email);

-- Alert sender: unsent rows within range
CREATE INDEX ix_wud_sent_distance ON wildfire_user_distance (sent, distance_miles);
CREATE INDEX ix_wud_email ON wildfire_user_distance (email_address);
