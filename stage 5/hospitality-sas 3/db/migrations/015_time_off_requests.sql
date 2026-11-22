-- =====================================================================
-- 015_time_off_requests.sql
-- Closes a real gap in the scheduling rules shipped so far: nothing
-- currently stops a manager (or the swap workflow) from assigning a
-- shift to someone on approved leave.
-- =====================================================================

CREATE TABLE time_off_requests (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    staff_member_id     UUID NOT NULL REFERENCES staff_members(id) ON DELETE CASCADE,
    starts_at           TIMESTAMPTZ NOT NULL,
    ends_at             TIMESTAMPTZ NOT NULL,
    reason              TEXT,
    -- TEXT + CHECK, not a native Postgres ENUM — see 010_shift_swap_requests.sql
    -- for why (EF's HasConversion<string>() + native enum columns
    -- don't work together without extra Npgsql config this project
    -- doesn't have).
    status              TEXT NOT NULL DEFAULT 'Pending'
                            CHECK (status IN ('Pending', 'Approved', 'Rejected', 'Cancelled')),
    reviewed_by_staff_id UUID REFERENCES staff_members(id),
    reviewer_notes      TEXT,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (ends_at > starts_at)
);

CREATE INDEX idx_time_off_tenant_staff_status ON time_off_requests (tenant_id, staff_member_id, status);

-- Fast lookup for "does this staff member have approved leave
-- overlapping this shift" — the query ShiftSchedulingRules runs on
-- every assignment/swap check.
CREATE INDEX idx_time_off_approved_range ON time_off_requests (staff_member_id, starts_at, ends_at)
    WHERE status = 'Approved';

ALTER TABLE time_off_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE time_off_requests FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON time_off_requests
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON time_off_requests
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON time_off_requests
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON time_off_requests
    FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_time_off_requests
    AFTER INSERT OR UPDATE OR DELETE ON time_off_requests
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
