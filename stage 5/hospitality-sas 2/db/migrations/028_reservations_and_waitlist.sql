-- =====================================================================
-- 028_reservations_and_waitlist.sql
-- Was entirely unmodeled — a real backend gap for running a dining
-- room, independent of any UI.
--
-- DESIGN NOTE: a reservation does NOT hard-lock a specific dining
-- table until the party is actually seated. Real reservation systems
-- (OpenTable etc.) hold against overall expected capacity/turnover,
-- not a specific table reserved end-to-end for a fixed duration —
-- table assignment happens at seat time, reusing the existing
-- dining_tables.status mechanism (Available -> Occupied) the same way
-- dine-in orders already do. Modeling a hard time-range lock per table
-- would need the same exclusion-constraint pattern used elsewhere in
-- this codebase, but doesn't match how walk-in/turnover dynamics
-- actually work in a real dining room — a table's actual availability
-- depends on how long the CURRENT party stays, which isn't known in
-- advance.
-- =====================================================================

CREATE TABLE reservations (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    customer_name       TEXT NOT NULL,
    customer_phone      TEXT,
    party_size          INT NOT NULL CHECK (party_size > 0),
    reservation_time    TIMESTAMPTZ NOT NULL,
    -- TEXT + CHECK, not a native Postgres ENUM — see 010_shift_swap_requests.sql.
    status              TEXT NOT NULL DEFAULT 'Requested'
                            CHECK (status IN ('Requested', 'Confirmed', 'Seated', 'Completed', 'Cancelled', 'NoShow')),
    dining_table_id     UUID REFERENCES dining_tables(id),  -- set only at Seated, not before
    notes               TEXT,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    seated_at           TIMESTAMPTZ,
    completed_at        TIMESTAMPTZ,
    cancelled_at        TIMESTAMPTZ
);

CREATE INDEX idx_reservations_tenant_venue_time ON reservations (tenant_id, venue_id, reservation_time);
CREATE INDEX idx_reservations_tenant_venue_status ON reservations (tenant_id, venue_id, status);

CREATE TRIGGER trg_reservations_venue_tenant_check
    BEFORE INSERT OR UPDATE ON reservations
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

CREATE TRIGGER trg_reservations_dining_table_check
    BEFORE INSERT OR UPDATE ON reservations
    FOR EACH ROW EXECUTE FUNCTION assert_dining_table_same_tenant_venue();

ALTER TABLE reservations ENABLE ROW LEVEL SECURITY;
ALTER TABLE reservations FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON reservations FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON reservations FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON reservations FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON reservations FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_reservations
    AFTER INSERT OR UPDATE OR DELETE ON reservations
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

-- ---------------------------------------------------------------------
CREATE TABLE waitlist_entries (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id                UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    customer_name           TEXT NOT NULL,
    customer_phone         TEXT,
    party_size              INT NOT NULL CHECK (party_size > 0),
    quoted_wait_minutes     INT,
    status                  TEXT NOT NULL DEFAULT 'Waiting'
                                CHECK (status IN ('Waiting', 'Notified', 'Seated', 'Cancelled', 'Expired')),
    dining_table_id         UUID REFERENCES dining_tables(id),
    joined_at               TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    notified_at             TIMESTAMPTZ,
    seated_at               TIMESTAMPTZ
);

CREATE INDEX idx_waitlist_tenant_venue_status ON waitlist_entries (tenant_id, venue_id, status, joined_at);

CREATE TRIGGER trg_waitlist_venue_tenant_check
    BEFORE INSERT OR UPDATE ON waitlist_entries
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

CREATE TRIGGER trg_waitlist_dining_table_check
    BEFORE INSERT OR UPDATE ON waitlist_entries
    FOR EACH ROW EXECUTE FUNCTION assert_dining_table_same_tenant_venue();

ALTER TABLE waitlist_entries ENABLE ROW LEVEL SECURITY;
ALTER TABLE waitlist_entries FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON waitlist_entries FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON waitlist_entries FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON waitlist_entries FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON waitlist_entries FOR DELETE USING (tenant_id = current_tenant_id());
