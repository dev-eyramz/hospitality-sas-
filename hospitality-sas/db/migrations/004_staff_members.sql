-- =====================================================================
-- 004_staff_members.sql
-- =====================================================================

CREATE TABLE staff_members (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id        UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    staff_role_id   UUID NOT NULL REFERENCES staff_roles(id),
    first_name      TEXT NOT NULL,
    last_name       TEXT NOT NULL,
    email           TEXT,
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, email)
);

CREATE INDEX idx_staff_members_tenant ON staff_members (tenant_id, venue_id, is_active);

-- Cross-tenant referential guard: staff_role_id must belong to the same
-- tenant as the staff_members row. FKs alone can't express this
-- (Postgres has no "composite FK to composite unique key across two
-- tables" shortcut here), so it's enforced via a trigger.
CREATE OR REPLACE FUNCTION assert_staff_role_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM staff_roles
        WHERE id = NEW.staff_role_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'staff_role_id % does not belong to tenant %', NEW.staff_role_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_staff_members_role_tenant_check
    BEFORE INSERT OR UPDATE ON staff_members
    FOR EACH ROW EXECUTE FUNCTION assert_staff_role_same_tenant();

-- Same guard for venue_id
CREATE OR REPLACE FUNCTION assert_venue_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM venues
        WHERE id = NEW.venue_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'venue_id % does not belong to tenant %', NEW.venue_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_staff_members_venue_tenant_check
    BEFORE INSERT OR UPDATE ON staff_members
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE staff_members ENABLE ROW LEVEL SECURITY;
ALTER TABLE staff_members FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON staff_members
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON staff_members
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON staff_members
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON staff_members
    FOR DELETE USING (tenant_id = current_tenant_id());
