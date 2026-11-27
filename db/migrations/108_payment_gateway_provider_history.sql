ALTER TABLE tenant_payment_beneficiaries
    ADD COLUMN provider TEXT NOT NULL DEFAULT 'eganow'
        CHECK (provider IN ('eganow', 'hubtel', 'paystack'));

ALTER TABLE tenant_payment_payouts
    ADD COLUMN provider TEXT NOT NULL DEFAULT 'eganow'
        CHECK (provider IN ('eganow', 'hubtel', 'paystack')),
    ADD COLUMN provider_reference TEXT;

UPDATE tenant_payment_payouts
SET provider_reference = eganow_reference_no
WHERE provider_reference IS NULL;

ALTER TABLE platform_payment_payouts
    ADD COLUMN provider TEXT NOT NULL DEFAULT 'eganow'
        CHECK (provider IN ('eganow', 'hubtel', 'paystack')),
    ADD COLUMN provider_reference TEXT;

UPDATE platform_payment_payouts
SET provider_reference = eganow_reference_no
WHERE provider_reference IS NULL;

ALTER TABLE platform_subscription_invoices
    ADD COLUMN provider TEXT NOT NULL DEFAULT 'eganow'
        CHECK (provider IN ('eganow', 'hubtel', 'paystack'));
