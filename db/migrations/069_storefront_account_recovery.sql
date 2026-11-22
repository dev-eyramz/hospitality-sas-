-- 069_storefront_account_recovery.sql
-- Password reset + email verification for storefront customer accounts.
-- Storefront-owned tables only; no root-project table is modified.

ALTER TABLE customer_accounts ADD COLUMN IF NOT EXISTS email_verified_at TIMESTAMPTZ;

-- Accounts that already completed first-login (temp password changed)
-- demonstrably received mail at their address.
UPDATE customer_accounts SET email_verified_at = updated_at
 WHERE email_verified_at IS NULL AND status = 'Approved' AND must_change_password = false;

CREATE TABLE IF NOT EXISTS customer_auth_tokens (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    customer_account_id UUID NOT NULL REFERENCES customer_accounts(id) ON DELETE CASCADE,
    purpose TEXT NOT NULL CHECK (purpose IN ('PasswordReset', 'EmailVerify')),
    token_hash TEXT NOT NULL UNIQUE,
    expires_at TIMESTAMPTZ NOT NULL,
    used_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS idx_customer_auth_tokens_account ON customer_auth_tokens (tenant_id, customer_account_id, purpose);

CREATE OR REPLACE FUNCTION assert_customer_auth_token_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM customer_accounts WHERE id = NEW.customer_account_id AND tenant_id = NEW.tenant_id) THEN
        RAISE EXCEPTION 'customer_account_id % does not belong to tenant %', NEW.customer_account_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_customer_auth_tokens_same_tenant
    BEFORE INSERT OR UPDATE ON customer_auth_tokens
    FOR EACH ROW EXECUTE FUNCTION assert_customer_auth_token_same_tenant();

ALTER TABLE customer_auth_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_auth_tokens FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customer_auth_tokens FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customer_auth_tokens FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON customer_auth_tokens FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customer_auth_tokens FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON customer_auth_tokens TO app_user;
