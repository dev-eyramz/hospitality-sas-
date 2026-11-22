-- =====================================================================
-- 002_venues.sql
-- =====================================================================

CREATE TABLE venues (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name        TEXT NOT NULL,
    venue_type  TEXT NOT NULL CHECK (venue_type IN ('Restaurant','Bar','Spot','Lounge')),
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Composite index: tenant_id MUST lead, or RLS-filtered scans degrade to
-- full table scans at scale.
CREATE INDEX idx_venues_tenant ON venues (tenant_id, created_at DESC);

ALTER TABLE venues ENABLE ROW LEVEL SECURITY;
-- FORCE is required so RLS also applies to the table owner. Without
-- this, if `app_user` (or any migration role) ever owns the table,
-- policies are silently skipped for that role.
ALTER TABLE venues FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON venues
    FOR SELECT USING (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_insert ON venues
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_update ON venues
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_delete ON venues
    FOR DELETE USING (tenant_id = current_tenant_id());
