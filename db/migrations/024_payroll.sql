-- =====================================================================
-- 024_payroll.sql
-- Computes GROSS pay from actual clocked hours × effective-dated rate,
-- with overtime split at the same 40-hr/week threshold already used
-- for scheduling warnings (ShiftSchedulingRules.LaborRules). Does NOT
-- compute tax withholding, net pay, or anything requiring
-- jurisdiction-specific payroll-tax knowledge — see the note on
-- payroll_line_items below and the round 9 README section for why
-- that's a deliberate scope boundary, not an oversight.
-- =====================================================================

CREATE TABLE tenant_pay_period_config (
    tenant_id           UUID PRIMARY KEY REFERENCES tenants(id) ON DELETE CASCADE,
    period_type         TEXT NOT NULL CHECK (period_type IN ('Weekly', 'Biweekly', 'SemiMonthly', 'Monthly')),
    anchor_start_date   DATE NOT NULL   -- the start date of some known period, used to compute period boundaries forward/backward
);
-- No RLS needed: PK is tenant_id itself, one row per tenant, always
-- read through the tenant-scoped app connection which can only ever
-- see its own row via ordinary WHERE tenant_id = current_tenant_id()
-- usage at the application layer. Kept simple rather than adding RLS
-- machinery for a single-row-per-tenant config table.

CREATE TABLE payroll_runs (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    period_start    DATE NOT NULL,
    period_end      DATE NOT NULL,
    status          TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Finalized', 'Paid', 'Voided')),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    finalized_at    TIMESTAMPTZ,
    paid_at         TIMESTAMPTZ,
    CHECK (period_end >= period_start),
    UNIQUE (tenant_id, period_start, period_end)
);

CREATE INDEX idx_payroll_runs_tenant_status ON payroll_runs (tenant_id, status, period_start DESC);

ALTER TABLE payroll_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_runs FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON payroll_runs FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON payroll_runs FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON payroll_runs FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_payroll_runs
    AFTER INSERT OR UPDATE OR DELETE ON payroll_runs
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

-- ---------------------------------------------------------------------
CREATE TABLE payroll_line_items (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    payroll_run_id      UUID NOT NULL REFERENCES payroll_runs(id) ON DELETE CASCADE,
    staff_member_id     UUID NOT NULL REFERENCES staff_members(id),
    regular_hours       NUMERIC(6,2) NOT NULL DEFAULT 0 CHECK (regular_hours >= 0),
    overtime_hours      NUMERIC(6,2) NOT NULL DEFAULT 0 CHECK (overtime_hours >= 0),
    pay_type_snapshot   TEXT NOT NULL CHECK (pay_type_snapshot IN ('Hourly', 'Salary')),
    -- Snapshotted, not looked up live, on purpose: if someone's rate
    -- changes AFTER this run is finalized, this line item must keep
    -- showing what they were actually paid for this period, not
    -- silently drift to today's rate.
    hourly_rate_snapshot   NUMERIC(8,2),
    salary_snapshot        NUMERIC(10,2),
    -- GROSS pay only. No tax_withheld, no net_pay column — this system
    -- does not calculate withholding (see file header). Adding columns
    -- for numbers this system can't correctly compute would be worse
    -- than not having them: an empty/zero tax_withheld column looks
    -- like "no taxes owed," which is wrong and dangerous to display
    -- next to a real dollar figure.
    gross_pay           NUMERIC(10,2) NOT NULL DEFAULT 0 CHECK (gross_pay >= 0),
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (payroll_run_id, staff_member_id)
);

CREATE INDEX idx_payroll_line_items_run ON payroll_line_items (payroll_run_id);
CREATE INDEX idx_payroll_line_items_staff ON payroll_line_items (tenant_id, staff_member_id);

CREATE OR REPLACE FUNCTION assert_payroll_line_staff_same_tenant()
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

CREATE TRIGGER trg_payroll_line_items_tenant_check
    BEFORE INSERT OR UPDATE ON payroll_line_items
    FOR EACH ROW EXECUTE FUNCTION assert_payroll_line_staff_same_tenant();

ALTER TABLE payroll_line_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_line_items FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON payroll_line_items FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON payroll_line_items FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON payroll_line_items FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON payroll_line_items FOR DELETE USING (tenant_id = current_tenant_id());
