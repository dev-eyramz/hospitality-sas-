-- Explicit, purpose-specific marketing consent for CRM contacts and
-- storefront accounts. Existing contacts remain opted out.
ALTER TABLE customers
    ADD COLUMN email_marketing_opt_in BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN email_marketing_consent_at TIMESTAMPTZ,
    ADD COLUMN email_marketing_consent_source TEXT,
    ADD COLUMN sms_marketing_opt_in BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN sms_marketing_consent_at TIMESTAMPTZ,
    ADD COLUMN sms_marketing_consent_source TEXT;

ALTER TABLE customer_accounts
    ADD COLUMN email_marketing_opt_in BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN email_marketing_consent_at TIMESTAMPTZ,
    ADD COLUMN email_marketing_consent_source TEXT,
    ADD COLUMN sms_marketing_opt_in BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN sms_marketing_consent_at TIMESTAMPTZ,
    ADD COLUMN sms_marketing_consent_source TEXT;

GRANT SELECT (id, tenant_id, email, phone, email_marketing_opt_in, sms_marketing_opt_in)
    ON customers TO app_worker;
GRANT SELECT (id, tenant_id, email, phone, status, is_active, email_marketing_opt_in, sms_marketing_opt_in)
    ON customer_accounts TO app_worker;
