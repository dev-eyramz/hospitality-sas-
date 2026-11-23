DROP TRIGGER IF EXISTS trg_audit_payroll_filing_batches ON payroll_filing_batches;
DROP TRIGGER IF EXISTS trg_audit_payroll_payslips ON payroll_payslips;
DROP TRIGGER IF EXISTS trg_audit_staff_deduction_assignments ON staff_deduction_assignments;
DROP TRIGGER IF EXISTS trg_audit_payroll_deduction_types ON payroll_deduction_types;
DROP TRIGGER IF EXISTS trg_audit_staff_payroll_profiles ON staff_payroll_profiles;
DROP TRIGGER IF EXISTS trg_audit_payroll_jurisdictions ON payroll_jurisdictions;
DROP INDEX IF EXISTS uq_payroll_filing_batch_period;

DROP TRIGGER IF EXISTS trg_prevent_issued_payslip_update ON payroll_payslips;
DROP FUNCTION IF EXISTS prevent_issued_payslip_change();

DROP TRIGGER IF EXISTS trg_prevent_approved_payroll_rules_change ON payroll_jurisdictions;
DROP FUNCTION IF EXISTS prevent_approved_payroll_rules_change();

DROP POLICY IF EXISTS tenant_isolation_select ON staff_payroll_profiles;
DROP POLICY IF EXISTS tenant_isolation_insert ON staff_payroll_profiles;
DROP POLICY IF EXISTS tenant_isolation_update ON staff_payroll_profiles;
DROP POLICY IF EXISTS tenant_isolation_delete ON staff_payroll_profiles;
DROP TABLE IF EXISTS staff_payroll_profiles;

ALTER TABLE staff_deduction_assignments
    DROP CONSTRAINT IF EXISTS ck_staff_deduction_assignment_dates,
    DROP CONSTRAINT IF EXISTS ck_staff_deduction_assignment_amount,
    DROP CONSTRAINT IF EXISTS ex_staff_deduction_assignments_no_overlap;
ALTER TABLE payroll_deduction_types DROP COLUMN IF EXISTS calculation_basis;
ALTER TABLE payroll_payslips DROP COLUMN IF EXISTS calculation_snapshot_json;
ALTER TABLE payroll_line_items
    DROP COLUMN IF EXISTS basic_pay,
    DROP COLUMN IF EXISTS overtime_pay,
    DROP COLUMN IF EXISTS tax_jurisdiction_id,
    DROP COLUMN IF EXISTS tax_rules_snapshot_json,
    DROP COLUMN IF EXISTS deductions_snapshot_json,
    DROP COLUMN IF EXISTS tax_residency_snapshot,
    DROP COLUMN IF EXISTS tax_category_snapshot;
ALTER TABLE payroll_jurisdictions
    DROP COLUMN IF EXISTS effective_from,
    DROP COLUMN IF EXISTS effective_to,
    DROP COLUMN IF EXISTS rules_version,
    DROP COLUMN IF EXISTS source_url,
    DROP COLUMN IF EXISTS status,
    DROP COLUMN IF EXISTS approved_at,
    DROP COLUMN IF EXISTS approved_by_user_id;
