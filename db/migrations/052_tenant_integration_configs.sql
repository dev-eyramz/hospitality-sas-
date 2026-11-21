-- =====================================================================
-- 052_tenant_integration_configs.sql
-- Per-tenant pluggable integration configuration (email, SMS, maps,
-- webhooks, etc.). Replaces the need for hardcoded per-integration
-- columns or platform-wide singletons in appsettings.json. Each
-- tenant can have multiple integration configs — e.g. SMTP email +
-- SendGrid backup, or Twilio SMS + a custom webhook notifier.
--
-- config_json is a flexible JSONB column holding provider-specific
-- key-value pairs (host, port, api_key, from_address, etc.) — the
-- schema varies by (integration_type, provider) and is validated at
-- the application layer, not the DB layer. This is the same shape
-- tenant_payment_gateway_configs uses for payment credentials, but
-- generalized to any third-party integration a tenant might need.
-- =====================================================================

CREATE TABLE tenant_integration_configs (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id         UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    integration_type  TEXT NOT NULL,   -- 'Email', 'Sms', 'Map', 'Webhook', etc.
    provider          TEXT NOT NULL,   -- 'SMTP', 'SendGrid', 'Twilio', 'GoogleMaps', etc.
    config_json       JSONB NOT NULL DEFAULT '{}',
    is_active         BOOLEAN NOT NULL DEFAULT TRUE,
    created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at        TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- One config per (tenant, integration_type, provider) — re-saving
-- the same triple updates the existing row; a different provider for
-- the same type adds a new row. A tenant CAN have rows for more than
-- one provider of the same type (e.g. SMTP + SendGrid for email).
CREATE UNIQUE INDEX idx_tenant_integration_configs_type_provider
    ON tenant_integration_configs (tenant_id, integration_type, provider);

CREATE INDEX idx_tenant_integration_configs_tenant_active
    ON tenant_integration_configs (tenant_id) WHERE is_active;

-- NOT RLS-scoped — same reasoning as tenant_payment_gateway_configs
-- in 033: written exclusively by the platform-admin back office
-- (PlatformAdminOnly-gated) and read by integration factories using
-- the migrator/app-service connection, never queried directly off a
-- request-scoped app_user connection.
--
-- SECURITY NOTE: config_json may contain secrets (API keys,
-- passwords, tokens). Same gap as tenant_payment_gateway_configs —
-- encrypting at rest via pgcrypto is a future improvement, not closed
-- here.
--
-- Deliberately NO trg_audit_* trigger here — same reason as
-- tenant_payment_gateway_configs: write_audit_log() would dump
-- config_json (potentially containing secrets) into audit_logs.
-- Application-layer audit via PlatformAdminAuditLogger instead.
