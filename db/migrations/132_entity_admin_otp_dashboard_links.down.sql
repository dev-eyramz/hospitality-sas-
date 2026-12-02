DROP POLICY IF EXISTS tenant_entity_admin_otp_challenges ON entity_admin_otp_challenges;
ALTER TABLE IF EXISTS entity_admin_otp_challenges DISABLE ROW LEVEL SECURITY;
DROP TABLE IF EXISTS entity_admin_otp_challenges;

DROP POLICY IF EXISTS tenant_entity_admin_access_links ON entity_admin_access_links;
ALTER TABLE IF EXISTS entity_admin_access_links DISABLE ROW LEVEL SECURITY;
DROP TABLE IF EXISTS entity_admin_access_links;

DROP INDEX IF EXISTS idx_contract_entities_tenant_entity;
