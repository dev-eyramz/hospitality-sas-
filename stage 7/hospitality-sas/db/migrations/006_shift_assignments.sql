-- =====================================================================
-- 006_shift_assignments.sql
-- =====================================================================

CREATE EXTENSION IF NOT EXISTS btree_gist;  -- needed for the exclusion constraint below

CREATE TABLE shift_assignments (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    shift_id        UUID NOT NULL REFERENCES operational_shifts(id) ON DELETE CASCADE,
    staff_member_id UUID NOT NULL REFERENCES staff_members(id) ON DELETE CASCADE,
    status          TEXT NOT NULL DEFAULT 'scheduled'
                        CHECK (status IN ('scheduled','confirmed','no_show','completed','cancelled')),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (shift_id, staff_member_id)
);

CREATE INDEX idx_assignments_tenant_shift ON shift_assignments (tenant_id, shift_id);
CREATE INDEX idx_assignments_tenant_staff ON shift_assignments (tenant_id, staff_member_id);

-- Denormalized time range copied from the parent shift, kept in sync by
-- trigger, purely so we can build a GiST exclusion constraint that
-- prevents the SAME staff member being double-booked onto two
-- overlapping shifts. This is the guardrail the hospitality domain
-- actually needs (a bartender can't be in two places at once).
ALTER TABLE shift_assignments ADD COLUMN shift_range TSTZRANGE;

CREATE OR REPLACE FUNCTION sync_shift_assignment_range()
RETURNS TRIGGER AS $$
DECLARE
    v_start TIMESTAMPTZ;
    v_end   TIMESTAMPTZ;
    v_tenant UUID;
BEGIN
    SELECT starts_at, ends_at, tenant_id INTO v_start, v_end, v_tenant
    FROM operational_shifts WHERE id = NEW.shift_id;

    IF v_tenant IS DISTINCT FROM NEW.tenant_id THEN
        RAISE EXCEPTION 'shift_id % does not belong to tenant %', NEW.shift_id, NEW.tenant_id;
    END IF;

    NEW.shift_range := tstzrange(v_start, v_end, '[)');
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_sync_shift_assignment_range
    BEFORE INSERT OR UPDATE ON shift_assignments
    FOR EACH ROW EXECUTE FUNCTION sync_shift_assignment_range();

-- The actual double-booking guard: for a given staff member, no two
-- active assignments may have overlapping shift_range values.
ALTER TABLE shift_assignments
    ADD CONSTRAINT no_overlapping_assignments
    EXCLUDE USING GIST (
        staff_member_id WITH =,
        shift_range WITH &&
    ) WHERE (status NOT IN ('cancelled','no_show'));

ALTER TABLE shift_assignments ENABLE ROW LEVEL SECURITY;
ALTER TABLE shift_assignments FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON shift_assignments
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON shift_assignments
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON shift_assignments
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON shift_assignments
    FOR DELETE USING (tenant_id = current_tenant_id());
