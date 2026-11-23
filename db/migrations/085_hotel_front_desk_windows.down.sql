ALTER TABLE venues DROP CONSTRAINT IF EXISTS venues_hotel_check_times_valid;
ALTER TABLE venues
    DROP COLUMN IF EXISTS hotel_late_check_out_minutes,
    DROP COLUMN IF EXISTS hotel_early_check_in_minutes,
    DROP COLUMN IF EXISTS hotel_check_out_time,
    DROP COLUMN IF EXISTS hotel_check_in_time;
