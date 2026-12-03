-- Persist tenant, venue, and station timing thresholds used by
-- operational shift, reservation availability, and kitchen workflows.

ALTER TABLE tenant_payroll_settings
    ADD COLUMN minimum_rest_hours NUMERIC(4, 2) NOT NULL DEFAULT 11.0
        CHECK (minimum_rest_hours > 0 AND minimum_rest_hours <= 24);

ALTER TABLE venues
    ADD COLUMN reservation_duration_minutes INTEGER NOT NULL DEFAULT 120
        CHECK (reservation_duration_minutes BETWEEN 15 AND 1440),
    ADD COLUMN reservation_availability_interval_minutes INTEGER NOT NULL DEFAULT 30
        CHECK (reservation_availability_interval_minutes BETWEEN 5 AND 240),
    ADD COLUMN kitchen_warning_threshold_minutes INTEGER NOT NULL DEFAULT 10
        CHECK (kitchen_warning_threshold_minutes >= 0),
    ADD COLUMN kitchen_late_threshold_minutes INTEGER NOT NULL DEFAULT 15
        CHECK (kitchen_late_threshold_minutes > kitchen_warning_threshold_minutes
            AND kitchen_late_threshold_minutes <= 1440);

ALTER TABLE kitchen_stations
    ADD COLUMN warning_threshold_minutes INTEGER NOT NULL DEFAULT 10
        CHECK (warning_threshold_minutes >= 0),
    ADD COLUMN late_threshold_minutes INTEGER NOT NULL DEFAULT 15
        CHECK (late_threshold_minutes > warning_threshold_minutes AND late_threshold_minutes <= 1440);
