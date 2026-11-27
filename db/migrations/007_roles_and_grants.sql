-- =====================================================================
-- 007_roles_and_grants.sql
-- Two distinct roles, deliberately separated so a compromised or buggy
-- app connection can NEVER bypass RLS.
-- =====================================================================

-- Runtime application role — used by the API's Npgsql connections.
-- Ordinary privileges only. No BYPASSRLS, no superuser, no DDL rights
-- beyond DML on the tables it needs.
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_user') THEN
        EXECUTE format(
            'CREATE ROLE app_user LOGIN PASSWORD %L',
            current_setting('app.app_user_password', true)
        );
    END IF;
END $$;

DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO app_user', current_database());
END $$;
GRANT USAGE ON SCHEMA public TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO app_user;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO app_user;
ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app_user;

-- Migration role — used ONLY by CI/CD or manual migration runs. Has
-- BYPASSRLS so schema changes and backfills aren't blocked by tenant
-- policies, and DDL rights. This role's credentials must never be
-- embedded in the running API's connection string.
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_migrator') THEN
        EXECUTE format(
            'CREATE ROLE app_migrator LOGIN PASSWORD %L BYPASSRLS',
            current_setting('app.app_migrator_password', true)
        );
    END IF;
END $$;

DO $$
BEGIN
    EXECUTE format('GRANT ALL PRIVILEGES ON DATABASE %I TO app_migrator', current_database());
END $$;
GRANT ALL PRIVILEGES ON SCHEMA public TO app_migrator;
GRANT ALL PRIVILEGES ON ALL TABLES IN SCHEMA public TO app_migrator;

-- Sanity check you can run after applying all migrations:
--   SELECT rolname, rolbypassrls FROM pg_roles WHERE rolname IN ('app_user','app_migrator');
-- app_user.rolbypassrls MUST be false.
