-- =====================================================================
-- 049_dining_sections_table_combining_and_promotions.sql
-- Closes: floor plan sections/zones, table layout coordinates, server
-- section assignments, table combining (§14), and promotions/coupons
-- (§18, also closes §9's "discount / promo codes").
-- =====================================================================

CREATE TABLE dining_sections (
    id         UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id  UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id   UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name       TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_dining_sections_venue_name ON dining_sections (venue_id, name);

ALTER TABLE dining_sections ENABLE ROW LEVEL SECURITY;
ALTER TABLE dining_sections FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON dining_sections FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON dining_sections FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON dining_sections FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON dining_sections FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON dining_sections TO app_user;

-- Nullable FK (ON DELETE SET NULL — same "categorization is optional"
-- posture as menu/inventory categories) plus x/y coordinates for a
-- simple floor-plan layout — closes "Table layout / visual map." Units
-- are deliberately unspecified (just NUMERIC, no fixed grid size) —
-- interpreting them as pixels, feet, or grid cells is a frontend
-- rendering decision, not something the API should dictate.
ALTER TABLE dining_tables ADD COLUMN section_id UUID REFERENCES dining_sections(id) ON DELETE SET NULL;
ALTER TABLE dining_tables ADD COLUMN pos_x NUMERIC(10, 2);
ALTER TABLE dining_tables ADD COLUMN pos_y NUMERIC(10, 2);

-- "Which server covers which tables" — scoped to a single service
-- date (not a recurring weekly schedule), since coverage genuinely
-- changes day to day. Re-assigning a section on the same date updates
-- the existing row (unique on section_id+assigned_date) rather than
-- stacking history — this is "who's covering it right now," not an
-- audit trail of every reassignment.
CREATE TABLE server_section_assignments (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id        UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    dining_section_id UUID NOT NULL REFERENCES dining_sections(id) ON DELETE CASCADE,
    staff_member_id  UUID NOT NULL REFERENCES staff_members(id) ON DELETE CASCADE,
    assigned_date    DATE NOT NULL,
    created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_server_section_assignments_section_date ON server_section_assignments (dining_section_id, assigned_date);

ALTER TABLE server_section_assignments ENABLE ROW LEVEL SECURITY;
ALTER TABLE server_section_assignments FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON server_section_assignments FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON server_section_assignments FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON server_section_assignments FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON server_section_assignments FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON server_section_assignments TO app_user;

-- "Combine tables" — a lightweight grouping for a party bigger than
-- any single table, active until explicitly released. Deliberately
-- doesn't touch dining_tables.status itself (still Available/Occupied
-- as normal order/reservation flow already manages it) — combining is
-- an orthogonal "these tables are pushed together right now" fact, not
-- a replacement for the existing occupancy state machine.
CREATE TABLE table_combinations (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id    UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    released_at TIMESTAMPTZ
);

CREATE TABLE table_combination_members (
    table_combination_id UUID NOT NULL REFERENCES table_combinations(id) ON DELETE CASCADE,
    dining_table_id       UUID NOT NULL REFERENCES dining_tables(id) ON DELETE CASCADE,
    PRIMARY KEY (table_combination_id, dining_table_id)
);

ALTER TABLE table_combinations ENABLE ROW LEVEL SECURITY;
ALTER TABLE table_combinations FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON table_combinations FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON table_combinations FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON table_combinations FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE ON table_combinations TO app_user;

-- table_combination_members has no tenant_id of its own (a pure join
-- table) and thus no RLS policy of its own — access is gated entirely
-- by table_combinations' policy via the FK, same pattern as
-- order_split_line_allocations relative to order_splits.
GRANT SELECT, INSERT, DELETE ON table_combination_members TO app_user;

-- Promotions / coupons.
CREATE TABLE promotions (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id        UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id         UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    code             TEXT NOT NULL,
    description      TEXT,
    discount_type    TEXT NOT NULL CHECK (discount_type IN ('Percent', 'Fixed')),
    discount_value   NUMERIC(10, 2) NOT NULL CHECK (discount_value > 0),
    is_active        BOOLEAN NOT NULL DEFAULT TRUE,
    starts_at        TIMESTAMPTZ,
    ends_at          TIMESTAMPTZ,
    max_redemptions  INT,          -- nullable = unlimited
    redemption_count INT NOT NULL DEFAULT 0,
    created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_promotions_venue_code ON promotions (venue_id, code);

ALTER TABLE promotions ENABLE ROW LEVEL SECURITY;
ALTER TABLE promotions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON promotions FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON promotions FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON promotions FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON promotions FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON promotions TO app_user;

-- One redemption per order, ever — the unique index on order_id (not
-- (promotion_id, order_id)) is deliberate: it stops an order from
-- stacking two DIFFERENT promo codes as much as it stops reusing the
-- same one, since OrderService.ApplyDiscountAsync (which
-- PromotionService reuses — see that class's doc comment) overwrites
-- DiscountAmount rather than adding to it, so a second redemption
-- would silently clobber the first, not stack with it. Blocking it
-- outright is more honest than allowing a call that quietly does the
-- wrong thing.
CREATE TABLE promotion_redemptions (
    id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id      UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    promotion_id   UUID NOT NULL REFERENCES promotions(id) ON DELETE CASCADE,
    order_id       UUID NOT NULL,
    discount_amount NUMERIC(10, 2) NOT NULL,
    redeemed_at    TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_promotion_redemptions_order ON promotion_redemptions (order_id);

ALTER TABLE promotion_redemptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE promotion_redemptions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON promotion_redemptions FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON promotion_redemptions FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT ON promotion_redemptions TO app_user;
