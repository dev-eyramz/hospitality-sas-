DROP TABLE IF EXISTS storefront_channel_item_mappings;
DROP TABLE IF EXISTS storefront_channel_change_reviews;
DROP TABLE IF EXISTS storefront_channel_connections;
ALTER TABLE menu_items DROP CONSTRAINT IF EXISTS uq_menu_items_tenant_id;
ALTER TABLE venues DROP CONSTRAINT IF EXISTS uq_venues_tenant_id;

DELETE FROM tenant_module_addon_requests
WHERE module_id IN (
    SELECT id FROM platform_modules WHERE module_key = 'storefront_channel_sync'
);

DELETE FROM tenant_module_subscriptions
WHERE module_id IN (
    SELECT id FROM platform_modules WHERE module_key = 'storefront_channel_sync'
);

DELETE FROM platform_plan_module_entitlements
WHERE module_id IN (
    SELECT id FROM platform_modules WHERE module_key = 'storefront_channel_sync'
);

DELETE FROM platform_bundle_modules
WHERE module_id IN (
    SELECT id FROM platform_modules WHERE module_key = 'storefront_channel_sync'
);

DELETE FROM platform_modules WHERE module_key = 'storefront_channel_sync';
