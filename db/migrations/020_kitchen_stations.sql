-- =====================================================================
-- 020_kitchen_stations.sql
-- =====================================================================

CREATE TABLE kitchen_stations (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id        UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name            TEXT NOT NULL,
    display_order   INT NOT NULL DEFAULT 0,
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    UNIQUE (venue_id, name)
);

CREATE INDEX idx_kitchen_stations_tenant_venue ON kitchen_stations (tenant_id, venue_id, is_active);

CREATE TRIGGER trg_kitchen_stations_venue_tenant_check
    BEFORE INSERT OR UPDATE ON kitchen_stations
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE kitchen_stations ENABLE ROW LEVEL SECURITY;
ALTER TABLE kitchen_stations FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON kitchen_stations FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON kitchen_stations FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON kitchen_stations FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON kitchen_stations FOR DELETE USING (tenant_id = current_tenant_id());

-- ---------------------------------------------------------------------
-- Which station preps a given menu item. Nullable: an item with no
-- station assigned still sells fine, it just lands on an "unrouted"
-- ticket (see KitchenTicketService) instead of a specific station's
-- screen — a soft failure mode, not a blocker, since forcing every
-- menu item to have a station before this ships would be an awkward
-- migration requirement on existing data.
--
-- SCOPE NOTE: one station per menu item. A dish that genuinely spans
-- two stations (e.g. a burger needing both Grill and Fry) isn't
-- modeled — it would need per-ingredient or per-preparation-step
-- station routing, which is real complexity deferred to the backlog
-- rather than approximated here.
-- ---------------------------------------------------------------------
ALTER TABLE menu_items ADD COLUMN kitchen_station_id UUID REFERENCES kitchen_stations(id);

CREATE OR REPLACE FUNCTION assert_menu_item_station_same_tenant_venue()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.kitchen_station_id IS NULL THEN
        RETURN NEW;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM kitchen_stations
        WHERE id = NEW.kitchen_station_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'kitchen_station_id % does not belong to tenant %/venue %', NEW.kitchen_station_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_menu_items_station_check
    BEFORE INSERT OR UPDATE ON menu_items
    FOR EACH ROW EXECUTE FUNCTION assert_menu_item_station_same_tenant_venue();
