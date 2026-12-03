-- 090_platform_module_billing_catalog.sql
-- Extends platform subscription billing with a DB-backed module/add-on catalog,
-- plan/bundle entitlements, tenant module add-ons, and usage-meter tracking.
-- Existing plan/subscription/invoice flows remain intact.

-- -------------------------------------------------------------------------
-- 1. Module catalog (stable keys; seeded from product matrix)
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS platform_modules (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    module_key TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    description TEXT,
    category TEXT NOT NULL DEFAULT 'core',
    is_addon BOOLEAN NOT NULL DEFAULT TRUE,
    default_monthly_price NUMERIC(12,2),
    default_annual_price NUMERIC(12,2),
    currency TEXT NOT NULL DEFAULT 'GHS',
    usage_unit TEXT, -- e.g. orders, messages, api_calls, gb, seats
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    sort_order INT NOT NULL DEFAULT 0,
    metadata JSONB NOT NULL DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- -------------------------------------------------------------------------
-- 2. Vertical bundles (sales packaging templates)
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS platform_bundles (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    bundle_key TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    description TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    sort_order INT NOT NULL DEFAULT 0,
    metadata JSONB NOT NULL DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS platform_bundle_modules (
    bundle_id UUID NOT NULL REFERENCES platform_bundles(id) ON DELETE CASCADE,
    module_id UUID NOT NULL REFERENCES platform_modules(id) ON DELETE CASCADE,
    included_by_default BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (bundle_id, module_id)
);

-- -------------------------------------------------------------------------
-- 3. Plan <-> module entitlements (base plan includes module/add-on)
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS platform_plan_module_entitlements (
    plan_id UUID NOT NULL REFERENCES platform_subscription_plans(id) ON DELETE CASCADE,
    module_id UUID NOT NULL REFERENCES platform_modules(id) ON DELETE CASCADE,
    entitlement_source TEXT NOT NULL DEFAULT 'included', -- included | addon_included | bundled
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (plan_id, module_id)
);

-- -------------------------------------------------------------------------
-- 4. Tenant module add-ons / explicit entitlements
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS tenant_module_subscriptions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    module_id UUID NOT NULL REFERENCES platform_modules(id) ON DELETE CASCADE,
    status TEXT NOT NULL DEFAULT 'active', -- active | cancelled | expired | pending
    source TEXT NOT NULL DEFAULT 'addon', -- addon | plan | bundle | manual
    billing_cycle TEXT, -- monthly | annual | null (included/manual)
    amount NUMERIC(12,2) NOT NULL DEFAULT 0,
    currency TEXT NOT NULL DEFAULT 'GHS',
    starts_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ends_at TIMESTAMPTZ,
    cancelled_at TIMESTAMPTZ,
    metadata JSONB NOT NULL DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_tenant_module_subscriptions_active UNIQUE (tenant_id, module_id)
);

CREATE INDEX IF NOT EXISTS idx_tenant_module_subscriptions_tenant_status
    ON tenant_module_subscriptions (tenant_id, status);

-- -------------------------------------------------------------------------
-- 5. Usage meter definitions and tracked usage
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS platform_usage_meter_definitions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    meter_key TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    module_key TEXT,
    unit TEXT NOT NULL,
    aggregation TEXT NOT NULL DEFAULT 'sum', -- sum | max | count | latest
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    metadata JSONB NOT NULL DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS tenant_usage_records (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    meter_key TEXT NOT NULL,
    quantity NUMERIC(18,4) NOT NULL DEFAULT 0,
    occurred_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    period_start TIMESTAMPTZ,
    period_end TIMESTAMPTZ,
    source_type TEXT,
    source_id TEXT,
    metadata JSONB NOT NULL DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_tenant_usage_records_tenant_meter_time
    ON tenant_usage_records (tenant_id, meter_key, occurred_at DESC);

CREATE TABLE IF NOT EXISTS tenant_usage_period_aggregates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    meter_key TEXT NOT NULL,
    period_start TIMESTAMPTZ NOT NULL,
    period_end TIMESTAMPTZ NOT NULL,
    quantity NUMERIC(18,4) NOT NULL DEFAULT 0,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, meter_key, period_start, period_end)
);

