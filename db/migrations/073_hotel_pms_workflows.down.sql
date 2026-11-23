DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM hotel_guests
        WHERE idempotency_key IS NOT NULL OR request_hash IS NOT NULL
    ) OR EXISTS (
        SELECT 1 FROM room_types
        WHERE idempotency_key IS NOT NULL OR request_hash IS NOT NULL
    ) OR EXISTS (
        SELECT 1 FROM rooms
        WHERE idempotency_key IS NOT NULL OR request_hash IS NOT NULL
    ) OR EXISTS (
        SELECT 1 FROM hotel_reservations
        WHERE idempotency_key IS NOT NULL OR request_hash IS NOT NULL
           OR checked_in_at IS NOT NULL OR checked_out_at IS NOT NULL
           OR cancelled_at IS NOT NULL OR no_show_at IS NOT NULL
    ) OR EXISTS (
        SELECT 1 FROM housekeeping_tasks
        WHERE source_reservation_id IS NOT NULL
           OR started_at IS NOT NULL
           OR idempotency_key IS NOT NULL
           OR request_hash IS NOT NULL
    ) THEN
        RAISE EXCEPTION
            'Cannot roll back Hotel PMS workflows: idempotency or operational history would be lost.';
    END IF;
END $$;

DROP TRIGGER IF EXISTS trg_audit_hotel_guests ON hotel_guests;
DROP TRIGGER IF EXISTS trg_audit_room_types ON room_types;
DROP TRIGGER IF EXISTS trg_audit_rooms ON rooms;
DROP TRIGGER IF EXISTS trg_audit_hotel_reservations ON hotel_reservations;
DROP TRIGGER IF EXISTS trg_audit_housekeeping_tasks ON housekeeping_tasks;
DROP TRIGGER IF EXISTS room_types_tenant_refs ON room_types;
DROP TRIGGER IF EXISTS rooms_tenant_refs ON rooms;
DROP TRIGGER IF EXISTS hotel_reservations_tenant_refs ON hotel_reservations;
DROP TRIGGER IF EXISTS housekeeping_tasks_tenant_refs ON housekeeping_tasks;

DROP FUNCTION IF EXISTS write_hotel_guest_audit_log();
DROP FUNCTION IF EXISTS assert_hotel_tenant_refs();

DROP INDEX IF EXISTS housekeeping_tasks_tenant_idempotency_uq;
DROP INDEX IF EXISTS housekeeping_tasks_tenant_venue_status_idx;
DROP INDEX IF EXISTS housekeeping_tasks_source_reservation_uq;
DROP INDEX IF EXISTS housekeeping_tasks_one_active_per_room_uq;
ALTER TABLE housekeeping_tasks
    DROP CONSTRAINT IF EXISTS housekeeping_tasks_idempotency_pair_check,
    DROP COLUMN source_reservation_id,
    DROP COLUMN started_at,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash;

DROP INDEX IF EXISTS guest_folios_reservation_uq;

DROP INDEX IF EXISTS hotel_reservations_tenant_venue_dates_idx;
DROP INDEX IF EXISTS hotel_reservations_tenant_idempotency_uq;
ALTER TABLE hotel_reservations
    DROP CONSTRAINT IF EXISTS hotel_reservations_idempotency_pair_check,
    DROP CONSTRAINT IF EXISTS hotel_reservations_party_size_check,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash,
    DROP COLUMN checked_in_at,
    DROP COLUMN checked_out_at,
    DROP COLUMN cancelled_at,
    DROP COLUMN no_show_at,
    DROP COLUMN updated_at;

DROP INDEX IF EXISTS rooms_tenant_idempotency_uq;
DROP INDEX IF EXISTS rooms_tenant_venue_room_number_ci_uq;
ALTER TABLE rooms
    DROP CONSTRAINT IF EXISTS rooms_idempotency_pair_check,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash;

DROP INDEX IF EXISTS room_types_tenant_venue_name_uq;
DROP INDEX IF EXISTS room_types_tenant_idempotency_uq;
ALTER TABLE room_types
    DROP CONSTRAINT IF EXISTS room_types_idempotency_pair_check,
    DROP CONSTRAINT IF EXISTS room_types_base_rate_nonnegative,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash;

DROP INDEX IF EXISTS hotel_guests_tenant_idempotency_uq;
ALTER TABLE hotel_guests
    DROP CONSTRAINT IF EXISTS hotel_guests_idempotency_pair_check,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash,
    DROP COLUMN updated_at;
