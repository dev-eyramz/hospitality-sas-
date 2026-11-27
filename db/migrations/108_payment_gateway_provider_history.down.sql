ALTER TABLE platform_subscription_invoices
    DROP COLUMN provider;

ALTER TABLE platform_payment_payouts
    DROP COLUMN provider_reference,
    DROP COLUMN provider;

ALTER TABLE tenant_payment_payouts
    DROP COLUMN provider_reference,
    DROP COLUMN provider;

ALTER TABLE tenant_payment_beneficiaries
    DROP COLUMN provider;
