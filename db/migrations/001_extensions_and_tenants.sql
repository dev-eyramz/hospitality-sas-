-- =====================================================================
-- 001_extensions_and_tenants.sql
-- Extensions, tenant-resolution helper function, and the tenants table.
-- Run as a superuser / migration role (app_migrator), never as app_user.
-- =====================================================================

CREATE EXTENSION IF NOT EXISTS pgcrypto;   -- gen_random_uuid()

-- ---------------------------------------------------------------------
-- Session helper: reads the tenant id set by the app for this
-- transaction (via SET LOCAL). Returns NULL if unset, rather than
-- throwing, so RLS policies fail closed (no rows) instead of erroring.
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION current_tenant_id()
RETURNS UUID AS $$
BEGIN
    RETURN NULLIF(current_setting('app.current_tenant_id', TRUE), '')::UUID;
EXCEPTION
    WHEN OTHERS THEN
        RETURN NULL;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER STABLE;

-- ---------------------------------------------------------------------
-- Tenants (the row that subdomain resolution looks up)
-- ---------------------------------------------------------------------
CREATE TABLE tenants (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name        TEXT NOT NULL,
    subdomain   TEXT UNIQUE NOT NULL,
    venue_type_default TEXT CHECK (venue_type_default IN ('Restaurant','Bar','Spot','Lounge')),
    status      TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','suspended','migrating_to_silo')),
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_tenants_subdomain ON tenants (subdomain) WHERE status = 'active';

-- NOTE: tenants itself is NOT RLS-scoped (there's no "parent tenant" to
-- filter by) — access to this table must be restricted at the
-- application layer (only the tenant-resolution middleware and admin
-- tooling should query it), not via RLS.
