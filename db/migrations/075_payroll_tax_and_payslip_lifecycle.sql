ALTER TABLE payroll_jurisdictions
    ADD COLUMN effective_from DATE NOT NULL DEFAULT DATE '1900-01-01',
    ADD COLUMN effective_to DATE,
    ADD COLUMN rules_version TEXT NOT NULL DEFAULT '1',
    ADD COLUMN source_url TEXT,
    ADD COLUMN status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft', 'Approved')),
    ADD COLUMN approved_at TIMESTAMPTZ,
    ADD COLUMN approved_by_user_id UUID;

ALTER TABLE payroll_line_items
    ADD COLUMN basic_pay NUMERIC(18,4) NOT NULL DEFAULT 0,
    ADD COLUMN overtime_pay NUMERIC(18,4) NOT NULL DEFAULT 0,
    ADD COLUMN tax_jurisdiction_id UUID REFERENCES payroll_jurisdictions(id),
    ADD COLUMN tax_rules_snapshot_json JSONB,
    ADD COLUMN deductions_snapshot_json JSONB,
    ADD COLUMN tax_residency_snapshot TEXT,
    ADD COLUMN tax_category_snapshot TEXT;

ALTER TABLE payroll_deduction_types
    ADD COLUMN calculation_basis TEXT NOT NULL DEFAULT 'GrossPay'
        CHECK (calculation_basis IN ('BasicPay', 'GrossPay'));

ALTER TABLE payroll_payslips
    ADD COLUMN calculation_snapshot_json JSONB;

CREATE TABLE staff_payroll_profiles (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    staff_member_id UUID NOT NULL REFERENCES staff_members(id) ON DELETE CASCADE,
    payroll_jurisdiction_id UUID NOT NULL REFERENCES payroll_jurisdictions(id),
    tax_residency TEXT NOT NULL CHECK (tax_residency IN ('Resident', 'NonResident')),
    tax_category TEXT NOT NULL DEFAULT 'Employee' CHECK (tax_category IN ('Employee', 'Casual')),
    is_junior_staff BOOLEAN NOT NULL DEFAULT FALSE,
    effective_from DATE NOT NULL,
    effective_to DATE,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (effective_to IS NULL OR effective_to >= effective_from)
);

CREATE INDEX ix_staff_payroll_profiles_effective
    ON staff_payroll_profiles (tenant_id, staff_member_id, effective_from, effective_to);

CREATE EXTENSION IF NOT EXISTS btree_gist;
ALTER TABLE staff_payroll_profiles
    ADD CONSTRAINT ex_staff_payroll_profiles_no_overlap
    EXCLUDE USING gist (
        tenant_id WITH =,
        staff_member_id WITH =,
        daterange(effective_from, COALESCE(effective_to, 'infinity'::date), '[]') WITH &&
    );

ALTER TABLE staff_deduction_assignments
    ADD CONSTRAINT ck_staff_deduction_assignment_dates
        CHECK (effective_to IS NULL OR effective_to >= effective_from),
    ADD CONSTRAINT ck_staff_deduction_assignment_amount
        CHECK ((fixed_amount IS NOT NULL AND fixed_amount >= 0 AND percentage IS NULL)
            OR (percentage IS NOT NULL AND percentage BETWEEN 0 AND 100 AND fixed_amount IS NULL));

ALTER TABLE staff_deduction_assignments
    ADD CONSTRAINT ex_staff_deduction_assignments_no_overlap
    EXCLUDE USING gist (
        tenant_id WITH =,
        staff_member_id WITH =,
        deduction_type_id WITH =,
        daterange(effective_from, COALESCE(effective_to, 'infinity'::date), '[]') WITH &&
    ) WHERE (is_active);

CREATE FUNCTION prevent_approved_payroll_rules_change()
RETURNS TRIGGER AS $$
BEGIN
    IF OLD.status = 'Approved' AND (
        NEW.country_code IS DISTINCT FROM OLD.country_code OR
        NEW.region_code IS DISTINCT FROM OLD.region_code OR
        NEW.currency_code IS DISTINCT FROM OLD.currency_code OR
        NEW.tax_year IS DISTINCT FROM OLD.tax_year OR
        NEW.tax_rules_json IS DISTINCT FROM OLD.tax_rules_json OR
        NEW.effective_from IS DISTINCT FROM OLD.effective_from OR
        NEW.effective_to IS DISTINCT FROM OLD.effective_to OR
        NEW.rules_version IS DISTINCT FROM OLD.rules_version OR
        NEW.source_url IS DISTINCT FROM OLD.source_url OR
        NEW.status IS DISTINCT FROM OLD.status
    ) THEN
        RAISE EXCEPTION 'Approved payroll tax rules are immutable; create a new rules version';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_prevent_approved_payroll_rules_change
    BEFORE UPDATE ON payroll_jurisdictions
    FOR EACH ROW EXECUTE FUNCTION prevent_approved_payroll_rules_change();

CREATE FUNCTION prevent_issued_payslip_change()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'Issued payroll payslips are immutable';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_prevent_issued_payslip_update
    BEFORE UPDATE OR DELETE ON payroll_payslips
    FOR EACH ROW EXECUTE FUNCTION prevent_issued_payslip_change();

ALTER TABLE staff_payroll_profiles ENABLE ROW LEVEL SECURITY;
ALTER TABLE staff_payroll_profiles FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON staff_payroll_profiles
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON staff_payroll_profiles
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON staff_payroll_profiles
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON staff_payroll_profiles
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON staff_payroll_profiles TO app_user;

CREATE UNIQUE INDEX uq_payroll_filing_batch_period
    ON payroll_filing_batches (tenant_id, jurisdiction_id, filing_type, period_start, period_end);

CREATE TRIGGER trg_audit_payroll_jurisdictions
    AFTER INSERT OR UPDATE OR DELETE ON payroll_jurisdictions
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_staff_payroll_profiles
    AFTER INSERT OR UPDATE OR DELETE ON staff_payroll_profiles
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_payroll_deduction_types
    AFTER INSERT OR UPDATE OR DELETE ON payroll_deduction_types
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_staff_deduction_assignments
    AFTER INSERT OR UPDATE OR DELETE ON staff_deduction_assignments
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_payroll_payslips
    AFTER INSERT OR UPDATE OR DELETE ON payroll_payslips
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_payroll_filing_batches
    AFTER INSERT OR UPDATE OR DELETE ON payroll_filing_batches
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
