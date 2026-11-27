DROP TRIGGER IF EXISTS trg_audit_tenant_payment_beneficiaries ON tenant_payment_beneficiaries;
ALTER TABLE tenant_payment_payouts
    DROP CONSTRAINT IF EXISTS fk_tenant_payment_payouts_beneficiary,
    DROP COLUMN IF EXISTS beneficiary_id;
DROP TABLE IF EXISTS tenant_payment_beneficiaries;
