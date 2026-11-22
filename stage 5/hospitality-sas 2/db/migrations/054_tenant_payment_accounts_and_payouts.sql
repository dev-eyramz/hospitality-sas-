-- 054_tenant_payment_accounts_and_payouts.sql
-- Eganow uses two separate accounts per tenant:
--   1. Collection Account — where incoming payments (Card + MOMO) land.
--      Credits happen here.
--   2. Payout Account — where outgoing payments (MOMO + Bank) are
--      debited from. Refunds, payouts, and disbursements happen here.
--
-- Before a payout/refund can succeed, funds must be internally
-- transferred from the Collection Account to the Payout Account
-- (an Eganow "internal transfer" between the tenant's own accounts).
--
-- This migration creates:
--   - A tenant_payment_accounts table tracking both account balances
--     and the link to the payout gateway config.
--   - A payout-specific config on tenant_payment_gateway_configs so
--     the tenant can configure separate credentials for the payout
--     account (different x-Auth / service label).
--   - A transfer log for audit trail of internal transfers.

-- =========================================================================
-- 1. Add payout config fields to tenant_payment_gateway_configs
-- =========================================================================
-- The existing config holds collection account credentials. We add
-- optional payout-specific fields. When these are NULL, the gateway
-- falls back to the main credentials (same account for both).
ALTER TABLE tenant_payment_gateway_configs ADD COLUMN IF NOT EXISTS payout_api_username TEXT;
ALTER TABLE tenant_payment_gateway_configs ADD COLUMN IF NOT EXISTS payout_api_password TEXT;
ALTER TABLE tenant_payment_gateway_configs ADD COLUMN IF NOT EXISTS payout_x_auth TEXT;

-- =========================================================================
-- 2. Tenant payment accounts
-- =========================================================================
-- Tracks the tenant's collection and payout account balances as
-- last-synced from the provider. Updated on every balance check and
-- after every internal transfer.
CREATE TABLE IF NOT EXISTS tenant_payment_accounts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    provider TEXT NOT NULL DEFAULT 'eganow',
    -- Collection account (credits: Card + MOMO incoming payments)
    collection_account_id TEXT,
    collection_balance NUMERIC(14,2) NOT NULL DEFAULT 0,
    collection_currency TEXT NOT NULL DEFAULT 'GHS',
    -- Payout account (debits: MOMO + Bank outgoing payments/refunds)
    payout_account_id TEXT,
    payout_balance NUMERIC(14,2) NOT NULL DEFAULT 0,
    payout_currency TEXT NOT NULL DEFAULT 'GHS',
    -- Link to the gateway config that has payout credentials
    payout_gateway_config_id UUID REFERENCES tenant_payment_gateway_configs(id),
    -- Sync tracking
    last_synced_at TIMESTAMPTZ,
    -- Metadata
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    -- One account record per tenant per provider
    CONSTRAINT uq_tenant_payment_accounts_tenant_provider UNIQUE (tenant_id, provider)
);

CREATE INDEX IF NOT EXISTS idx_tenant_payment_accounts_tenant
    ON tenant_payment_accounts (tenant_id);

-- =========================================================================
-- 3. Internal transfer log
-- =========================================================================
-- Audit trail for every internal transfer from collection → payout.
CREATE TABLE IF NOT EXISTS tenant_account_transfers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    amount NUMERIC(14,2) NOT NULL,
    currency TEXT NOT NULL DEFAULT 'GHS',
    -- Transfer details
    from_account_type TEXT NOT NULL DEFAULT 'collection',
    to_account_type TEXT NOT NULL DEFAULT 'payout',
    provider_reference TEXT,
    status TEXT NOT NULL DEFAULT 'pending',  -- pending, completed, failed
    failure_reason TEXT,
    -- Who initiated: 'tenant' (self-service) or 'platform' (admin)
    initiated_by TEXT NOT NULL DEFAULT 'tenant',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_tenant_account_transfers_tenant
    ON tenant_account_transfers (tenant_id);
CREATE INDEX IF NOT EXISTS idx_tenant_account_transfers_status
    ON tenant_account_transfers (status);

-- =========================================================================
-- 4. Permissions
-- =========================================================================
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_payment_accounts TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_account_transfers TO app_user;
