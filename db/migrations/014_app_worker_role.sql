-- =====================================================================
-- 014_app_worker_role.sql
-- Third DB role, distinct from app_user and app_migrator, used ONLY
-- by OutboxDispatcherService. See that class's doc comment for the
-- reasoning and the scope constraints this role must be kept inside.
-- =====================================================================

DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_worker') THEN
        EXECUTE format(
            'CREATE ROLE app_worker LOGIN PASSWORD %L BYPASSRLS',
            current_setting('app.app_worker_password', true)
        );
    END IF;
END $$;

DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO app_worker', current_database());
END $$;
GRANT USAGE ON SCHEMA public TO app_worker;
-- Intentionally narrower than app_migrator: SELECT/UPDATE only, and
-- only needed on outbox_events. No DELETE, no other tables, no DDL.
GRANT SELECT, UPDATE ON outbox_events TO app_worker;

-- Sanity check to run after applying:
--   SELECT rolname, rolbypassrls FROM pg_roles WHERE rolname = 'app_worker';  -- must be true
--   SELECT table_name, privilege_type FROM information_schema.role_table_grants
--     WHERE grantee = 'app_worker';  -- must show ONLY outbox_events
