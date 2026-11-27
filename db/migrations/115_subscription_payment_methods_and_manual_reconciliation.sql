ALTER TABLE tenant_subscriptions
    ADD COLUMN tenant_payment_email TEXT,
    ADD COLUMN tenant_payment_return_url TEXT;

ALTER TABLE platform_subscription_invoices
    ADD COLUMN payment_network TEXT,
    ADD COLUMN manual_reconciled_by TEXT,
    ADD COLUMN manual_reconciled_at TIMESTAMPTZ,
    ADD COLUMN manual_reconciliation_reference TEXT;

UPDATE tenant_subscriptions
SET auto_renew = FALSE,
    next_payment_attempt = NULL
WHERE auto_renew
  AND tenant_payment_method IS DISTINCT FROM 'eganow';
