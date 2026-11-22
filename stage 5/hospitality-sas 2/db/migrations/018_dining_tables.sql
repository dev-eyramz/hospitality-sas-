-- =====================================================================
-- 018_dining_tables.sql
-- =====================================================================

-- TEXT + CHECK, not a native Postgres ENUM — see the note in
-- 010_shift_swap_requests.sql for why.

CREATE TABLE dining_tables (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id        UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    label           TEXT NOT NULL,
    seat_capacity   INT NOT NULL CHECK (seat_capacity > 0),
    status          TEXT NOT NULL DEFAULT 'Available' CHECK (status IN ('Available', 'Occupied', 'Reserved')),
    UNIQUE (venue_id, label)
);

CREATE INDEX idx_dining_tables_tenant_venue ON dining_tables (tenant_id, venue_id, status);

CREATE TRIGGER trg_dining_tables_venue_tenant_check
    BEFORE INSERT OR UPDATE ON dining_tables
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE dining_tables ENABLE ROW LEVEL SECURITY;
ALTER TABLE dining_tables FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON dining_tables FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON dining_tables FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON dining_tables FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON dining_tables FOR DELETE USING (tenant_id = current_tenant_id());
