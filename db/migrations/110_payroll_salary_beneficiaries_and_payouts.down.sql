DROP TRIGGER IF EXISTS tenant_payment_beneficiaries_staff_tenant ON tenant_payment_beneficiaries;
DROP FUNCTION IF EXISTS assert_salary_beneficiary_staff_tenant();
DROP INDEX IF EXISTS uq_tenant_payment_beneficiaries_staff;
ALTER TABLE tenant_payment_beneficiaries DROP COLUMN IF EXISTS staff_member_id;

DROP TRIGGER IF EXISTS payroll_payslips_salary_payout_tenant ON payroll_payslips;
DROP FUNCTION IF EXISTS assert_payroll_salary_payout_tenant();
DROP INDEX IF EXISTS ix_payroll_payslips_salary_payout;
ALTER TABLE payroll_payslips DROP COLUMN IF EXISTS salary_payout_id;

CREATE OR REPLACE FUNCTION prevent_issued_payslip_change()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'Issued payroll payslips are immutable';
END;
$$ LANGUAGE plpgsql;
