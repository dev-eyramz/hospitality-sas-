-- =====================================================================
-- 011_time_clock_entries.sql
-- =====================================================================

ALTER TABLE venues ADD COLUMN latitude NUMERIC(9,6);
ALTER TABLE venues ADD COLUMN longitude NUMERIC(9,6);

CREATE TABLE time_clock_entries (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    staff_member_id         UUID NOT NULL REFERENCES staff_members(id),
    venue_id                UUID NOT NULL REFERENCES venues(id),
    shift_assignment_id     UUID REFERENCES shift_assignments(id),
    clock_in_time           TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    clock_out_time          TIMESTAMPTZ,
    clock_in_lat            NUMERIC(9,6) NOT NULL,
    clock_in_long           NUMERIC(9,6) NOT NULL,
    is_geofence_verified    BOOLEAN NOT NULL DEFAULT FALSE,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (clock_out_time IS NULL OR clock_out_time > clock_in_time)
);

CREATE INDEX idx_time_clock_tenant_staff ON time_clock_entries (tenant_id, staff_member_id, clock_in_time DESC);

CREATE TRIGGER trg_time_clock_venue_tenant_check
    BEFORE INSERT OR UPDATE ON time_clock_entries
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE time_clock_entries ENABLE ROW LEVEL SECURITY;
ALTER TABLE time_clock_entries FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON time_clock_entries
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON time_clock_entries
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON time_clock_entries
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON time_clock_entries
    FOR DELETE USING (tenant_id = current_tenant_id());

-- ---------------------------------------------------------------------
-- SCOPE NOTE (this is the honest version of what geofencing does and
-- doesn't protect against):
--
-- Haversine distance-to-venue is a USEFUL SIGNAL, not a fraud-proof
-- control. is_geofence_verified only tells you the coordinates the
-- client reported were near the venue — it says nothing about whether
-- those coordinates were real. GPS mocking, rooted/jailbroken devices
-- reporting fake locations, and VPN-based IP spoofing (irrelevant to
-- GPS anyway) are NOT addressed by this table or by any backend-only
-- logic. Detecting them requires signals the backend cannot originate
-- itself: mock-location flags, device attestation (Play Integrity API
-- / Apple DeviceCheck), jailbreak/root detection — all of which live
-- in a native mobile SDK, not in this API. Add a `device_attestation`
-- JSONB column here to RECEIVE that signal once the mobile client
-- sends it; this backend cannot manufacture it.
-- ---------------------------------------------------------------------
ALTER TABLE time_clock_entries ADD COLUMN device_attestation JSONB;
