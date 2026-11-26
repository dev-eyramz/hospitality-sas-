DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM user_account_job_roles WHERE job_role LIKE 'custom:%') THEN
        RAISE EXCEPTION 'Cannot remove tenant custom roles while they are assigned to users.';
    END IF;
END $$;

DROP TABLE IF EXISTS tenant_job_role_permissions;
DROP TABLE IF EXISTS tenant_custom_job_roles;
