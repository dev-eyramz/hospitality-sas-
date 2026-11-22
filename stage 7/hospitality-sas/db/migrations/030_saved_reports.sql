-- =====================================================================
-- 030_saved_reports.sql
-- User-defined saved report configurations — lets managers bookmark
-- frequently-run report queries with pre-set parameters (venue, date
-- range, filters) for quick access without re-entering them each time.
-- =====================================================================

CREATE TABLE saved_reports (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name                TEXT NOT NULL,
    report_type         TEXT NOT NULL
                            CHECK (report_type IN ('SalesSummary', 'SalesByItem', 'LaborCost', 'LowStock', 'Custom')),
    venue_id            UUID REFERENCES venues(id) ON DELETE SET NULL,
    configuration       TEXT,   -- JSON blob: filters, date ranges, etc.
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_saved_reports_tenant ON saved_reports (tenant_id);
CREATE INDEX idx_saved_reports_tenant_venue ON saved_reports (tenant_id, venue_id);

-- Variant of assert_venue_same_tenant() that allows NULL venue_id —
-- used by tables where the venue reference is optional (e.g. a report
-- that applies to all venues in a tenant, not a specific one).
CREATE OR REPLACE FUNCTION assert_venue_same_tenant_nullable()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.venue_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM venues
        WHERE id = NEW.venue_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'venue_id % does not belong to tenant %', NEW.venue_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_saved_reports_venue_tenant_check
    BEFORE INSERT OR UPDATE ON saved_reports
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant_nullable();

ALTER TABLE saved_reports ENABLE ROW LEVEL SECURITY;
ALTER TABLE saved_reports FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON saved_reports FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON saved_reports FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON saved_reports FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON saved_reports FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_saved_reports
    AFTER INSERT OR UPDATE OR DELETE ON saved_reports
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
