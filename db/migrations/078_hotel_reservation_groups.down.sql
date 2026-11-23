DROP TRIGGER IF EXISTS trg_audit_hotel_reservation_groups ON hotel_reservation_groups;
DROP TRIGGER IF EXISTS hotel_reservations_group_refs ON hotel_reservations;
DROP TRIGGER IF EXISTS hotel_reservation_groups_tenant_refs ON hotel_reservation_groups;
DROP FUNCTION IF EXISTS assert_hotel_reservation_group_refs();

ALTER TABLE hotel_reservations
    DROP COLUMN IF EXISTS reservation_group_id;
DROP INDEX IF EXISTS hotel_reservations_group_idx;
DROP INDEX IF EXISTS hotel_reservation_groups_code_ci_uq;
DROP TABLE IF EXISTS hotel_reservation_groups;
