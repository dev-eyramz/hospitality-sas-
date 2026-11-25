-- 092_hotel_reservation_room_type_and_overbooking.sql
-- Fixes PMS runtime 500s: EF model expects hotel_reservations.room_type_id and room_types.overbooking_limit_percent.

ALTER TABLE room_types
    ADD COLUMN IF NOT EXISTS overbooking_limit_percent integer NOT NULL DEFAULT 0;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'room_types_overbooking_limit_percent_check'
    ) THEN
        ALTER TABLE room_types
            ADD CONSTRAINT room_types_overbooking_limit_percent_check
            CHECK (overbooking_limit_percent >= 0 AND overbooking_limit_percent <= 100);
    END IF;
END $$;

ALTER TABLE hotel_reservations
    ADD COLUMN IF NOT EXISTS room_type_id uuid NULL;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'hotel_reservations_room_type_id_fkey'
    ) THEN
        ALTER TABLE hotel_reservations
            ADD CONSTRAINT hotel_reservations_room_type_id_fkey
            FOREIGN KEY (room_type_id) REFERENCES room_types(id) ON DELETE RESTRICT;
    END IF;
END $$;

CREATE INDEX IF NOT EXISTS hotel_reservations_room_type_idx
    ON hotel_reservations (tenant_id, venue_id, room_type_id, check_in, check_out)
    WHERE room_type_id IS NOT NULL;
