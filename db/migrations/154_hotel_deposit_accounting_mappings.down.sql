DROP TRIGGER IF EXISTS trg_audit_hotel_deposit_accounting_mappings
    ON hotel_deposit_accounting_mappings;
DROP TRIGGER IF EXISTS hotel_deposit_accounting_mappings_valid_accounts
    ON hotel_deposit_accounting_mappings;
DROP FUNCTION IF EXISTS assert_hotel_deposit_accounting_mapping();
DROP TABLE IF EXISTS hotel_deposit_accounting_mappings;
