DROP TRIGGER IF EXISTS hotel_guest_customer_account_tenant_check ON hotel_guests;
DROP FUNCTION IF EXISTS assert_hotel_guest_customer_account_same_tenant();

DROP INDEX IF EXISTS hotel_guests_tenant_customer_account_uq;

ALTER TABLE hotel_guests
    DROP COLUMN IF EXISTS customer_account_id;
