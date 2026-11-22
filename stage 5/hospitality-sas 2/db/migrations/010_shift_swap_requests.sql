-- =====================================================================
-- 010_shift_swap_requests.sql
-- =====================================================================

CREATE TABLE shift_swap_requests (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    shift_assignment_id     UUID NOT NULL REFERENCES shift_assignments(id) ON DELETE CASCADE,
    requesting_staff_id     UUID NOT NULL REFERENCES staff_members(id),
    target_staff_id         UUID REFERENCES staff_members(id),  -- NULL = open to anyone qualified
    -- TEXT + CHECK, not a native Postgres ENUM type — see the note at
    -- the bottom of this file for why.
    status                  TEXT NOT NULL DEFAULT 'PendingPeer'
                                CHECK (status IN ('PendingPeer', 'PendingManager', 'Approved', 'Rejected', 'Cancelled')),
    manager_notes           TEXT,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at              TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_shift_swaps_tenant_status ON shift_swap_requests (tenant_id, status);

ALTER TABLE shift_swap_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE shift_swap_requests FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON shift_swap_requests
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON shift_swap_requests
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON shift_swap_requests
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON shift_swap_requests
    FOR DELETE USING (tenant_id = current_tenant_id());

-- NOTE: the actual eligibility rules (no completed/past shifts, no
-- overtime lock, rest-period, double-booking, role match) are enforced
-- in the application layer via ShiftSwapPolicy, reusing the same
-- ShiftSchedulingRules helper that ShiftAssignmentService uses — see
-- src/HospitalitySaaS.Application/Shifts/ShiftSwapPolicy.cs. They are
-- deliberately NOT duplicated as DB constraints here (unlike the
-- overlap exclusion constraint on shift_assignments) because these
-- rules involve multi-table temporal reasoning (weekly hour totals,
-- cross-referencing shift status) that doesn't map cleanly onto a
-- single-table CHECK or EXCLUDE constraint.
--
-- WHY TEXT + CHECK, NOT A NATIVE POSTGRES ENUM TYPE: EF Core's
-- HasConversion<string>() (used for this property in AppDbContext)
-- sends parameter values as `text`. Postgres does not implicitly cast
-- `text` to a user-defined ENUM type — every INSERT/UPDATE/WHERE
-- touching a native-enum column would fail with a type-mismatch error
-- unless Npgsql's enum type mapping is explicitly configured
-- (NpgsqlDataSourceBuilder.MapEnum<T>() at startup), which this
-- project does not do. shift_assignments.status (round 1) used
-- TEXT + CHECK and worked correctly; this file originally used a
-- native ENUM (round 3) and would have failed at runtime — fixed here
-- to match the proven pattern instead of adding global enum-mapping
-- config, which is more moving parts for the same result.
