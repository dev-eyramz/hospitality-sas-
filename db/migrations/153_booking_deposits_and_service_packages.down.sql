DROP TRIGGER IF EXISTS trg_booking_payment_attempts_venue_tenant_check ON booking_payment_attempts;
DROP TRIGGER IF EXISTS trg_booking_payment_attempts_booking_tenant_check ON booking_payment_attempts;
DROP TRIGGER IF EXISTS trg_reservation_service_package_items_tenant_check ON reservation_service_package_items;
DROP TRIGGER IF EXISTS trg_reservation_service_packages_venue_tenant_check ON reservation_service_packages;
DROP TRIGGER IF EXISTS trg_reservations_service_package_tenant_check ON reservations;
DROP TABLE IF EXISTS booking_payment_attempts;
DROP TABLE IF EXISTS reservation_service_package_items;
ALTER TABLE reservations DROP CONSTRAINT IF EXISTS fk_reservations_service_package;
DROP TABLE IF EXISTS reservation_service_packages;
DROP FUNCTION IF EXISTS assert_reservation_package_item_tenant();
DROP FUNCTION IF EXISTS assert_reservation_package_tenant();
DROP FUNCTION IF EXISTS assert_booking_payment_attempt_tenant();
DROP TABLE IF EXISTS tenant_booking_payment_settings;

ALTER TABLE reservations
    DROP CONSTRAINT IF EXISTS reservations_status_check,
    ADD CONSTRAINT reservations_status_check
        CHECK (status IN ('Requested', 'Confirmed', 'Seated', 'Completed', 'Cancelled', 'NoShow')),
    DROP COLUMN IF EXISTS service_package_id,
    DROP COLUMN IF EXISTS service_package_snapshot_json,
    DROP COLUMN IF EXISTS service_total,
    DROP COLUMN IF EXISTS deposit_required_amount,
    DROP COLUMN IF EXISTS deposit_collected_amount,
    DROP COLUMN IF EXISTS no_show_fee_amount,
    DROP COLUMN IF EXISTS payment_hold_expires_at;

ALTER TABLE hotel_reservations
    DROP COLUMN IF EXISTS payment_hold_expires_at,
    DROP CONSTRAINT IF EXISTS hotel_reservations_status_check,
    ADD CONSTRAINT hotel_reservations_status_check
        CHECK (status IN ('Reserved', 'CheckedIn', 'CheckedOut', 'Cancelled', 'NoShow'));