-- -------------------------------------------------------------------------
-- 6. Invoice line items (base/add-on/usage-report lines; no auto metered charge)
-- -------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS platform_subscription_invoice_lines (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL REFERENCES platform_subscription_invoices(id) ON DELETE CASCADE,
    line_type TEXT NOT NULL DEFAULT 'base_plan', -- base_plan | addon | usage | adjustment
    module_key TEXT,
    meter_key TEXT,
    description TEXT NOT NULL,
    quantity NUMERIC(18,4) NOT NULL DEFAULT 1,
    unit_amount NUMERIC(12,2) NOT NULL DEFAULT 0,
    amount NUMERIC(12,2) NOT NULL DEFAULT 0,
    currency TEXT NOT NULL DEFAULT 'GHS',
    is_billable BOOLEAN NOT NULL DEFAULT TRUE,
    metadata JSONB NOT NULL DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_platform_subscription_invoice_lines_invoice
    ON platform_subscription_invoice_lines (invoice_id);

-- -------------------------------------------------------------------------
-- 7. Seed module catalog from product matrix
-- -------------------------------------------------------------------------
INSERT INTO platform_modules (module_key, display_name, description, category, is_addon, default_monthly_price, default_annual_price, usage_unit, sort_order, metadata)
VALUES
  ('pos_orders', 'POS & Order Management', 'Orders, order lifecycle, payments handoff, receipts/operational order flows', 'core', FALSE, NULL, NULL, 'orders', 10, '{"bundle_fit":["restaurant","spot","pub","lounge"]}'),
  ('tables_reservations', 'Table Management & Reservations', 'Tables, reservations, waitlist, seating/turnover flows', 'operations', TRUE, NULL, NULL, NULL, 20, '{"bundle_fit":["restaurant","lounge"]}'),
  ('kitchen_kds', 'Kitchen / KDS Operations', 'Kitchen tickets/stations, prep/status, void/reason workflows', 'operations', TRUE, NULL, NULL, NULL, 30, '{"bundle_fit":["restaurant","hotel_food_service"]}'),
  ('delivery_fulfillment', 'Delivery & Fulfillment', 'Delivery creation/assignment/status/detail', 'operations', TRUE, NULL, NULL, 'deliveries', 40, '{"bundle_fit":["restaurant","spot"]}'),
  ('menu_catalog', 'Menu & Catalog Management', 'Menu items/categories/modifiers/pricing/availability', 'core', FALSE, NULL, NULL, NULL, 50, '{"bundle_fit":["food_beverage"]}'),
  ('inventory_stock', 'Inventory & Stock Control', 'Stock items, movements, adjustments, waste, counts, history/detail', 'operations', TRUE, NULL, NULL, NULL, 60, '{"bundle_fit":["operations"]}'),
  ('procurement_suppliers', 'Procurement & Suppliers', 'Suppliers, purchase orders, receiving, supplier linkage', 'operations', TRUE, NULL, NULL, NULL, 70, '{"bundle_fit":["operations","pro"]}'),
  ('finance_accounting', 'Finance & Accounting', 'Chart/accounts, journals, AR/AP, bank reconciliation, periods/FX, finance workflows', 'finance', TRUE, NULL, NULL, NULL, 80, '{"bundle_fit":["pro","enterprise"]}'),
  ('payroll_compliance', 'Payroll & Compliance', 'Payroll runs, payslips, deductions/profiles, filings/compliance, statutory mappings', 'hr', TRUE, NULL, NULL, 'employees', 90, '{"bundle_fit":["hr","payroll"]}'),
  ('staff_hr_access', 'Staff, HR & Access Management', 'Staff profiles/lifecycle, roles/job roles, access/permission config', 'core', FALSE, NULL, NULL, 'staff_seats', 100, '{"bundle_fit":["core_admin","hr"]}'),
  ('time_scheduling_attendance', 'Time, Scheduling & Attendance', 'Shifts/assignments/swaps, time clock, time-off/conflicts/review', 'hr', TRUE, NULL, NULL, NULL, 110, '{"bundle_fit":["hr","operations"]}'),
  ('reporting_analytics', 'Reporting & Analytics', 'Operational/financial reports, exports, dashboards', 'reporting', TRUE, NULL, NULL, 'exports', 120, '{"bundle_fit":["pro"]}'),
  ('crm_loyalty_giftcards', 'CRM, Loyalty & Gift Cards', 'Customers, loyalty earn/redeem/enroll/transactions, gift card issue/redeem/void/detail', 'growth', TRUE, NULL, NULL, NULL, 130, '{"bundle_fit":["growth","marketing"]}'),
  ('notifications_templates', 'Notifications & Templates', 'Notification templates, preview/history/send-test, channel config', 'communications', TRUE, NULL, NULL, 'messages', 140, '{"bundle_fit":["pro"]}'),
  ('integrations_api_webhooks', 'Integrations, API & Webhooks', 'API keys, webhook subscriptions/deliveries, external integrations/payment-gateway config', 'integrations', TRUE, NULL, NULL, 'api_calls', 150, '{"bundle_fit":["integration","enterprise"]}'),
  ('storefront_online_ordering', 'Storefront / Online Ordering', 'Public storefront, browse/cart/checkout, customer accounts, order history/templates, recovery/settings', 'digital', TRUE, NULL, NULL, 'online_orders', 160, '{"bundle_fit":["digital","online"]}'),
  ('corporate_meal_portal', 'Corporate/Group Meal Booking Portal', 'Contract entities, members/preferences, schedules/cutoff, access links, portal ordering, ledger/summary', 'digital', TRUE, NULL, NULL, NULL, 170, '{"bundle_fit":["corporate","institution"]}'),
  ('hotel_pms', 'Hotel PMS', 'Rooms/room types/rates/seasonal rates, reservations, guests/corporate profiles, folios/payments/adjustments, housekeeping, night audit/reports', 'hotel', TRUE, NULL, NULL, 'rooms', 180, '{"bundle_fit":["hotel"]}'),
  ('multi_venue', 'Multi-venue / Multi-branch Management', 'Multiple venues/branches, venue-scoped operations, consolidated admin', 'enterprise', TRUE, NULL, NULL, 'venues', 190, '{"bundle_fit":["growth","enterprise"]}'),
  ('audit_compliance_logs', 'Audit & Compliance Logs', 'Audit trails, sensitive-action history, admin review evidence', 'security', TRUE, NULL, NULL, NULL, 200, '{"bundle_fit":["security","compliance"]}')
ON CONFLICT (module_key) DO UPDATE SET
  display_name = EXCLUDED.display_name,
  description = EXCLUDED.description,
  category = EXCLUDED.category,
  is_addon = EXCLUDED.is_addon,
  default_monthly_price = EXCLUDED.default_monthly_price,
  default_annual_price = EXCLUDED.default_annual_price,
  currency = EXCLUDED.currency,
  usage_unit = EXCLUDED.usage_unit,
  sort_order = EXCLUDED.sort_order,
  metadata = EXCLUDED.metadata,
  updated_at = NOW();

-- -------------------------------------------------------------------------
-- 8. Seed bundles from suggested vertical bundles
-- -------------------------------------------------------------------------
INSERT INTO platform_bundles (bundle_key, display_name, description, sort_order, metadata)
VALUES
  ('restaurant', 'Restaurant', 'Restaurant operations bundle', 10, '{"common_addons":["inventory_stock","procurement_suppliers","delivery_fulfillment","storefront_online_ordering","finance_accounting","payroll_compliance"]}'),
  ('spot_pub_lounge', 'Spot / Pub / Lounge', 'Spot, pub, or lounge bundle', 20, '{"common_addons":["inventory_stock","procurement_suppliers","delivery_fulfillment","crm_loyalty_giftcards","storefront_online_ordering"]}'),
  ('hotel', 'Hotel', 'Hotel PMS bundle', 30, '{"common_addons":["finance_accounting","payroll_compliance","storefront_online_ordering","integrations_api_webhooks"]}'),
  ('hotel_restaurant', 'Hotel + Restaurant', 'Hotel PMS plus restaurant operations', 40, '{"common_addons":["finance_accounting","inventory_stock","procurement_suppliers","payroll_compliance","storefront_online_ordering","corporate_meal_portal"]}'),
  ('hotel_lounge_spot_pub', 'Hotel + Lounge/Spot/Pub', 'Hotel PMS plus lounge/spot/pub operations', 50, '{"common_addons":["inventory_stock","procurement_suppliers","crm_loyalty_giftcards","integrations_api_webhooks"]}'),
  ('all_in_one', 'All-in-one', 'All opted modules across verticals', 60, '{"common_addons":["integrations_api_webhooks","audit_compliance_logs"]}')
ON CONFLICT (bundle_key) DO UPDATE SET
  display_name = EXCLUDED.display_name,
  description = EXCLUDED.description,
  sort_order = EXCLUDED.sort_order,
  metadata = EXCLUDED.metadata,
  updated_at = NOW();

-- Bundle/module composition (included by default)
INSERT INTO platform_bundle_modules (bundle_id, module_id, included_by_default)
SELECT b.id, m.id, TRUE
FROM platform_bundles b
JOIN platform_modules m ON (
  (b.bundle_key = 'restaurant' AND m.module_key IN ('pos_orders','menu_catalog','tables_reservations','kitchen_kds','staff_hr_access','reporting_analytics'))
  OR (b.bundle_key = 'spot_pub_lounge' AND m.module_key IN ('pos_orders','menu_catalog','tables_reservations','staff_hr_access','reporting_analytics'))
  OR (b.bundle_key = 'hotel' AND m.module_key IN ('hotel_pms','staff_hr_access','reporting_analytics'))
  OR (b.bundle_key = 'hotel_restaurant' AND m.module_key IN ('hotel_pms','pos_orders','menu_catalog','tables_reservations','kitchen_kds','staff_hr_access','reporting_analytics'))
  OR (b.bundle_key = 'hotel_lounge_spot_pub' AND m.module_key IN ('hotel_pms','pos_orders','menu_catalog','tables_reservations','staff_hr_access','reporting_analytics'))
  OR (b.bundle_key = 'all_in_one' AND m.module_key IN ('pos_orders','menu_catalog','staff_hr_access','reporting_analytics'))
)
ON CONFLICT (bundle_id, module_id) DO NOTHING;

-- -------------------------------------------------------------------------
-- 9. Seed usage meter definitions
-- -------------------------------------------------------------------------
INSERT INTO platform_usage_meter_definitions (meter_key, display_name, module_key, unit, aggregation, metadata)
VALUES
  ('venues.count', 'Venues / Branches', 'multi_venue', 'venues', 'max', '{}'),
  ('staff.seats', 'Staff Seats', 'staff_hr_access', 'staff', 'max', '{}'),
  ('orders.count', 'Orders Processed', 'pos_orders', 'orders', 'sum', '{}'),
  ('online_orders.count', 'Online Orders', 'storefront_online_ordering', 'orders', 'sum', '{}'),
  ('deliveries.count', 'Deliveries', 'delivery_fulfillment', 'deliveries', 'sum', '{}'),
  ('api.calls', 'API Calls', 'integrations_api_webhooks', 'api_calls', 'sum', '{}'),
  ('notifications.messages', 'Notification Messages', 'notifications_templates', 'messages', 'sum', '{}'),
  ('reports.exports', 'Report Exports', 'reporting_analytics', 'exports', 'sum', '{}'),
  ('storage.gb', 'Storage', NULL, 'gb', 'max', '{}')
ON CONFLICT (meter_key) DO UPDATE SET
  display_name = EXCLUDED.display_name,
  module_key = EXCLUDED.module_key,
  unit = EXCLUDED.unit,
  aggregation = EXCLUDED.aggregation,
  metadata = EXCLUDED.metadata,
  updated_at = NOW();

-- -------------------------------------------------------------------------
-- 10. Backfill existing plan entitlements (legacy-compatible defaults)
-- -------------------------------------------------------------------------
-- Starter: core operations
INSERT INTO platform_plan_module_entitlements (plan_id, module_id, entitlement_source)
SELECT p.id, m.id, 'included'
FROM platform_subscription_plans p
JOIN platform_modules m ON m.module_key IN ('pos_orders','menu_catalog','staff_hr_access','tables_reservations','reporting_analytics')
WHERE p.plan_key = 'starter'
ON CONFLICT (plan_id, module_id) DO NOTHING;

-- Professional: starter + common growth/ops
INSERT INTO platform_plan_module_entitlements (plan_id, module_id, entitlement_source)
SELECT p.id, m.id, 'included'
FROM platform_subscription_plans p
JOIN platform_modules m ON m.module_key IN ('pos_orders','menu_catalog','staff_hr_access','tables_reservations','reporting_analytics','kitchen_kds','inventory_stock','notifications_templates','storefront_online_ordering')
WHERE p.plan_key = 'professional'
ON CONFLICT (plan_id, module_id) DO NOTHING;

-- Enterprise: all active modules included
INSERT INTO platform_plan_module_entitlements (plan_id, module_id, entitlement_source)
SELECT p.id, m.id, 'included'
FROM platform_subscription_plans p
JOIN platform_modules m ON m.is_active = TRUE
WHERE p.plan_key = 'enterprise'
ON CONFLICT (plan_id, module_id) DO NOTHING;

GRANT SELECT, INSERT, UPDATE, DELETE ON platform_modules TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_bundles TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_bundle_modules TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_plan_module_entitlements TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_module_subscriptions TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_usage_meter_definitions TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_usage_records TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_usage_period_aggregates TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_subscription_invoice_lines TO app_user;
