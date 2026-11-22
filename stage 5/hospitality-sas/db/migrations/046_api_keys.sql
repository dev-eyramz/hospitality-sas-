-- =====================================================================
-- 046_api_keys.sql
-- Closes the audit's "API keys for 3rd-party" gap — a way for a
-- tenant to let an external system (their own script, a partner
-- integration) call this API without a real UserAccount and password.
-- See ApiKeyAuthenticationHandler for how a key authenticates a
-- request.
-- =====================================================================

CREATE TABLE api_keys (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name            TEXT NOT NULL,      -- tenant's own label ("Zapier integration", "Nightly export script") — purely descriptive, never used for auth
    key_hash        TEXT NOT NULL,      -- SHA-256 of the raw key — never stored raw, same posture as refresh_tokens.token_hash
    -- Reuses the SAME role vocabulary as user_accounts.role
    -- (Owner/Manager/Staff) rather than inventing a separate
    -- permission model — an API key authenticates AS that role, and
    -- every existing [Authorize(Roles = "...")] check on every
    -- controller in this codebase applies to it identically, with no
    -- separate scopes system to keep in sync.
    role            TEXT NOT NULL CHECK (role IN ('Owner', 'Manager', 'Staff')),
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    expires_at      TIMESTAMPTZ,        -- nullable — a key with no expiry is valid until explicitly revoked
    last_used_at    TIMESTAMPTZ,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_api_keys_hash ON api_keys (key_hash);
CREATE INDEX idx_api_keys_tenant ON api_keys (tenant_id);

-- NOT RLS-scoped — same reasoning as tenant_payment_gateway_configs
-- and tenant_feature_flags: ApiKeyAuthenticationHandler must look up
-- a key by its hash BEFORE any tenant is known (that's the whole
-- point — the key's own row is what tells the request which tenant
-- it belongs to), so a request-scoped app_user connection with
-- current_tenant_id() already set can't be the thing doing this
-- lookup. ApiKeysController (tenant-facing CRUD) filters by tenant_id
-- explicitly in every query instead, the same application-layer
-- discipline those other two tables already rely on.

-- Deliberately NO trg_audit_* trigger — write_audit_log() dumps the
-- whole row via to_jsonb(NEW), which would put key_hash in
-- audit_logs.new_data. A hash isn't the same exposure as a plaintext
-- secret, but there's no reason to take the risk when this table
-- isn't audited anywhere else in this codebase either.
