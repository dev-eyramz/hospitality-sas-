ALTER TABLE tenant_payment_beneficiaries
    ADD COLUMN staff_member_id UUID REFERENCES staff_members(id) ON DELETE RESTRICT;

CREATE UNIQUE INDEX uq_tenant_payment_beneficiaries_staff
    ON tenant_payment_beneficiaries (tenant_id, staff_member_id)
    WHERE staff_member_id IS NOT NULL;

CREATE FUNCTION assert_salary_beneficiary_staff_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.staff_member_id IS NOT NULL THEN
        IF NEW.category <> 'salary' OR NOT EXISTS (
            SELECT 1
            FROM staff_members staff
            WHERE staff.id = NEW.staff_member_id
              AND staff.tenant_id = NEW.tenant_id
        ) THEN
            RAISE EXCEPTION 'Salary beneficiaries must link to staff in the same tenant.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF NEW.category = 'salary' THEN
        RAISE EXCEPTION 'Salary beneficiaries must link to a staff member.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER tenant_payment_beneficiaries_staff_tenant
    BEFORE INSERT OR UPDATE OF tenant_id, staff_member_id, category
    ON tenant_payment_beneficiaries
    FOR EACH ROW EXECUTE FUNCTION assert_salary_beneficiary_staff_tenant();

ALTER TABLE payroll_payslips
    ADD COLUMN salary_payout_id UUID REFERENCES tenant_payment_payouts(id) ON DELETE RESTRICT;

CREATE INDEX ix_payroll_payslips_salary_payout
    ON payroll_payslips (tenant_id, salary_payout_id)
    WHERE salary_payout_id IS NOT NULL;

CREATE FUNCTION assert_payroll_salary_payout_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.salary_payout_id IS NOT NULL AND NOT EXISTS (
        SELECT 1
        FROM tenant_payment_payouts payout
        WHERE payout.id = NEW.salary_payout_id
          AND payout.tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Payroll salary payouts must belong to the same tenant as their payslip.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER payroll_payslips_salary_payout_tenant
    BEFORE INSERT OR UPDATE OF tenant_id, salary_payout_id
    ON payroll_payslips
    FOR EACH ROW EXECUTE FUNCTION assert_payroll_salary_payout_tenant();

CREATE OR REPLACE FUNCTION prevent_issued_payslip_change()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'UPDATE'
       AND (to_jsonb(NEW) - 'salary_payout_id') IS NOT DISTINCT FROM
           (to_jsonb(OLD) - 'salary_payout_id') THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'Issued payroll payslips are immutable except for their salary payout link';
END;
$$ LANGUAGE plpgsql;
