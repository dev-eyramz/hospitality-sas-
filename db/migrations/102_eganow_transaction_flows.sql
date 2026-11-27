ALTER TABLE tenant_payment_gateway_configs
    ADD COLUMN IF NOT EXISTS api_base_url TEXT;

ALTER TABLE platform_billing_config
    ADD COLUMN IF NOT EXISTS api_base_url TEXT;

ALTER TABLE tenant_payment_accounts
    ADD COLUMN IF NOT EXISTS payout_partner_code TEXT,
    ADD COLUMN IF NOT EXISTS payout_account_type TEXT,
    ADD COLUMN IF NOT EXISTS payout_account_name TEXT,
    ADD COLUMN IF NOT EXISTS payout_account_number_protected TEXT;

CREATE TABLE tenant_payment_payouts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    idempotency_key UUID NOT NULL,
    transaction_id TEXT NOT NULL UNIQUE,
    eganow_reference_no TEXT,
    paypartner_code TEXT NOT NULL,
    account_type TEXT NOT NULL CHECK (account_type IN ('bank', 'momo')),
    account_name TEXT NOT NULL,
    account_number_masked TEXT NOT NULL,
    amount NUMERIC(14,2) NOT NULL CHECK (amount > 0),
    currency TEXT NOT NULL,
    narration TEXT,
    status TEXT NOT NULL CHECK (status IN ('pending', 'successful', 'failed', 'expired', 'cancelled')),
    failure_reason TEXT,
    initiated_by TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    CONSTRAINT uq_tenant_payment_payouts_idempotency UNIQUE (tenant_id, idempotency_key)
);

CREATE INDEX idx_tenant_payment_payouts_pending
    ON tenant_payment_payouts (created_at) WHERE status = 'pending';

ALTER TABLE tenant_payment_payouts ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_payment_payouts FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_payment_payouts
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_payment_payouts
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_payment_payouts
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE ON tenant_payment_payouts TO app_user;

CREATE TRIGGER trg_audit_tenant_payment_payouts
    AFTER INSERT OR UPDATE OR DELETE ON tenant_payment_payouts
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
