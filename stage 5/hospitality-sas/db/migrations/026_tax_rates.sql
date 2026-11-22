-- =====================================================================
-- 026_tax_rates.sql
-- Replaces OrderService's hardcoded 8% FlatTaxRate — which was wrong
-- for every venue except one that happened to actually be in an 8%
-- jurisdiction — with merchant-configured rates.
--
-- SCOPE, STATED PLAINLY: this is NOT a jurisdiction-aware tax engine.
-- It does not know what any state/county/city actually charges, does
-- not do address-based "rooftop accuracy" calculation, and has no
-- concept of nexus. The venue configures its own real rate(s), the
-- same way Square/Toast and most SMB POS systems work absent a paid
-- Avalara/TaxJar integration. This is a real, honest improvement over
-- a hardcoded constant — venues get a CORRECT number once they enter
-- their real rate — but it is still the venue's responsibility to
-- enter the right rate, not this system's job to know it. A future
-- Avalara/TaxJar integration would slot in as an alternative
-- TaxRateResolver-style component, not require a schema rewrite.
-- =====================================================================

CREATE TABLE tax_rates (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    -- NULL category = this venue's default/fallback rate, applied to
    -- any menu item whose category has no specific override. A venue
    -- needs at minimum a NULL-category row to have a working default;
    -- category-specific rows (e.g. 'Alcohol') override it for items
    -- in that category — common in US jurisdictions where alcohol,
    -- prepared food, and retail goods are taxed differently.
    category            TEXT,
    rate_percentage     NUMERIC(6,5) NOT NULL CHECK (rate_percentage >= 0 AND rate_percentage <= 1),
    is_active           BOOLEAN NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    -- One rate per (venue, category) — including one default per venue,
    -- since category IS NULL participates in uniqueness normally in
    -- Postgres (NULLs are NOT considered equal to each other by
    -- UNIQUE constraints by default... which would actually allow
    -- MULTIPLE NULL-category rows per venue. Guarded explicitly below
    -- instead of relying on the ambiguous NULL-uniqueness behavior.
    UNIQUE (venue_id, category)
);

-- Explicit guard for the default-rate case, since UNIQUE(venue_id,
-- category) alone would NOT stop two different NULL-category rows for
-- the same venue (Postgres treats NULLs as distinct for UNIQUE
-- purposes) — a partial unique index on category IS NULL closes that
-- gap precisely.
CREATE UNIQUE INDEX idx_tax_rates_venue_default ON tax_rates (venue_id) WHERE category IS NULL;

CREATE INDEX idx_tax_rates_tenant_venue ON tax_rates (tenant_id, venue_id, is_active);

CREATE TRIGGER trg_tax_rates_venue_tenant_check
    BEFORE INSERT OR UPDATE ON tax_rates
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE tax_rates ENABLE ROW LEVEL SECURITY;
ALTER TABLE tax_rates FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tax_rates FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tax_rates FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tax_rates FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON tax_rates FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_tax_rates
    AFTER INSERT OR UPDATE OR DELETE ON tax_rates
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
