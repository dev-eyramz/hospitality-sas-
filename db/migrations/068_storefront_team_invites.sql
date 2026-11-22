-- 068_storefront_team_invites.sql
--
-- Lets an approved Team's admin invite additional members (staff of an
-- institution, relatives/friends of a group) to join the SAME
-- ContractEntity without each filing their own KYB — the team was
-- already KYB-approved at registration.
--
-- MERGE NOTE: deliberately a NEW table instead of extending the root
-- project's entity_access_links (055). Those links gate anonymous meal
-- ORDERING and carry order-specific settings (target_shift,
-- allowed_meal_types) plus a max_uses/current_uses counter; reusing the
-- table would have mixed two unrelated usage-count meanings. This file
-- only ALTERs customer_accounts (058, storefront-owned) and creates
-- team_member_invites; nothing from the root schema is modified.

ALTER TABLE customer_accounts
    ADD COLUMN IF NOT EXISTS team_role TEXT NOT NULL DEFAULT 'Admin'
        CONSTRAINT chk_customer_accounts_team_role CHECK (team_role IN ('Admin', 'Member'));

COMMENT ON COLUMN customer_accounts.team_role IS
    'Only meaningful when entity_type = Team. Admin = the registrant whose KYB was approved (can invite members); Member = joined via team_member_invites. Ignored for Individual rows.';

CREATE TABLE IF NOT EXISTS team_member_invites (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id UUID NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    created_by_account_id UUID NOT NULL REFERENCES customer_accounts(id) ON DELETE CASCADE,
    -- SHA-256 hex of the raw token. The raw token is shown to the
    -- admin exactly once (inside the invite URL) and never stored.
    token_hash TEXT NOT NULL UNIQUE,
    -- Optional: restrict the invite to one email address.
    invited_email TEXT,
    label TEXT,
    expires_at TIMESTAMPTZ NOT NULL,
    max_uses INTEGER CHECK (max_uses IS NULL OR max_uses > 0),
    current_uses INTEGER NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT chk_team_member_invites_uses CHECK (max_uses IS NULL OR current_uses <= max_uses),
    CONSTRAINT chk_team_member_invites_email_lowercase CHECK (invited_email IS NULL OR invited_email = lower(invited_email))
);

CREATE INDEX IF NOT EXISTS idx_team_member_invites_entity ON team_member_invites (tenant_id, contract_entity_id);

CREATE OR REPLACE FUNCTION assert_team_invite_refs_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM contract_entities WHERE id = NEW.contract_entity_id AND tenant_id = NEW.tenant_id) THEN
        RAISE EXCEPTION 'contract_entity_id % does not belong to tenant %', NEW.contract_entity_id, NEW.tenant_id;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM customer_accounts WHERE id = NEW.created_by_account_id AND tenant_id = NEW.tenant_id) THEN
        RAISE EXCEPTION 'created_by_account_id % does not belong to tenant %', NEW.created_by_account_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_team_member_invites_refs_same_tenant
    BEFORE INSERT OR UPDATE ON team_member_invites
    FOR EACH ROW EXECUTE FUNCTION assert_team_invite_refs_same_tenant();

ALTER TABLE team_member_invites ENABLE ROW LEVEL SECURITY;
ALTER TABLE team_member_invites FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON team_member_invites FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON team_member_invites FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON team_member_invites FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON team_member_invites FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON team_member_invites TO app_user;
