ALTER TABLE platform_billing_config
    ADD COLUMN IF NOT EXISTS payout_api_username TEXT,
    ADD COLUMN IF NOT EXISTS payout_api_password TEXT,
    ADD COLUMN IF NOT EXISTS payout_x_auth TEXT,
    ADD COLUMN IF NOT EXISTS payout_partner_code TEXT,
    ADD COLUMN IF NOT EXISTS payout_account_type TEXT,
    ADD COLUMN IF NOT EXISTS payout_account_name TEXT,
    ADD COLUMN IF NOT EXISTS payout_account_number_protected TEXT,
    ADD COLUMN IF NOT EXISTS settlement_mode TEXT NOT NULL DEFAULT 'accumulate'
        CHECK (settlement_mode IN ('immediate', 'accumulate'));

ALTER TABLE tenant_payment_accounts
    ADD COLUMN IF NOT EXISTS settlement_mode TEXT NOT NULL DEFAULT 'accumulate'
        CHECK (settlement_mode IN ('immediate', 'accumulate'));

ALTER TABLE tenant_payment_payouts
    ADD COLUMN IF NOT EXISTS venue_id UUID REFERENCES venues(id) ON DELETE SET NULL;

CREATE TABLE tenant_payment_settlements (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    payment_id UUID NOT NULL REFERENCES payments(id) ON DELETE CASCADE,
    amount NUMERIC(14,2) NOT NULL CHECK (amount > 0),
    currency TEXT NOT NULL,
    status TEXT NOT NULL CHECK (status IN (
        'transfer_started', 'transfer_failed', 'payout_pending',
        'payout_failed', 'completed'
    )),
    transfer_reference TEXT,
    payout_id UUID REFERENCES tenant_payment_payouts(id) ON DELETE SET NULL,
    failure_reason TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_tenant_payment_settlement_payment UNIQUE (tenant_id, payment_id)
);

ALTER TABLE tenant_payment_settlements ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_payment_settlements FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_payment_settlements
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_payment_settlements
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_payment_settlements
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE ON tenant_payment_settlements TO app_user;

CREATE TABLE platform_payment_payouts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    idempotency_key UUID NOT NULL UNIQUE,
    source_invoice_id UUID REFERENCES platform_subscription_invoices(id) ON DELETE SET NULL,
    source_tenant_id UUID REFERENCES tenants(id) ON DELETE SET NULL,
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
    initiated_by TEXT NOT NULL DEFAULT 'automatic',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ
);

CREATE INDEX idx_platform_payment_payouts_pending
    ON platform_payment_payouts (created_at) WHERE status = 'pending';
CREATE INDEX idx_platform_payment_payouts_source_invoice
    ON platform_payment_payouts (source_invoice_id);

CREATE TABLE platform_account_transfers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    source_invoice_id UUID UNIQUE REFERENCES platform_subscription_invoices(id) ON DELETE SET NULL,
    amount NUMERIC(14,2) NOT NULL CHECK (amount > 0),
    currency TEXT NOT NULL,
    provider_reference TEXT,
    status TEXT NOT NULL CHECK (status IN ('started', 'completed', 'failed')),
    failure_reason TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

GRANT SELECT, INSERT, UPDATE ON platform_payment_payouts, platform_account_transfers TO app_user;
