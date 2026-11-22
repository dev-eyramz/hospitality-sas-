-- =====================================================================
-- 033_tenant_payment_gateway_configs.sql
-- Pluggable per-tenant payment gateway configuration. Lets the
-- platform admin wire a tenant to Eganow, Hubtel, or Paystack (in
-- addition to the platform-wide Stripe/Fake gateway already selected
-- in Program.cs) by capturing the credentials each of those providers
-- issues per merchant account: API username, API password (used to
-- obtain a bearer token), x-Auth, and the webhook/callback URL the
-- tenant registers with the provider. See IPaymentGatewayFactory for
-- how this row is resolved into a live IPaymentGateway at request
-- time.
-- =====================================================================

CREATE TABLE tenant_payment_gateway_configs (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    provider        TEXT NOT NULL CHECK (provider IN ('Eganow', 'Hubtel', 'Paystack')),
    -- Eganow issues a SEPARATE credential set per "service" on the
    -- merchant dashboard (per the supplied docs: a single merchant
    -- account had three — CEDI 3DS, USD 2DS, USD 3DS — and "the
    -- credentials generated belong to the specific service selected
    -- and cannot be used for transactions on another service"). One
    -- row per (tenant, provider) can't represent that, so
    -- service_label disambiguates multiple credential sets for the
    -- same tenant+provider (e.g. 'USD 3DS'). Providers with a single
    -- account-wide credential (Hubtel, Paystack) just leave it at the
    -- default '' and get exactly one row, same as before this column
    -- existed.
    service_label   TEXT NOT NULL DEFAULT '',
    -- Nullable: Paystack's secret-key auth model doesn't use a
    -- username/password pair the way Eganow's does — see each
    -- gateway's constructor for which fields it actually requires.
    api_username    TEXT,
    api_password    TEXT,
    x_auth          TEXT,
    webhook_url     TEXT,
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- One config per (tenant, provider, service_label) — re-saving a
-- tenant's Eganow credentials for the SAME service updates the
-- existing row rather than creating a second, ambiguous one; saving a
-- DIFFERENT service_label for the same provider adds a new row, which
-- is exactly the multi-service-credential shape Eganow's docs
-- describe. A tenant CAN have rows for more than one provider (e.g.
-- mid-migration from Paystack to Eganow), and can have rows for more
-- than one service under the same provider; exactly one row should be
-- is_active per (tenant, provider) at a time — that's still an
-- application-layer rule (PlatformAdminPaymentGatewayService), not a
-- DB constraint, for the same "needs to be violatable transiently
-- during activation" reason as before.
--
-- KNOWN REMAINING GAP: PaymentGatewayFactory.GetGatewayAsync resolves
-- "the tenant's gateway" to whichever active row it finds for a
-- provider — it has no concept of "which service this specific order
-- needs" (GHS vs USD, 2DS vs 3DS). Fine for a tenant using exactly one
-- Eganow service (mark that one row active), not yet fine for a
-- tenant that legitimately needs to route different orders to
-- different Eganow services — that would need the order/payment flow
-- itself to carry a currency/service selection, which is out of scope
-- here and not implemented.
CREATE UNIQUE INDEX idx_tenant_payment_gateway_configs_tenant_provider_service
    ON tenant_payment_gateway_configs (tenant_id, provider, service_label);

CREATE INDEX idx_tenant_payment_gateway_configs_tenant_active
    ON tenant_payment_gateway_configs (tenant_id) WHERE is_active;

-- NOT RLS-scoped — same reasoning as tenant_feature_flags in
-- 008_tenant_lifecycle_and_feature_flags.sql and tenants itself in
-- 001_extensions_and_tenants.sql: this is written exclusively by the
-- platform-admin back office (PlatformAdminOnly-gated) and read by
-- IPaymentGatewayFactory using the migrator/app-service connection,
-- never queried directly off a request-scoped app_user connection.
-- Restricting access is the application layer's job here, not RLS's.
--
-- SECURITY NOTE this migration does NOT solve: api_password and
-- x_auth are stored as plain TEXT. That matches how Stripe:SecretKey
-- and Twilio:AuthToken are handled today (plain appsettings/env-var
-- config), but those are one platform-wide secret an operator
-- controls; these are per-tenant secrets a platform admin enters on
-- another business's behalf, which is a meaningfully bigger blast
-- radius if the database is ever read outside the app. Encrypting
-- these at rest (e.g. via pgcrypto's pgp_sym_encrypt keyed from a
-- KMS-held secret, decrypted only inside PaymentGatewayFactory) is a
-- real gap this round doesn't close.
--
-- Deliberately NO trg_audit_* trigger here (unlike payments,
-- tenant_feature_flags-adjacent tables, etc.) — write_audit_log()
-- dumps the whole row via to_jsonb(NEW), which would put
-- api_password/x_auth in plaintext into audit_logs.new_data. Audit
-- coverage instead goes through PlatformAdminAuditLogger at the
-- application layer (same as tenant_feature_flags), which can log
-- "provider X was configured/activated for tenant Y" without ever
-- writing the secret values anywhere.
