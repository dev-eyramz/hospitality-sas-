ALTER TABLE kitchen_stations
    DROP COLUMN IF EXISTS late_threshold_minutes,
    DROP COLUMN IF EXISTS warning_threshold_minutes;

ALTER TABLE venues
    DROP COLUMN IF EXISTS kitchen_late_threshold_minutes,
    DROP COLUMN IF EXISTS kitchen_warning_threshold_minutes,
    DROP COLUMN IF EXISTS reservation_availability_interval_minutes,
    DROP COLUMN IF EXISTS reservation_duration_minutes;

ALTER TABLE tenant_payroll_settings
    DROP COLUMN IF EXISTS minimum_rest_hours;
