-- =====================================================================
-- 003_staff_roles.sql
-- Normalized role catalog, tenant-scoped so each venue type only
-- exposes the roles relevant to it (a Bar tenant doesn't need
-- "Sommelier" cluttering their picker).
-- =====================================================================

CREATE TABLE staff_roles (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    functional_group    TEXT NOT NULL CHECK (functional_group IN (
                            'Management',        -- GM, Assistant Manager, F&B Manager
                            'Beverage',           -- Bartender, Mixologist, Sommelier
                            'Kitchen',             -- Executive Chef, Line Cook, Dishwasher
                            'GuestExperience',     -- Host, Server, Food Runner, Security
                            'Support',             -- Barback, Maintenance/AV, Sustainability
                            'Emerging'             -- Guest Experience Mgr, Digital Marketing, Delivery
                         )),
    title               TEXT NOT NULL,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, title)
);

CREATE INDEX idx_staff_roles_tenant ON staff_roles (tenant_id, functional_group);

ALTER TABLE staff_roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE staff_roles FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON staff_roles
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON staff_roles
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON staff_roles
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON staff_roles
    FOR DELETE USING (tenant_id = current_tenant_id());
