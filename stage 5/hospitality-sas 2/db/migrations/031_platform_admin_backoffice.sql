-- =====================================================================
-- 031_platform_admin_backoffice.sql
-- Adds the platform-owner (cross-tenant) admin layer: a login identity
-- that is NOT a tenant user, plus the tenant plan/quota fields that
-- layer manages. Run as app_migrator, same as every other migration
-- here.
-- =====================================================================

-- ---------------------------------------------------------------------
-- Platform admins — the people who run this SaaS, not a tenant's
-- staff. Deliberately its own table, not a role on user_accounts:
-- user_accounts.tenant_id is NOT NULL (every tenant user belongs to
-- exactly one tenant — see 022_user_accounts.sql), so there is no
-- value that would make a "platform" user_accounts row mean anything
-- under RLS. This table lives outside RLS entirely, same as `tenants`
-- itself (see 001_extensions_and_tenants.sql's closing note) — access
-- must be restricted at the application layer (the platform-admin
-- controllers, gated by the PlatformAdminOnly claim, are the only
-- thing that should ever query it), not by a tenant_id filter that
-- doesn't apply here.
-- ---------------------------------------------------------------------
CREATE TABLE platform_admins (
    id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    email          TEXT UNIQUE NOT NULL,
    password_hash  TEXT NOT NULL,
    is_active      BOOLEAN NOT NULL DEFAULT TRUE,
    last_login_at  TIMESTAMPTZ,
    created_at     TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- ---------------------------------------------------------------------
-- Tenant plan / quota fields — what the platform admin sets when
-- onboarding or upgrading a tenant, and what /tenants/{id}/usage
-- compares actual counts against. Nullable quota columns mean
-- "unlimited," not "zero" — a freshly onboarded tenant isn't
-- accidentally capped at nothing.
-- ---------------------------------------------------------------------
ALTER TABLE tenants ADD COLUMN plan_tier TEXT NOT NULL DEFAULT 'starter';
ALTER TABLE tenants ADD COLUMN billing_email TEXT;
ALTER TABLE tenants ADD COLUMN max_venues INT;
ALTER TABLE tenants ADD COLUMN max_staff INT;

-- Same "not RLS-scoped, application-layer restricted" note as
-- tenant_feature_flags in 008_tenant_lifecycle_and_feature_flags.sql
-- applies to reads/writes of these new columns via the platform-admin
-- controllers.
