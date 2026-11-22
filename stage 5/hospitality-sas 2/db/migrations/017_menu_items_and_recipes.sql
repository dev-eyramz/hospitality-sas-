-- =====================================================================
-- 017_menu_items_and_recipes.sql
-- =====================================================================

CREATE TABLE menu_items (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id        UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name            TEXT NOT NULL,
    description     TEXT,
    category        TEXT,
    price           NUMERIC(10,2) NOT NULL CHECK (price >= 0),
    is_available    BOOLEAN NOT NULL DEFAULT TRUE,   -- manual 86 override, independent of stock
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (venue_id, name)
);

CREATE INDEX idx_menu_items_tenant_venue ON menu_items (tenant_id, venue_id, is_active, category);

CREATE TRIGGER trg_menu_items_venue_tenant_check
    BEFORE INSERT OR UPDATE ON menu_items
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE menu_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE menu_items FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON menu_items FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON menu_items FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON menu_items FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON menu_items FOR DELETE USING (tenant_id = current_tenant_id());

-- ---------------------------------------------------------------------
-- Recipe / bill-of-materials: how much of one inventory item one unit
-- of a menu item consumes. This is what makes "can we still sell this"
-- and "decrement stock on sale" possible — without it, inventory and
-- menu are two unconnected tables.
-- ---------------------------------------------------------------------
CREATE TABLE menu_item_ingredients (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    menu_item_id        UUID NOT NULL REFERENCES menu_items(id) ON DELETE CASCADE,
    inventory_item_id   UUID NOT NULL REFERENCES inventory_items(id),
    quantity_required   NUMERIC(12,3) NOT NULL CHECK (quantity_required > 0),
    UNIQUE (menu_item_id, inventory_item_id)
);

CREATE INDEX idx_menu_item_ingredients_menu_item ON menu_item_ingredients (menu_item_id);
CREATE INDEX idx_menu_item_ingredients_inventory_item ON menu_item_ingredients (inventory_item_id);

-- Cross-tenant guard: a menu item's ingredient must be an inventory
-- item belonging to the SAME tenant (and in practice the same venue,
-- checked at the app layer since it's a two-hop relationship RLS alone
-- can't express as cleanly as the direct FK triggers elsewhere).
CREATE OR REPLACE FUNCTION assert_menu_item_ingredient_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM menu_items m
        JOIN inventory_items i ON i.id = NEW.inventory_item_id
        WHERE m.id = NEW.menu_item_id
          AND m.tenant_id = NEW.tenant_id
          AND i.tenant_id = NEW.tenant_id
          AND i.venue_id = m.venue_id
    ) THEN
        RAISE EXCEPTION 'menu_item_id % and inventory_item_id % must belong to the same tenant and venue', NEW.menu_item_id, NEW.inventory_item_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_menu_item_ingredients_tenant_check
    BEFORE INSERT OR UPDATE ON menu_item_ingredients
    FOR EACH ROW EXECUTE FUNCTION assert_menu_item_ingredient_same_tenant();

ALTER TABLE menu_item_ingredients ENABLE ROW LEVEL SECURITY;
ALTER TABLE menu_item_ingredients FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON menu_item_ingredients FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON menu_item_ingredients FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON menu_item_ingredients FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON menu_item_ingredients FOR DELETE USING (tenant_id = current_tenant_id());
