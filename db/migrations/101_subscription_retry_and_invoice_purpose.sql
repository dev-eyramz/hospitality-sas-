-- Let tenants keep failed/cancelled subscription history while enforcing
-- only one active or in-flight subscription at a time.
ALTER TABLE tenant_subscriptions
    DROP CONSTRAINT IF EXISTS uq_tenant_subscriptions_active;

CREATE UNIQUE INDEX IF NOT EXISTS uq_tenant_subscriptions_current
    ON tenant_subscriptions (tenant_id)
    WHERE status IN ('active', 'pending');

-- Distinguish initial charges from renewal charges for verified callbacks.
ALTER TABLE platform_subscription_invoices
    ADD COLUMN IF NOT EXISTS purpose TEXT NOT NULL DEFAULT 'initial';
