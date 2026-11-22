-- =====================================================================
-- 016_inventory_items.sql
-- Venue-scoped: stock physically sits at one location, so inventory
-- is keyed by venue_id, not just tenant_id.
-- =====================================================================

-- TEXT + CHECK, not native Postgres ENUM types — see the note in
-- 010_shift_swap_requests.sql for why (EF's HasConversion<string>()
-- sends `text` parameters; Postgres doesn't implicitly cast those to
-- user-defined enum columns without extra Npgsql config this project
-- doesn't set up).

CREATE TABLE inventory_items (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name                TEXT NOT NULL,
    unit                TEXT NOT NULL CHECK (unit IN ('Each', 'G', 'Kg', 'Ml', 'L', 'Oz', 'Lb')),
    current_quantity    NUMERIC(12,3) NOT NULL DEFAULT 0,
    reorder_threshold   NUMERIC(12,3) NOT NULL DEFAULT 0,
    is_active           BOOLEAN NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (venue_id, name),
    -- Authoritative guard against overselling under concurrency — same
    -- role as the shift_assignments exclusion constraint. An UPDATE
    -- that would drive stock negative fails this CHECK and the whole
    -- transaction rolls back, regardless of what the application-layer
    -- pre-check in InventoryService concluded a moment earlier.
    CHECK (current_quantity >= 0)
);

CREATE INDEX idx_inventory_items_tenant_venue ON inventory_items (tenant_id, venue_id, is_active);
-- Cheap way to find items needing reorder without scanning everything.
CREATE INDEX idx_inventory_items_low_stock ON inventory_items (venue_id)
    WHERE current_quantity <= reorder_threshold;

CREATE TRIGGER trg_inventory_items_venue_tenant_check
    BEFORE INSERT OR UPDATE ON inventory_items
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE inventory_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_items FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON inventory_items FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON inventory_items FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON inventory_items FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON inventory_items FOR DELETE USING (tenant_id = current_tenant_id());

-- ---------------------------------------------------------------------
-- Stock movement ledger — append-only, same pattern as audit_logs.
-- current_quantity on inventory_items is the fast-read materialized
-- value; this table is how it got there. Both are written in the same
-- transaction by the application (InventoryService), never derived
-- from one another automatically by a trigger — a trigger-maintained
-- balance is tempting but makes ad-hoc corrections (a manual stock
-- recount) harder to reason about than an explicit "Adjusted" movement
-- row the app writes deliberately.
-- ---------------------------------------------------------------------
CREATE TABLE stock_movements (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    inventory_item_id   UUID NOT NULL REFERENCES inventory_items(id) ON DELETE CASCADE,
    movement_type       TEXT NOT NULL CHECK (movement_type IN ('Received', 'Sold', 'Wasted', 'Adjusted')),
    quantity_delta      NUMERIC(12,3) NOT NULL,   -- positive = added, negative = consumed
    reference_order_id  UUID,                      -- FK added in 019 after orders exists
    notes               TEXT,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_stock_movements_tenant_item_time ON stock_movements (tenant_id, inventory_item_id, created_at DESC);

-- Append-only: no UPDATE/DELETE grants to app_user, matching audit_logs.
REVOKE UPDATE, DELETE ON stock_movements FROM app_user;
GRANT INSERT, SELECT ON stock_movements TO app_user;

ALTER TABLE stock_movements ENABLE ROW LEVEL SECURITY;
ALTER TABLE stock_movements FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON stock_movements FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON stock_movements FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
