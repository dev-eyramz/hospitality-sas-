-- =====================================================================
-- 005_operational_shifts.sql
-- =====================================================================

CREATE TABLE operational_shifts (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id    UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    label       TEXT NOT NULL DEFAULT '',      -- e.g. "Fri Dinner Service"
    starts_at   TIMESTAMPTZ NOT NULL,
    ends_at     TIMESTAMPTZ NOT NULL,
    required_headcount INT NOT NULL DEFAULT 1 CHECK (required_headcount >= 0),
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (ends_at > starts_at)
);

CREATE INDEX idx_shifts_tenant_venue_time ON operational_shifts (tenant_id, venue_id, starts_at);

CREATE TRIGGER trg_shifts_venue_tenant_check
    BEFORE INSERT OR UPDATE ON operational_shifts
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE operational_shifts ENABLE ROW LEVEL SECURITY;
ALTER TABLE operational_shifts FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON operational_shifts
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON operational_shifts
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON operational_shifts
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON operational_shifts
    FOR DELETE USING (tenant_id = current_tenant_id());
