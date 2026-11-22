-- =====================================================================
-- 023_staff_employment_and_compensation.sql
-- =====================================================================

-- ---------------------------------------------------------------------
-- Employment lifecycle fields on staff_members. is_active already
-- existed but only meant "show up in pickers or not" — it couldn't
-- distinguish "terminated" from "on leave" from "seasonal, not
-- currently scheduled." These are separate, meaningful states a real
-- staff-management workflow needs.
-- ---------------------------------------------------------------------
ALTER TABLE staff_members ADD COLUMN employment_status TEXT NOT NULL DEFAULT 'Active'
    CHECK (employment_status IN ('Active', 'OnLeave', 'Terminated'));
ALTER TABLE staff_members ADD COLUMN employment_type TEXT NOT NULL DEFAULT 'FullTime'
    CHECK (employment_type IN ('FullTime', 'PartTime', 'Seasonal', 'Contractor'));
ALTER TABLE staff_members ADD COLUMN hire_date DATE;
ALTER TABLE staff_members ADD COLUMN termination_date DATE;
ALTER TABLE staff_members ADD COLUMN termination_reason TEXT;

CREATE INDEX idx_staff_members_employment_status ON staff_members (tenant_id, venue_id, employment_status);

-- ---------------------------------------------------------------------
-- Effective-dated compensation. A raise doesn't overwrite history — it
-- adds a new record starting the day it takes effect, so a payroll run
-- for LAST month still uses LAST month's rate even if the person got a
-- raise yesterday. The exclusion constraint below prevents two
-- overlapping compensation records for the same person (e.g.
-- accidentally back-dating a raise over an existing one) — same
-- mechanism and same reasoning as the shift-overlap guard on
-- shift_assignments (006_shift_assignments.sql), reused here because
-- it's the same underlying problem: two ranges for one person must
-- never overlap.
--
-- SCOPE: pay_type is Hourly or Salary. Tipped-wage rules (a lower cash
-- wage plus a tip credit, common for servers/bartenders in the US) are
-- NOT modeled — that interacts with minimum-wage compliance in a way
-- that's genuinely jurisdiction-specific and belongs with the rest of
-- the "not attempting to fake payroll compliance" scope decision
-- below, not bolted on as a boolean flag here.
-- ---------------------------------------------------------------------
CREATE TABLE staff_compensation (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    staff_member_id     UUID NOT NULL REFERENCES staff_members(id) ON DELETE CASCADE,
    pay_type            TEXT NOT NULL CHECK (pay_type IN ('Hourly', 'Salary')),
    hourly_rate         NUMERIC(8,2),
    annual_salary       NUMERIC(10,2),
    effective_from      DATE NOT NULL,
    effective_to        DATE,   -- NULL = currently in effect
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (effective_to IS NULL OR effective_to >= effective_from),
    CHECK (
        (pay_type = 'Hourly' AND hourly_rate IS NOT NULL AND annual_salary IS NULL)
        OR
        (pay_type = 'Salary' AND annual_salary IS NOT NULL AND hourly_rate IS NULL)
    ),
    EXCLUDE USING gist (
        staff_member_id WITH =,
        daterange(effective_from, effective_to, '[]') WITH &&
    )
);

CREATE INDEX idx_staff_compensation_tenant_staff ON staff_compensation (tenant_id, staff_member_id, effective_from DESC);

CREATE OR REPLACE FUNCTION assert_compensation_staff_member_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM staff_members WHERE id = NEW.staff_member_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'staff_member_id % does not belong to tenant %', NEW.staff_member_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_staff_compensation_tenant_check
    BEFORE INSERT OR UPDATE ON staff_compensation
    FOR EACH ROW EXECUTE FUNCTION assert_compensation_staff_member_same_tenant();

ALTER TABLE staff_compensation ENABLE ROW LEVEL SECURITY;
ALTER TABLE staff_compensation FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON staff_compensation FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON staff_compensation FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON staff_compensation FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON staff_compensation FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_staff_compensation
    AFTER INSERT OR UPDATE OR DELETE ON staff_compensation
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
