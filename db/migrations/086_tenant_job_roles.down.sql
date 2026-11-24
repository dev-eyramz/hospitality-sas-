DROP TRIGGER IF EXISTS trg_audit_user_account_job_roles ON user_account_job_roles;
DROP TABLE IF EXISTS user_account_job_roles;
ALTER TABLE user_accounts DROP CONSTRAINT IF EXISTS user_accounts_tenant_id_id_key;
