-- The outbox worker bypasses row-level security, so its grants must
-- remain limited to the tables and operations its dispatchers require.
-- Revoke the broad grants previously applied during database
-- initialization, then restore the explicit allow-list.
REVOKE ALL PRIVILEGES ON ALL TABLES IN SCHEMA public FROM app_worker;
REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM app_worker;

GRANT SELECT, UPDATE ON outbox_events TO app_worker;
GRANT SELECT ON webhook_subscriptions TO app_worker;
GRANT SELECT, INSERT ON webhook_delivery_attempts TO app_worker;
GRANT SELECT ON push_device_tokens TO app_worker;
GRANT UPDATE (is_active) ON push_device_tokens TO app_worker;
GRANT SELECT ON notification_templates TO app_worker;
GRANT SELECT ON notification_preferences TO app_worker;
GRANT SELECT, INSERT ON in_app_notifications TO app_worker;
GRANT SELECT, INSERT ON push_delivery_attempts TO app_worker;
GRANT SELECT ON tenant_integration_configs TO app_worker;
GRANT SELECT (id, tenant_id, email) ON user_accounts TO app_worker;
