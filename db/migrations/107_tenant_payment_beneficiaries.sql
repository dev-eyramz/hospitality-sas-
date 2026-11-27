CREATE TABLE tenant_payment_beneficiaries (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    category TEXT NOT NULL DEFAULT 'other',
    label TEXT NOT NULL,
    paypartner_code TEXT NOT NULL,
    account_type TEXT NOT NULL CHECK (account_type IN ('bank', 'momo')),
    account_name TEXT NOT NULL,
    account_number_protected TEXT NOT NULL,
    account_number_masked TEXT NOT NULL,
    currency TEXT NOT NULL DEFAULT 'GHS',
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_tenant_payment_beneficiaries_tenant_id UNIQUE (tenant_id, id)
);

CREATE INDEX idx_tenant_payment_beneficiaries_tenant_active
    ON tenant_payment_beneficiaries (tenant_id, is_active, label);

ALTER TABLE tenant_payment_beneficiaries ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_payment_beneficiaries FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_payment_beneficiaries
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_payment_beneficiaries
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_payment_beneficiaries
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON tenant_payment_beneficiaries
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_payment_beneficiaries TO app_user;

ALTER TABLE tenant_payment_payouts
    ADD COLUMN beneficiary_id UUID,
    ADD CONSTRAINT fk_tenant_payment_payouts_beneficiary
        FOREIGN KEY (tenant_id, beneficiary_id)
        REFERENCES tenant_payment_beneficiaries (tenant_id, id)
        ON DELETE RESTRICT;

CREATE INDEX idx_tenant_payment_payouts_beneficiary
    ON tenant_payment_payouts (tenant_id, beneficiary_id);

CREATE TRIGGER trg_audit_tenant_payment_beneficiaries
    AFTER INSERT OR UPDATE OR DELETE ON tenant_payment_beneficiaries
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
