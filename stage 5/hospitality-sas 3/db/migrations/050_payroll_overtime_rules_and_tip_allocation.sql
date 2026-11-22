-- =====================================================================
-- 050_payroll_overtime_rules_and_tip_allocation.sql
-- Closes "Overtime rules configuration" and "Tip allocation in
-- payroll."
-- =====================================================================

-- One row per tenant (tenant_id doubles as the PK — a settings
-- singleton, same shape as would exist for any other per-tenant
-- config that isn't itself a list of things). Absence of a row means
-- "use the built-in defaults" (40hrs/1.5x, tips not included) —
-- PayrollService falls back to those rather than requiring every
-- tenant to explicitly create a row before running payroll at all.
CREATE TABLE tenant_payroll_settings (
    tenant_id                UUID PRIMARY KEY REFERENCES tenants(id) ON DELETE CASCADE,
    overtime_threshold_hours NUMERIC(5, 2) NOT NULL DEFAULT 40.0,
    overtime_multiplier      NUMERIC(4, 2) NOT NULL DEFAULT 1.5,
    -- FALSE by default — see PayrollService.ComputeTipsAllocatedAsync's
    -- doc comment for why this is opt-in, not automatic: many venues
    -- already pay out tips via the POS/cash drawer nightly, and
    -- silently adding them into payroll gross pay too would double-pay
    -- staff. A tenant must deliberately turn this on knowing tips
    -- AREN'T being distributed any other way.
    include_tips_in_payroll  BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at                TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE tenant_payroll_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_payroll_settings FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_payroll_settings FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_payroll_settings FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_payroll_settings FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE ON tenant_payroll_settings TO app_user;

-- Snapshotted onto the line item at run time (same reasoning as
-- hourly_rate_snapshot/open_entry_count elsewhere on this table — a
-- historical run shouldn't change if tip totals or settings change
-- later). Separate from gross_pay, not folded silently into it — a
-- payroll report needs to be able to show "here's the wage portion,
-- here's the tip portion" even when include_tips_in_payroll is on.
ALTER TABLE payroll_line_items ADD COLUMN tips_allocated NUMERIC(10, 2) NOT NULL DEFAULT 0;
