DROP TABLE IF EXISTS tenant_module_addon_requests;
DROP TABLE IF EXISTS platform_plan_bundles;

DELETE FROM platform_plan_module_entitlements
WHERE entitlement_source = 'bundle_default';

DELETE FROM platform_bundle_modules
WHERE bundle_id IN (
    SELECT id FROM platform_bundles
    WHERE bundle_key IN ('spot', 'lounge', 'restaurant', 'hotel')
);

DELETE FROM platform_bundles
WHERE bundle_key IN ('spot', 'lounge', 'restaurant', 'hotel');

UPDATE platform_bundles
SET is_active = TRUE, updated_at = NOW()
WHERE bundle_key IN ('spot_pub_lounge', 'hotel_restaurant', 'hotel_lounge_spot_pub', 'all_in_one');
