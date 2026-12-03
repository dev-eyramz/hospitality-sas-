-- =====================================================================
-- Dev-only seed data. Run manually, never in production.
-- Demonstrates: one tenant, one venue, roles, staff, a shift, and an
-- assignment — plus a commented-out second INSERT that would violate
-- the no_overlapping_assignments exclusion constraint, to prove it works.
-- =====================================================================

BEGIN;

INSERT INTO tenants (id, name, subdomain, venue_type_default, currency_code, timezone)
VALUES ('11111111-1111-1111-1111-111111111111', 'Acme Hospitality', 'acme', 'Restaurant', 'USD', 'UTC')
ON CONFLICT DO NOTHING;

-- Everything below runs as app_migrator (BYPASSRLS) so it doesn't need
-- SET LOCAL app.current_tenant_id — in the real app, this GUC would
-- already be set by the middleware before any of these tables are
-- touched.

INSERT INTO venues (id, tenant_id, name, venue_type)
VALUES ('22222222-2222-2222-2222-222222222222',
        '11111111-1111-1111-1111-111111111111',
        'Acme Downtown', 'Restaurant')
ON CONFLICT DO NOTHING;

INSERT INTO staff_roles (id, tenant_id, functional_group, title) VALUES
    ('33333333-3333-3333-3333-333333333331', '11111111-1111-1111-1111-111111111111', 'Kitchen', 'Line Cook'),
    ('33333333-3333-3333-3333-333333333332', '11111111-1111-1111-1111-111111111111', 'GuestExperience', 'Server')
ON CONFLICT DO NOTHING;

INSERT INTO staff_members (id, tenant_id, venue_id, staff_role_id, first_name, last_name, email) VALUES
    ('44444444-4444-4444-4444-444444444441', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', '33333333-3333-3333-3333-333333333331',
     'Jordan', 'Lee', 'jordan.lee@acme.example')
ON CONFLICT DO NOTHING;

