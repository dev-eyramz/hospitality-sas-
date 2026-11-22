-- =====================================================================
-- 032_platform_admin_audit_and_admin_management.sql
-- Closes two gaps in the platform-owner back office from
-- 031_platform_admin_backoffice.sql:
--   1. Platform-admin actions (suspending a tenant, changing quotas,
--      flipping a feature flag) currently leave no audit trail at
--      all — they don't run through any of the tenant-scoped tables
--      the write_audit_log() trigger is attached to, and even if they
--      did, actor_user_id would be ambiguous between a tenant user
--      and a platform admin sharing the same column.
--   2. There is no way to create a second platform admin — bootstrap
--      only ever creates the first one.
-- =====================================================================

-- ---------------------------------------------------------------------
-- Disambiguates audit_logs.actor_user_id, which can now hold either a
-- user_accounts.id (tenant user) or a platform_admins.id — no FK
-- constraint ties it to either table (see 009_audit_logs.sql — that
-- was already true before this migration, not a new looseness), so
-- there was nothing stopping the two id spaces from colliding in
-- meaning even though they can never collide in value (both are
-- random UUIDs). This column makes the meaning explicit instead of
-- inferred from which table_name happens to appear alongside it.
-- Existing rows default to 'tenant_user', which is correct for all of
-- them — platform admins didn't exist before this round.
-- ---------------------------------------------------------------------
ALTER TABLE audit_logs ADD COLUMN actor_type TEXT NOT NULL DEFAULT 'tenant_user'
    CHECK (actor_type IN ('tenant_user', 'platform_admin'));

-- write_audit_log()'s trigger path (tenant-scoped tables) always means
-- actor_type = 'tenant_user' — the DEFAULT above already covers that,
-- so the trigger function itself doesn't need to change. Platform-admin
-- actions instead write directly into audit_logs from the application
-- layer (PlatformAdminAuditLogger), setting actor_type = 'platform_admin'
-- explicitly on each insert, because those actions touch tables
-- (tenants, platform_admins, tenant_feature_flags) that are
-- deliberately NOT RLS-scoped and have no per-tenant trigger to hang
-- this off — see those tables' "application-layer restricted" notes
-- in 001_extensions_and_tenants.sql and 008_tenant_lifecycle_and_feature_flags.sql.
