-- =====================================================================
-- 047_email_verification.sql
-- Closes the audit's "Email verification" gap
-- (POST /auth/verify-email, POST /auth/resend-verification). Same
-- single-use, hashed-token shape as password_reset_tokens
-- (042_refresh_tokens_and_password_reset.sql) — see that migration's
-- doc comment for the reasoning, which applies identically here.
-- =====================================================================

ALTER TABLE user_accounts ADD COLUMN is_email_verified BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE user_accounts ADD COLUMN email_verified_at TIMESTAMPTZ;

-- DELIBERATE PRODUCT DECISION, not an oversight: verification is NOT
-- required to log in or use the API — is_email_verified is exposed
-- (GET /auth/me) for a frontend to optionally gate specific features
-- on (e.g. "verify your email before inviting teammates"), but
-- AuthService.LoginAsync does not check it. Making every unverified
-- account unable to log in at all is a much bigger, more disruptive
-- policy change than "add a verification flow" — that decision
-- belongs with whoever owns the product, not baked in silently here.

CREATE TABLE email_verification_tokens (
    id           UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id    UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id      UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    token_hash   TEXT NOT NULL,
    expires_at   TIMESTAMPTZ NOT NULL,
    used_at      TIMESTAMPTZ,
    created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_email_verification_tokens_hash ON email_verification_tokens (token_hash);

ALTER TABLE email_verification_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE email_verification_tokens FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON email_verification_tokens
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON email_verification_tokens
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON email_verification_tokens
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE ON email_verification_tokens TO app_user;
-- No DELETE — same "a used/expired row is harmless history, not
-- cleanup debt worth a grant" reasoning as password_reset_tokens.
