DROP TRIGGER IF EXISTS tenant_payment_account_mappings_stored_value_accounts_valid
    ON tenant_payment_account_mappings;
DROP FUNCTION IF EXISTS assert_tenant_payment_stored_value_accounts();

ALTER TABLE gift_card_transactions
    DROP COLUMN IF EXISTS payment_method,
    DROP COLUMN IF EXISTS journal_entry_id;

ALTER TABLE booking_payment_attempts
    DROP COLUMN IF EXISTS no_show_fee_journal_entry_id,
    DROP COLUMN IF EXISTS refund_journal_entry_id,
    DROP COLUMN IF EXISTS journal_entry_id;

ALTER TABLE tenant_payment_account_mappings
    DROP COLUMN IF EXISTS gift_card_liability_account_id,
    DROP COLUMN IF EXISTS reservation_deposit_liability_account_id;
