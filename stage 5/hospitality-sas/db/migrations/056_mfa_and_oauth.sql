-- =====================================================================
-- 055_mfa_and_oauth.sql
-- MFA/2FA (TOTP + backup codes, pluggable per-tenant policy) and
-- OAuth/SSO (Google, Apple — pluggable per-tenant client credentials
-- via the SAME tenant_integration_configs pattern 052 established for
-- Email/Sms/Map/Webhook providers) support.
--
-- PLUGGABLE CONFIG: OAuth client credentials (Google/Apple client id,
-- secret, Apple key material) live in tenant_integration_configs with
-- integration_type = 'OAuth', provider = 'Google' | 'Apple' — same
-- table, same shape, same platform-default-fallback semantics as
-- every other integration. MFA's per-tenant POLICY (is MFA required,
-- for which roles, which methods are allowed) lives in
-- tenant_integration_configs with integration_type = 'Mfa' — the
-- per-USER MFA credential (TOTP secret, backup codes) is its own
-- table below since it's user-scoped, not tenant-scoped config.
-- =====================================================================

-- One row per user per enrolled MFA method. A user could in principle
-- enroll more than one method (TOTP app + SMS fallback) — supported
-- by the schema even though the UI in this phase only surfaces TOTP.
CREATE TABLE user_mfa_credentials (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id             UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    method              TEXT NOT NULL,   -- 'Totp', 'Sms', 'Email'
    -- Base32 TOTP secret (Totp) or destination address (Sms: phone,
    -- Email: address) — encrypted-at-rest is a documented future
    -- improvement, same posture as tenant_payment_gateway_configs and
    -- tenant_integration_configs secrets (see those migrations' notes).
    secret_or_target    TEXT NOT NULL,
    is_verified         BOOLEAN NOT NULL DEFAULT FALSE,
    verified_at         TIMESTAMPTZ,
    last_used_at        TIMESTAMPTZ,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (user_id, method)
);

CREATE INDEX idx_user_mfa_credentials_user ON user_mfa_credentials (user_id) WHERE is_verified;
CREATE INDEX idx_user_mfa_credentials_tenant ON user_mfa_credentials (tenant_id);

-- One-time-use backup/recovery codes, generated in a batch of 10 the
-- moment a user's first MFA method becomes verified (and regenerable
-- afterward, invalidating the previous batch — see MfaService). Only
-- the SHA-256 hash is stored; the raw code is shown to the user
-- exactly once at generation time, same pattern as refresh_tokens.
CREATE TABLE user_mfa_backup_codes (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id     UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    code_hash   TEXT NOT NULL,
    used_at     TIMESTAMPTZ,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_user_mfa_backup_codes_user ON user_mfa_backup_codes (user_id) WHERE used_at IS NULL;

-- A short-lived "you passed password, now prove MFA" ticket. Issued by
-- LoginAsync in place of real tokens the moment it sees the user has a
-- verified MFA credential; consumed exactly once by
-- VerifyMfaChallengeAsync, which is the only place that actually
-- issues the access/refresh token pair for an MFA-enrolled user.
-- Deliberately opaque and short-TTL (5 minutes) — this is bearer-token
-- shaped but MUST NOT be usable for anything except completing this
-- one login attempt (no tenant data access, no other endpoint accepts
-- it), which is why it is its own table/token type rather than a scoped
-- down JWT.
CREATE TABLE mfa_login_challenges (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id         UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    challenge_hash  TEXT NOT NULL,
    device_info     TEXT,
    created_ip      TEXT,
    attempt_count   INT NOT NULL DEFAULT 0,
    expires_at      TIMESTAMPTZ NOT NULL,
    consumed_at     TIMESTAMPTZ,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_mfa_login_challenges_hash ON mfa_login_challenges (challenge_hash);

-- Links a user_account to an external OAuth identity (Google/Apple
-- subject id). A user can link multiple providers to the same
-- account. provider_user_id is the provider's stable "sub" claim —
-- NEVER the email (emails can change/be reused on the provider side).
CREATE TABLE oauth_accounts (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id             UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    provider            TEXT NOT NULL,   -- 'Google' | 'Apple'
    provider_user_id    TEXT NOT NULL,   -- the provider's `sub` claim
    email                TEXT,
    linked_at           TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    last_login_at       TIMESTAMPTZ,
    UNIQUE (tenant_id, provider, provider_user_id)
);

CREATE INDEX idx_oauth_accounts_user ON oauth_accounts (user_id);

-- Anti-CSRF `state` (and PKCE `code_verifier`) storage for the
-- authorization-code flow. A row is created when the frontend asks
-- for an authorize URL and consumed (deleted, single use) on the
-- matching callback — this is what lets the callback confirm the
-- code came from a request THIS API actually initiated, and recover
-- which tenant/subdomain/redirect the flow started from (the OAuth
-- callback redirect is unauthenticated and carries no other context).
CREATE TABLE oauth_login_states (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    provider        TEXT NOT NULL,
    state           TEXT NOT NULL,
    code_verifier   TEXT NOT NULL,
    redirect_uri    TEXT NOT NULL,
    -- 'Login' (create/find account + issue tokens) vs 'Link' (attach
    -- to an already-authenticated user_id below).
    purpose         TEXT NOT NULL DEFAULT 'Login',
    user_id         UUID REFERENCES user_accounts(id) ON DELETE CASCADE,
    expires_at      TIMESTAMPTZ NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_oauth_login_states_state ON oauth_login_states (state);

-- Housekeeping: nothing here needs to survive past a few minutes/hours
-- of being unconsumed. No cron is wired up in this phase; an unused
-- row is harmless (just dead weight) since every lookup already
-- filters on expires_at/used_at, same posture as password_reset_tokens.

COMMENT ON TABLE user_mfa_credentials IS 'Per-user enrolled MFA methods (TOTP app, SMS, Email). Pluggable: tenant_integration_configs (integration_type=Mfa) controls policy, not credentials.';
COMMENT ON TABLE oauth_accounts IS 'Links a user_account to an external Google/Apple identity. Pluggable client credentials live in tenant_integration_configs (integration_type=OAuth).';
