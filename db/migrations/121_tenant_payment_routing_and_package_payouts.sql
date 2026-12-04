ALTER TABLE tenants
    ADD COLUMN payment_routing_mode TEXT NOT NULL DEFAULT 'tenant'
        CHECK (payment_routing_mode IN ('tenant', 'third_party'));

ALTER TABLE platform_subscription_plans
    ADD COLUMN payout_partner_code TEXT,
    ADD COLUMN payout_partner_name TEXT,
    ADD COLUMN payout_account_type TEXT
        CHECK (payout_account_type IS NULL OR payout_account_type IN ('bank', 'momo')),
    ADD COLUMN payout_account_name TEXT,
    ADD COLUMN payout_account_number_protected TEXT;

UPDATE tenant_subscriptions
SET auto_renew = FALSE,
    next_payment_attempt = NULL
WHERE auto_renew;
