ALTER TABLE venues
    ADD COLUMN IF NOT EXISTS hotel_check_in_time time without time zone NOT NULL DEFAULT '15:00:00',
    ADD COLUMN IF NOT EXISTS hotel_check_out_time time without time zone NOT NULL DEFAULT '11:00:00',
    ADD COLUMN IF NOT EXISTS hotel_early_check_in_minutes integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS hotel_late_check_out_minutes integer NOT NULL DEFAULT 0;

ALTER TABLE venues
    ADD CONSTRAINT venues_hotel_check_times_valid
    CHECK (hotel_early_check_in_minutes >= 0 AND hotel_early_check_in_minutes <= 1440
       AND hotel_late_check_out_minutes >= 0 AND hotel_late_check_out_minutes <= 1440);
