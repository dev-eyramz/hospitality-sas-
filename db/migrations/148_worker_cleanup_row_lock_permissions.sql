-- Cleanup workers lock candidate rows before deleting them. PostgreSQL
-- requires UPDATE privilege for SELECT ... FOR UPDATE; restrict it to IDs.
GRANT UPDATE (id) ON
    outbox_events,
    webhook_delivery_attempts,
    push_delivery_attempts,
    customer_message_deliveries,
    in_app_notifications,
    refresh_tokens,
    password_reset_tokens,
    email_verification_tokens,
    customer_refresh_tokens,
    customer_auth_tokens,
    platform_admin_refresh_tokens,
    mfa_login_challenges,
    oauth_login_states,
    meal_portal_otp_challenges,
    entity_admin_otp_challenges,
    entity_admin_access_links,
    entity_access_links,
    file_uploads
TO app_worker;
