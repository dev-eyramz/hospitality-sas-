-- Configurable vertical packages, plan-to-bundle composition, and tenant add-on requests.

CREATE TABLE IF NOT EXISTS platform_plan_bundles (
    plan_id UUID NOT NULL REFERENCES platform_subscription_plans(id) ON DELETE CASCADE,
    bundle_id UUID NOT NULL REFERENCES platform_bundles(id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (plan_id, bundle_id)
);

CREATE TABLE IF NOT EXISTS tenant_module_addon_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    module_id UUID NOT NULL REFERENCES platform_modules(id) ON DELETE CASCADE,
    reason TEXT,
    status TEXT NOT NULL DEFAULT 'pending',
    reviewed_by TEXT,
    reviewed_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_tenant_module_addon_requests_status
        CHECK (status IN ('pending', 'approved', 'rejected'))
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_tenant_module_addon_requests_pending
    ON tenant_module_addon_requests (tenant_id, module_id)
    WHERE status = 'pending';

-- These four verticals replace the former pre-combined sales bundles.
INSERT INTO platform_bundles (bundle_key, display_name, description, is_active, sort_order, metadata)
VALUES
    ('spot', 'SPOT', 'Spot operations package', TRUE, 10, '{}'),
    ('lounge', 'LOUNGE', 'Lounge operations package', TRUE, 20, '{}'),
    ('restaurant', 'RESTAURANT', 'Restaurant operations package', TRUE, 30, '{}'),
    ('hotel', 'HOTEL', 'Hotel operations package', TRUE, 40, '{}')
ON CONFLICT (bundle_key) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    is_active = TRUE,
    sort_order = EXCLUDED.sort_order,
    updated_at = NOW();

UPDATE platform_bundles
SET is_active = FALSE, updated_at = NOW()
WHERE bundle_key IN ('spot_pub_lounge', 'hotel_restaurant', 'hotel_lounge_spot_pub', 'all_in_one');

-- Every active module can be configured independently under each base:
-- included_by_default = TRUE means part of the package; FALSE means add-on.
INSERT INTO platform_bundle_modules (bundle_id, module_id, included_by_default)
SELECT b.id, m.id,
    CASE
        WHEN m.module_key IN ('staff_hr_access', 'reporting_analytics') THEN TRUE
        WHEN b.bundle_key = 'spot' AND m.module_key IN ('pos_orders', 'menu_catalog') THEN TRUE
        WHEN b.bundle_key = 'lounge' AND m.module_key IN ('pos_orders', 'menu_catalog', 'tables_reservations') THEN TRUE
        WHEN b.bundle_key = 'restaurant' AND m.module_key IN ('pos_orders', 'menu_catalog', 'tables_reservations', 'kitchen_kds') THEN TRUE
        WHEN b.bundle_key = 'hotel' AND m.module_key = 'hotel_pms' THEN TRUE
        ELSE FALSE
    END
FROM platform_bundles b
CROSS JOIN platform_modules m
WHERE b.bundle_key IN ('spot', 'lounge', 'restaurant', 'hotel')
  AND m.is_active = TRUE
ON CONFLICT (bundle_id, module_id) DO UPDATE SET
    included_by_default = EXCLUDED.included_by_default;

-- The legacy built-in plans were explicitly restaurant-focused; keep them
-- usable as named packages while making the new base composition visible.
INSERT INTO platform_plan_bundles (plan_id, bundle_id)
SELECT plan.id, bundle.id
FROM platform_subscription_plans plan
CROSS JOIN platform_bundles bundle
WHERE plan.plan_key IN ('starter', 'professional', 'enterprise')
  AND plan.is_active = TRUE
  AND bundle.bundle_key = 'restaurant'
ON CONFLICT (plan_id, bundle_id) DO NOTHING;

INSERT INTO platform_plan_module_entitlements (plan_id, module_id, entitlement_source)
SELECT plan_bundle.plan_id, bundle_module.module_id, 'bundle_default'
FROM platform_plan_bundles plan_bundle
JOIN platform_bundles bundle ON bundle.id = plan_bundle.bundle_id
JOIN platform_bundle_modules bundle_module
  ON bundle_module.bundle_id = bundle.id AND bundle_module.included_by_default = TRUE
WHERE bundle.bundle_key = 'restaurant'
ON CONFLICT (plan_id, module_id) DO NOTHING;

GRANT SELECT, INSERT, UPDATE, DELETE ON platform_plan_bundles TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_module_addon_requests TO app_user;
