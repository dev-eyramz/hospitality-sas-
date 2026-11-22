-- =====================================================================
-- 042_refresh_tokens_and_password_reset.sql
-- Closes the biggest real security gap flagged in the audit: access
-- tokens have no refresh path (users get fully logged out on every
-- expiry) and there's no way to revoke a token before it naturally
-- expires, nor any self-service password reset or change-password
-- flow. See AuthService.cs's doc comment (pre-existing, written
-- before this migration) for why these were deliberately deferred —
-- this closes that gap.
-- =====================================================================

-- Refresh tokens are never stored raw — only a SHA-256 hash of the
-- token the client holds, same reasoning as password_hash: if this
-- table is ever read outside the app (a DB dump, a compromised
-- read replica), a stolen row is useless without the original token.
-- Standard rotation-on-use design: a refresh both issues a new access
-- token AND a new refresh token, revoking the one that was just used
-- (replaced_by_token_id points at its replacement). If a REVOKED
-- token is ever presented again, that's a signal of token theft (the
-- legitimate holder already rotated past it) — AuthService treats
-- that as cause to revoke the entire chain, not just deny the one
-- request.
CREATE TABLE refresh_tokens (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id             UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id               UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    token_hash            TEXT NOT NULL,
    device_info           TEXT,   -- User-Agent string at issue time — shown back in GET /auth/sessions so a user can tell "iPhone Safari" from "unknown device" when deciding what to revoke
    created_ip            TEXT,
    expires_at            TIMESTAMPTZ NOT NULL,
    revoked_at            TIMESTAMPTZ,
    replaced_by_token_id  UUID REFERENCES refresh_tokens(id) ON DELETE SET NULL,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_refresh_tokens_hash ON refresh_tokens (token_hash);
CREATE INDEX idx_refresh_tokens_user ON refresh_tokens (tenant_id, user_id) WHERE revoked_at IS NULL;

ALTER TABLE refresh_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE refresh_tokens FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON refresh_tokens
    FOR SELECT USING (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_insert ON refresh_tokens
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_update ON refresh_tokens
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_delete ON refresh_tokens
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON refresh_tokens TO app_user;

-- Deliberately NOT the generic write_audit_log() trigger — a token
-- hash landing in audit_logs.new_data would be low-risk (it's already
-- a one-way hash) but pointless noise on every login; nothing reads
-- an audit trail of routine token issuance.

-- Password reset tokens: same never-store-raw, single-use design.
-- Unlike refresh tokens there's no rotation chain — a reset token is
-- consumed exactly once (used_at set) or it expires; ResetPasswordAsync
-- rejects an already-used or expired token outright rather than
-- reissuing anything.
CREATE TABLE password_reset_tokens (
    id           UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id    UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id      UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    token_hash   TEXT NOT NULL,
    expires_at   TIMESTAMPTZ NOT NULL,
    used_at      TIMESTAMPTZ,
    created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_password_reset_tokens_hash ON password_reset_tokens (token_hash);

ALTER TABLE password_reset_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE password_reset_tokens FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON password_reset_tokens
    FOR SELECT USING (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_insert ON password_reset_tokens
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_update ON password_reset_tokens
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE ON password_reset_tokens TO app_user;
-- No DELETE grant, deliberately — same append-mostly posture as
-- audit_logs. A used or expired row is harmless to keep (it can never
-- be redeemed again) and its presence is useful forensic history if
-- a reset flow is ever suspected of abuse; ForgotPasswordAsync just
-- stops honoring old rows rather than cleaning them up.
