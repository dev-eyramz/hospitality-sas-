DROP INDEX IF EXISTS hotel_reservations_room_type_idx;
ALTER TABLE hotel_reservations DROP CONSTRAINT IF EXISTS hotel_reservations_room_type_id_fkey;
ALTER TABLE hotel_reservations DROP COLUMN IF EXISTS room_type_id;
ALTER TABLE room_types DROP CONSTRAINT IF EXISTS room_types_overbooking_limit_percent_check;
ALTER TABLE room_types DROP COLUMN IF EXISTS overbooking_limit_percent;
