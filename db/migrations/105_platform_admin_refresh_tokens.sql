-- Rotating, opaque refresh tokens for platform-admin browser sessions.
-- Raw tokens are returned only once; the database stores SHA-256 hashes.
-- Access tokens remain short-lived JWTs. A refresh-token chain has a fixed
-- eight-hour expiry from login and does not slide when it is rotated.
CREATE TABLE platform_admin_refresh_tokens (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    platform_admin_id     UUID NOT NULL REFERENCES platform_admins(id) ON DELETE CASCADE,
    token_hash            TEXT NOT NULL UNIQUE,
    expires_at            TIMESTAMPTZ NOT NULL,
    revoked_at            TIMESTAMPTZ,
    replaced_by_token_id  UUID REFERENCES platform_admin_refresh_tokens(id) ON DELETE SET NULL,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_platform_admin_refresh_tokens_admin
    ON platform_admin_refresh_tokens (platform_admin_id)
    WHERE revoked_at IS NULL;

GRANT SELECT, INSERT, UPDATE, DELETE ON platform_admin_refresh_tokens TO app_user;
