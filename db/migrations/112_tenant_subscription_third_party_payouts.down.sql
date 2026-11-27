ALTER TABLE platform_subscription_invoices
    DROP COLUMN IF EXISTS provider_reference,
    DROP COLUMN IF EXISTS gateway_config_id;

DROP INDEX IF EXISTS idx_tenant_subscriptions_due_auto_renewal;

ALTER TABLE tenant_subscriptions
    DROP COLUMN IF EXISTS auto_renew;
