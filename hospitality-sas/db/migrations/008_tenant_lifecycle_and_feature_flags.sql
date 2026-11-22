-- =====================================================================
-- 008_tenant_lifecycle_and_feature_flags.sql
-- =====================================================================

ALTER TABLE tenants DROP CONSTRAINT tenants_status_check;
ALTER TABLE tenants ADD CONSTRAINT tenants_status_check
    CHECK (status IN ('active', 'suspended', 'offboarded', 'maintenance'));

-- ---------------------------------------------------------------------
-- Tenant feature flags — controls which optional domain modules a
-- tenant's plan/tier has access to (e.g. Sommelier Management, Hookah
-- Tracking, AV Tech Scheduling). Checked at the application layer
-- (not RLS) since this gates feature availability, not row visibility.
-- ---------------------------------------------------------------------
CREATE TABLE tenant_feature_flags (
    tenant_id   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    feature_key TEXT NOT NULL,
    enabled     BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at  TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (tenant_id, feature_key)
);

-- Not RLS-scoped for the same reason `tenants` isn't: this table is
-- read by the tenant-resolution/feature layer using the migrator or a
-- dedicated read role, never queried directly by request-scoped
-- app_user connections without going through the feature-flag service.

-- Seed a sane default so a newly created tenant isn't feature-locked
-- out of core modules; venue-type-specific defaults are applied by the
-- application at tenant onboarding, not hardcoded here.
