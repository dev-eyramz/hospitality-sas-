-- =====================================================================
-- 048_menu_and_inventory_costing.sql
-- Closes "Menu item cost calculation (sum ingredient costs)" and
-- "Category management" (inventory categories). Neither was
-- computable/existed before this: inventory_items had no cost basis
-- at all, and had no category grouping beyond a free-text name.
-- =====================================================================

-- "Last cost" costing method — set manually, or automatically updated
-- to the most recently received purchase order line's unit cost (see
-- SupplierManagementService.ReceivePurchaseOrderAsync, updated in this
-- same round). Nullable: an item that's never been received via a PO
-- and never had a cost set manually genuinely has no cost basis yet —
-- MenuItemsController.GetCost treats that as "unknown," not zero.
ALTER TABLE inventory_items ADD COLUMN unit_cost NUMERIC(12, 4);

CREATE TABLE inventory_categories (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id    UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name        TEXT NOT NULL,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_inventory_categories_venue_name ON inventory_categories (venue_id, name);

ALTER TABLE inventory_categories ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_categories FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON inventory_categories
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON inventory_categories
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON inventory_categories
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON inventory_categories
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON inventory_categories TO app_user;

-- Nullable FK, not required — same "categorization is optional
-- metadata, not a data-entry gate" posture as menu_items.category
-- (which is a free-text nullable string, not a required FK either).
-- ON DELETE SET NULL: deleting a category un-categorizes its items
-- rather than blocking the delete or cascading item deletion — losing
-- a grouping label is a much smaller consequence than either of those.
ALTER TABLE inventory_items ADD COLUMN inventory_category_id UUID REFERENCES inventory_categories(id) ON DELETE SET NULL;

-- Menu categories — same shape as inventory_categories, kept as a
-- SEPARATE table rather than reusing it: menu_items.category is
-- already a free-text string used for grouping/filtering
-- (MenuItemsController's List groups by it), and a real menu-category
-- CRUD surface should let a manager rename a category and have every
-- item using it move together, not require typing the string
-- identically everywhere. FK's ON DELETE SET NULL mirrors the
-- inventory version.
CREATE TABLE menu_categories (
    id            UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id     UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id      UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name          TEXT NOT NULL,
    display_order INT NOT NULL DEFAULT 0,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_menu_categories_venue_name ON menu_categories (venue_id, name);

ALTER TABLE menu_categories ENABLE ROW LEVEL SECURITY;
ALTER TABLE menu_categories FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON menu_categories
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON menu_categories
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON menu_categories
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON menu_categories
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON menu_categories TO app_user;

-- menu_items.category (free-text) is left as-is, NOT migrated to a
-- required FK — that would be a breaking change to every existing
-- menu item, and the free-text field still works for simple filtering
-- (MenuItemsController.List already groups by it). menu_category_id
-- is an ADDITIONAL, optional, richer alternative for tenants that want
-- ordered/renameable categories; the two are independent, not kept in
-- sync with each other.
ALTER TABLE menu_items ADD COLUMN menu_category_id UUID REFERENCES menu_categories(id) ON DELETE SET NULL;
