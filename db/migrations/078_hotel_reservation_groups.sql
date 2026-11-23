CREATE TABLE hotel_reservation_groups (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL REFERENCES venues(id) ON DELETE RESTRICT,
    organizer_guest_id UUID REFERENCES hotel_guests(id) ON DELETE RESTRICT,
    code TEXT NOT NULL CHECK (length(code) BETWEEN 1 AND 40),
    name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 160),
    idempotency_key UUID NOT NULL,
    request_hash TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, id),
    UNIQUE (tenant_id, idempotency_key)
);

CREATE UNIQUE INDEX hotel_reservation_groups_code_ci_uq
    ON hotel_reservation_groups (tenant_id, venue_id, lower(code));

ALTER TABLE hotel_reservations
    ADD COLUMN reservation_group_id UUID REFERENCES hotel_reservation_groups(id) ON DELETE RESTRICT;

CREATE INDEX hotel_reservations_group_idx
    ON hotel_reservations (tenant_id, reservation_group_id)
    WHERE reservation_group_id IS NOT NULL;

CREATE FUNCTION assert_hotel_reservation_group_refs()
RETURNS TRIGGER AS $$
DECLARE
    ref_tenant UUID;
    ref_venue UUID;
    guest_merged_into UUID;
BEGIN
    IF TG_TABLE_NAME = 'hotel_reservation_groups' THEN
        SELECT tenant_id INTO ref_tenant FROM venues WHERE id = NEW.venue_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id THEN
            RAISE EXCEPTION 'Reservation group venue must belong to the same tenant.'
                USING ERRCODE = '23514';
        END IF;
        IF NEW.organizer_guest_id IS NOT NULL THEN
            SELECT tenant_id, merged_into_guest_id
              INTO ref_tenant, guest_merged_into
              FROM hotel_guests WHERE id = NEW.organizer_guest_id;
            IF ref_tenant IS DISTINCT FROM NEW.tenant_id OR guest_merged_into IS NOT NULL THEN
                RAISE EXCEPTION 'Reservation group organizer must be an active guest in the same tenant.'
                    USING ERRCODE = '23514';
            END IF;
        END IF;
    ELSIF TG_TABLE_NAME = 'hotel_reservations' AND NEW.reservation_group_id IS NOT NULL THEN
        SELECT tenant_id, venue_id INTO ref_tenant, ref_venue
          FROM hotel_reservation_groups WHERE id = NEW.reservation_group_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id OR ref_venue IS DISTINCT FROM NEW.venue_id THEN
            RAISE EXCEPTION 'Reservation group must belong to the same tenant and venue.'
                USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_reservation_groups_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_reservation_groups
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_reservation_group_refs();

CREATE TRIGGER hotel_reservations_group_refs
    BEFORE INSERT OR UPDATE OF tenant_id, venue_id, reservation_group_id ON hotel_reservations
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_reservation_group_refs();

ALTER TABLE hotel_reservation_groups ENABLE ROW LEVEL SECURITY;
ALTER TABLE hotel_reservation_groups FORCE ROW LEVEL SECURITY;
CREATE POLICY hotel_reservation_groups_select
    ON hotel_reservation_groups FOR SELECT
    USING (tenant_id = current_tenant_id());
CREATE POLICY hotel_reservation_groups_insert
    ON hotel_reservation_groups FOR INSERT
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY hotel_reservation_groups_update
    ON hotel_reservation_groups FOR UPDATE
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY hotel_reservation_groups_delete
    ON hotel_reservation_groups FOR DELETE
    USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_hotel_reservation_groups
    AFTER INSERT OR UPDATE OR DELETE ON hotel_reservation_groups
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

GRANT SELECT, INSERT, UPDATE, DELETE ON hotel_reservation_groups TO app_user;
