-- Data growth controls. Audit logs deliberately remain indefinite and are
-- excluded from automated cleanup; retention windows below apply only to
-- operational records and expired credentials.

ALTER TABLE tenants
    ADD COLUMN file_storage_quota_bytes BIGINT NOT NULL DEFAULT 5368709120
    CHECK (file_storage_quota_bytes > 0);

CREATE INDEX idx_outbox_processed_retention
    ON outbox_events (processed_at) WHERE processed_at IS NOT NULL;
CREATE INDEX idx_outbox_dead_letter_retention
    ON outbox_events (dead_lettered_at) WHERE dead_lettered_at IS NOT NULL;
CREATE INDEX idx_webhook_delivery_attempts_retention
    ON webhook_delivery_attempts (attempted_at);
CREATE INDEX idx_push_delivery_attempts_retention
    ON push_delivery_attempts (attempted_at);
CREATE INDEX idx_customer_message_deliveries_retention
    ON customer_message_deliveries (created_at);
CREATE INDEX idx_in_app_notifications_retention
    ON in_app_notifications (created_at);
CREATE INDEX idx_refresh_tokens_expiry ON refresh_tokens (expires_at);
CREATE INDEX idx_password_reset_tokens_expiry ON password_reset_tokens (expires_at);
CREATE INDEX idx_email_verification_tokens_expiry ON email_verification_tokens (expires_at);
CREATE INDEX idx_customer_refresh_tokens_expiry ON customer_refresh_tokens (expires_at);
CREATE INDEX idx_customer_auth_tokens_expiry ON customer_auth_tokens (expires_at);
CREATE INDEX idx_platform_admin_refresh_tokens_expiry ON platform_admin_refresh_tokens (expires_at);
CREATE INDEX idx_mfa_login_challenges_expiry ON mfa_login_challenges (expires_at);
CREATE INDEX idx_oauth_login_states_expiry ON oauth_login_states (expires_at);
CREATE INDEX idx_meal_portal_otp_challenges_expiry ON meal_portal_otp_challenges (code_expires_at);
CREATE INDEX idx_entity_admin_otp_challenges_expiry ON entity_admin_otp_challenges (code_expires_at);
CREATE INDEX idx_entity_admin_access_links_expiry ON entity_admin_access_links (expires_at);
CREATE INDEX idx_entity_access_links_expiry ON entity_access_links (valid_to);
CREATE INDEX idx_orders_customer_history
    ON orders (tenant_id, customer_account_id, placed_at DESC, id DESC)
    WHERE customer_account_id IS NOT NULL;
CREATE INDEX idx_customer_accounts_tenant_created
    ON customer_accounts (tenant_id, created_at DESC, id DESC);
CREATE INDEX idx_inventory_items_venue_name
    ON inventory_items (venue_id, name, id) WHERE is_active;
CREATE INDEX idx_menu_items_venue_name
    ON menu_items (venue_id, name, id) WHERE is_active;

CREATE INDEX idx_file_uploads_created_at ON file_uploads (created_at);
CREATE INDEX idx_staff_members_photo_url ON staff_members (photo_url) WHERE photo_url IS NOT NULL;
CREATE INDEX idx_menu_items_photo_url ON menu_items (photo_url) WHERE photo_url IS NOT NULL;
CREATE INDEX idx_dining_tables_photo_url ON dining_tables (photo_url) WHERE photo_url IS NOT NULL;
CREATE INDEX idx_hotel_rooms_photo_url ON hotel_rooms (photo_url) WHERE photo_url IS NOT NULL;
CREATE INDEX idx_user_accounts_profile_photo_url ON user_accounts (profile_photo_url) WHERE profile_photo_url IS NOT NULL;
CREATE INDEX idx_customer_account_documents_file_upload
    ON customer_account_documents (file_upload_id);
CREATE INDEX idx_storefront_settings_logo_url
    ON storefront_settings (logo_url) WHERE logo_url IS NOT NULL;
CREATE INDEX idx_storefront_settings_wallpaper_url
    ON storefront_settings (wallpaper_url) WHERE wallpaper_url IS NOT NULL;
CREATE INDEX idx_storefront_settings_banner_image_url
    ON storefront_settings (banner_image_url) WHERE banner_image_url IS NOT NULL;

-- The separate app_worker role is the only role used by the scheduled
-- retention/orphan-cleanup jobs. Keep its cross-tenant access limited to
-- the necessary columns and delete operations.
GRANT DELETE ON outbox_events TO app_worker;
GRANT DELETE ON webhook_delivery_attempts TO app_worker;
GRANT DELETE ON push_delivery_attempts TO app_worker;
GRANT DELETE ON customer_message_deliveries TO app_worker;
GRANT DELETE ON in_app_notifications TO app_worker;

GRANT SELECT, DELETE ON refresh_tokens TO app_worker;
GRANT SELECT, DELETE ON password_reset_tokens TO app_worker;
GRANT SELECT, DELETE ON email_verification_tokens TO app_worker;
GRANT SELECT, DELETE ON customer_refresh_tokens TO app_worker;
GRANT SELECT, DELETE ON customer_auth_tokens TO app_worker;
GRANT SELECT, DELETE ON platform_admin_refresh_tokens TO app_worker;
GRANT SELECT, DELETE ON mfa_login_challenges TO app_worker;
GRANT SELECT, DELETE ON oauth_login_states TO app_worker;
GRANT SELECT, DELETE ON meal_portal_otp_challenges TO app_worker;
GRANT SELECT, DELETE ON entity_admin_otp_challenges TO app_worker;
GRANT SELECT, DELETE ON entity_admin_access_links TO app_worker;
GRANT SELECT, DELETE ON entity_access_links TO app_worker;

GRANT SELECT, DELETE ON file_uploads TO app_worker;
GRANT SELECT (file_upload_id) ON customer_account_documents TO app_worker;
GRANT SELECT (photo_url) ON staff_members TO app_worker;
GRANT SELECT (photo_url) ON menu_items TO app_worker;
GRANT SELECT (photo_url) ON dining_tables TO app_worker;
GRANT SELECT (photo_url) ON hotel_rooms TO app_worker;
GRANT SELECT (profile_photo_url) ON user_accounts TO app_worker;
GRANT SELECT (logo_url, wallpaper_url, banner_image_url) ON storefront_settings TO app_worker;
