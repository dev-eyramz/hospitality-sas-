-- 062_storefront_registration_files.sql
-- Private storage for KYC/KYB documents uploaded during storefront
-- registration.
--
-- Why not the platform's file_uploads/LocalFileStorage: that path needs a
-- logged-in user (registrants are anonymous, pending approval) and writes
-- under wwwroot, i.e. every file gets a public, unauthenticated URL. ID
-- scans must never be reachable that way. Here the bytes live in the
-- database behind RLS and are only handed out through an authenticated
-- staff endpoint. Volume is tiny (a few small files per registrant).

CREATE TABLE IF NOT EXISTS customer_registration_files (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    customer_account_id UUID NOT NULL REFERENCES customer_accounts(id) ON DELETE CASCADE,
    document_type TEXT NOT NULL,
    file_name TEXT NOT NULL,
    -- Derived server-side from the file's magic bytes, never from the client.
    content_type TEXT NOT NULL CHECK (content_type IN ('image/jpeg','image/png','image/webp','application/pdf')),
    size_bytes INTEGER NOT NULL CHECK (size_bytes > 0 AND size_bytes <= 5242880),
    sha256 TEXT NOT NULL,
    content BYTEA NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS idx_customer_registration_files_account ON customer_registration_files (tenant_id, customer_account_id);

CREATE OR REPLACE FUNCTION assert_registration_file_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM customer_accounts WHERE id = NEW.customer_account_id AND tenant_id = NEW.tenant_id) THEN
        RAISE EXCEPTION 'customer_account_id % does not belong to tenant %', NEW.customer_account_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_customer_registration_files_same_tenant
    BEFORE INSERT OR UPDATE ON customer_registration_files
    FOR EACH ROW EXECUTE FUNCTION assert_registration_file_same_tenant();

ALTER TABLE customer_registration_files ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_registration_files FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customer_registration_files FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customer_registration_files FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON customer_registration_files FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customer_registration_files FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON customer_registration_files TO app_user;