-- Payroll seed data: compensation record + tenant pay period config so
-- the payroll flow is testable end-to-end (see README "Trying the
-- payroll flow"). Combined with the Fri Dinner Service shift/assignment
-- already seeded below and a completed time_clock_entries row, this is
-- enough to run a real payroll calculation against.
INSERT INTO staff_compensation (id, tenant_id, staff_member_id, pay_type, hourly_rate, effective_from) VALUES
    ('eeeeeeee-0001-0001-0001-000000000001', '11111111-1111-1111-1111-111111111111',
     '44444444-4444-4444-4444-444444444441', 'Hourly', 22.50, '2026-01-01')
ON CONFLICT DO NOTHING;

INSERT INTO tenant_pay_period_config (tenant_id, period_type, anchor_start_date) VALUES
    ('11111111-1111-1111-1111-111111111111', 'Biweekly', '2026-01-05')
ON CONFLICT DO NOTHING;

INSERT INTO operational_shifts (id, tenant_id, venue_id, label, starts_at, ends_at, required_headcount) VALUES
    ('55555555-5555-5555-5555-555555555551', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', 'Fri Dinner Service',
     '2026-08-14 17:00:00+00', '2026-08-14 23:00:00+00', 2)
ON CONFLICT DO NOTHING;

INSERT INTO shift_assignments (tenant_id, shift_id, staff_member_id)
VALUES ('11111111-1111-1111-1111-111111111111',
        '55555555-5555-5555-5555-555555555551',
        '44444444-4444-4444-4444-444444444441')
ON CONFLICT DO NOTHING;

-- Completed clock-in/out pair matching the shift above (6 hours), so
-- a payroll run for a period covering 2026-08-14 has real hours to
-- compute against: 6h x $22.50/hr = $135.00 gross, no overtime.
INSERT INTO time_clock_entries (id, tenant_id, staff_member_id, venue_id, shift_assignment_id, clock_in_time, clock_out_time, clock_in_lat, clock_in_long, is_geofence_verified) VALUES
    ('eeeeeeee-0001-0001-0001-000000000002', '11111111-1111-1111-1111-111111111111', '44444444-4444-4444-4444-444444444441',
     '22222222-2222-2222-2222-222222222222', NULL,
     '2026-08-14 17:00:00+00', '2026-08-14 23:00:00+00', 0, 0, TRUE)
ON CONFLICT DO NOTHING;

-- Second tenant, for TenantIsolationConcurrencyTests. Deliberately a
-- different venue_type and staff, so a leak between the two would be
-- immediately obvious (wrong venue name/type showing up cross-tenant),
-- not just a subtle id mismatch.
INSERT INTO tenants (id, name, subdomain, venue_type_default, currency_code, timezone)
VALUES ('99999999-9999-9999-9999-999999999999', 'Beta Lounges Inc', 'beta', 'Lounge', 'USD', 'UTC')
ON CONFLICT DO NOTHING;

INSERT INTO venues (id, tenant_id, name, venue_type)
VALUES ('88888888-8888-8888-8888-888888888888',
        '99999999-9999-9999-9999-999999999999',
        'Beta Rooftop Lounge', 'Lounge')
ON CONFLICT DO NOTHING;

-- Inventory + menu + table for Acme, enough to place a real order
-- end-to-end (see README "Trying the ordering flow" section).
INSERT INTO inventory_items (id, tenant_id, venue_id, name, unit, current_quantity, reorder_threshold) VALUES
    ('aaaaaaaa-0001-0001-0001-000000000001', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', 'Pizza Dough', 'Each', 20, 5),
    ('aaaaaaaa-0001-0001-0001-000000000002', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', 'Mozzarella', 'G', 3000, 500),
    ('aaaaaaaa-0001-0001-0001-000000000003', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', 'Tomato Sauce', 'Ml', 5000, 1000)
ON CONFLICT DO NOTHING;

INSERT INTO menu_items (id, tenant_id, venue_id, name, description, category, price) VALUES
    ('bbbbbbbb-0001-0001-0001-000000000001', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', 'Margherita Pizza', 'Classic tomato and mozzarella', 'Pizza', 14.00)
ON CONFLICT DO NOTHING;

INSERT INTO kitchen_stations (id, tenant_id, venue_id, name, display_order) VALUES
    ('dddddddd-0001-0001-0001-000000000001', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', 'Pizza Station', 1)
ON CONFLICT DO NOTHING;

UPDATE menu_items SET kitchen_station_id = 'dddddddd-0001-0001-0001-000000000001'
    WHERE id = 'bbbbbbbb-0001-0001-0001-000000000001';

INSERT INTO menu_item_ingredients (tenant_id, menu_item_id, inventory_item_id, quantity_required) VALUES
    ('11111111-1111-1111-1111-111111111111', 'bbbbbbbb-0001-0001-0001-000000000001', 'aaaaaaaa-0001-0001-0001-000000000001', 1),
    ('11111111-1111-1111-1111-111111111111', 'bbbbbbbb-0001-0001-0001-000000000001', 'aaaaaaaa-0001-0001-0001-000000000002', 200),
    ('11111111-1111-1111-1111-111111111111', 'bbbbbbbb-0001-0001-0001-000000000001', 'aaaaaaaa-0001-0001-0001-000000000003', 100)
ON CONFLICT DO NOTHING;

INSERT INTO dining_tables (id, tenant_id, venue_id, label, seat_capacity) VALUES
    ('cccccccc-0001-0001-0001-000000000001', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', 'Table 1', 4)
ON CONFLICT DO NOTHING;

-- Default tax rate for Acme Downtown so the ordering example (README
-- "Trying the ordering flow") produces a real tax figure instead of
-- 0% + a logged warning about an unconfigured venue. 8.25% is a
-- placeholder example value, not a real jurisdiction lookup — see
-- 026_tax_rates.sql for why this system doesn't (and shouldn't try
-- to) know a venue's actual local rate.
INSERT INTO tax_rates (id, tenant_id, venue_id, category, rate_percentage) VALUES
    ('ffffffff-0001-0001-0001-000000000001', '11111111-1111-1111-1111-111111111111',
     '22222222-2222-2222-2222-222222222222', NULL, 0.0825)
ON CONFLICT DO NOTHING;

-- Tenant owner for the Acme tenant. Platform admins use the separate
-- platform_admins table and must not also be seeded as tenant users.
INSERT INTO user_accounts (id, tenant_id, email, password_hash, role, is_active) VALUES
    ('aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeef0', '11111111-1111-1111-1111-111111111111',
     'dbans6396@gmail.com',
     '$2b$12$EH7RCPsd4kR6XhQWDTlkuO8E2VQbE4VyxbvgzoZJo1ubFMlFPknyq',
     'Owner', TRUE)
ON CONFLICT DO NOTHING;

-- Platform admin superuser (separate auth flow from tenant users).
INSERT INTO platform_admins (id, email, password_hash, is_active, created_at) VALUES
    ('dddddddd-0000-0000-0000-000000000001',
     'eyramd75@gmail.com',
     '$2b$12$/aGwtN63dN/YO8IwOR/wyOVU9R1X49tIh8jxI/wJ7Q4nDEZP0aeUu',
     TRUE, NOW())
ON CONFLICT DO NOTHING;

-- Tenant owner for the beta tenant.
INSERT INTO user_accounts (id, tenant_id, email, password_hash, role, is_active) VALUES
    ('dddddddd-0000-0000-0000-000000000001', '99999999-9999-9999-9999-999999999999',
     'lesaandrews214@gmail.com',
     '$2b$12$/aGwtN63dN/YO8IwOR/wyOVU9R1X49tIh8jxI/wJ7Q4nDEZP0aeUu',
     'Owner', TRUE)
ON CONFLICT DO NOTHING;

-- Ensure the development platform admin keeps SuperAdmin access when seeds are rerun.
UPDATE platform_admins
SET role = 'SuperAdmin'
WHERE email = 'eyramd75@gmail.com';

-- Uncomment to prove the double-booking guard works — this creates a
-- second shift that overlaps the one above and assigns the SAME staff
-- member, which should raise a 23P01 exclusion_violation:
--
-- INSERT INTO operational_shifts (id, tenant_id, venue_id, label, starts_at, ends_at)
-- VALUES ('66666666-6666-6666-6666-666666666661', '11111111-1111-1111-1111-111111111111',
--         '22222222-2222-2222-2222-222222222222', 'Overlapping Test Shift',
--         '2026-08-14 18:00:00+00', '2026-08-14 20:00:00+00');
--
-- INSERT INTO shift_assignments (tenant_id, shift_id, staff_member_id)
-- VALUES ('11111111-1111-1111-1111-111111111111',
--         '66666666-6666-6666-6666-666666666661',
--         '44444444-4444-4444-4444-444444444441');

COMMIT;
