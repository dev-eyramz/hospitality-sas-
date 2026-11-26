ALTER TABLE user_account_job_roles
    DROP CONSTRAINT IF EXISTS user_account_job_roles_job_role_check;

CREATE TABLE tenant_custom_job_roles (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    role_key text NOT NULL,
    name text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    created_by_user_id uuid NOT NULL,
    CONSTRAINT tenant_custom_job_roles_role_key_unique UNIQUE (tenant_id, role_key),
    CONSTRAINT tenant_custom_job_roles_name_unique UNIQUE (tenant_id, name),
    CONSTRAINT tenant_custom_job_roles_creator_fk
        FOREIGN KEY (tenant_id, created_by_user_id)
        REFERENCES user_accounts (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT tenant_custom_job_roles_key_format
        CHECK (role_key ~ '^custom:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'),
    CONSTRAINT tenant_custom_job_roles_name_nonempty CHECK (length(trim(name)) BETWEEN 1 AND 80)
);

ALTER TABLE tenant_custom_job_roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_custom_job_roles FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_custom_job_roles
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_custom_job_roles
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_custom_job_roles
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON tenant_custom_job_roles
    FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_custom_job_roles TO app_user;

CREATE TABLE tenant_job_role_permissions (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    role_key text NOT NULL,
    controller_name text NOT NULL,
    action_name text NOT NULL,
    http_method text NOT NULL CHECK (http_method IN ('GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS')),
    allowed boolean NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by_user_id uuid NOT NULL,
    CONSTRAINT tenant_job_role_permissions_unique
        UNIQUE (tenant_id, role_key, controller_name, action_name, http_method),
    CONSTRAINT tenant_job_role_permissions_builtin_or_custom
        CHECK (role_key IN (
            'Manager',
            'GeneralStaff', 'FrontDesk', 'Housekeeping', 'Finance', 'PayrollHr',
            'RestaurantOperations', 'KitchenManager', 'KitchenStaff',
            'InventoryPurchasing', 'Server', 'Host', 'Bartender', 'Cashier'
        ) OR role_key ~ '^custom:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'),
    CONSTRAINT tenant_job_role_permissions_updater_fk
        FOREIGN KEY (tenant_id, updated_by_user_id)
        REFERENCES user_accounts (tenant_id, id) ON DELETE RESTRICT
);

CREATE INDEX idx_tenant_job_role_permissions_role
    ON tenant_job_role_permissions (tenant_id, role_key);

ALTER TABLE tenant_job_role_permissions ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_job_role_permissions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_job_role_permissions
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_job_role_permissions
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_job_role_permissions
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON tenant_job_role_permissions
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_job_role_permissions TO app_user;

CREATE TRIGGER trg_audit_tenant_job_role_permissions
    AFTER INSERT OR UPDATE OR DELETE ON tenant_job_role_permissions
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE TRIGGER trg_audit_tenant_custom_job_roles
    AFTER INSERT OR UPDATE OR DELETE ON tenant_custom_job_roles
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
