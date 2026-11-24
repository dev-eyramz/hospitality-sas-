ALTER TABLE user_accounts
    ADD CONSTRAINT user_accounts_tenant_id_id_key UNIQUE (tenant_id, id);

CREATE TABLE user_account_job_roles (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_account_id UUID NOT NULL,
    job_role        TEXT NOT NULL CHECK (job_role IN (
        'GeneralStaff',
        'FrontDesk',
        'Housekeeping',
        'Finance',
        'PayrollHr',
        'RestaurantOperations',
        'KitchenManager',
        'KitchenStaff',
        'InventoryPurchasing',
        'Server',
        'Host',
        'Bartender',
        'Cashier'
    )),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT user_account_job_roles_user_tenant_fk
        FOREIGN KEY (tenant_id, user_account_id)
        REFERENCES user_accounts (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT user_account_job_roles_unique
        UNIQUE (tenant_id, user_account_id, job_role)
);

CREATE INDEX idx_user_account_job_roles_user
    ON user_account_job_roles (tenant_id, user_account_id);

ALTER TABLE user_account_job_roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE user_account_job_roles FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON user_account_job_roles
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON user_account_job_roles
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON user_account_job_roles
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON user_account_job_roles
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON user_account_job_roles TO app_user;

CREATE TRIGGER trg_audit_user_account_job_roles
    AFTER INSERT OR UPDATE OR DELETE ON user_account_job_roles
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

INSERT INTO user_account_job_roles (tenant_id, user_account_id, job_role)
SELECT tenant_id, id, 'GeneralStaff'
FROM user_accounts
WHERE role = 'Staff';
