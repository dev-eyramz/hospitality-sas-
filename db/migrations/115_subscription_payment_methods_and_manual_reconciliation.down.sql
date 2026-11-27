ALTER TABLE platform_subscription_invoices
    DROP COLUMN IF EXISTS manual_reconciliation_reference,
    DROP COLUMN IF EXISTS manual_reconciled_at,
    DROP COLUMN IF EXISTS manual_reconciled_by,
    DROP COLUMN IF EXISTS payment_network;

ALTER TABLE tenant_subscriptions
    DROP COLUMN IF EXISTS tenant_payment_return_url,
    DROP COLUMN IF EXISTS tenant_payment_email;
