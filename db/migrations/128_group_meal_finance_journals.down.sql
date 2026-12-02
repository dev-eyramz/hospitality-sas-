DROP INDEX IF EXISTS idx_credit_ledger_journal_entry;

ALTER TABLE credit_ledger
    DROP COLUMN IF EXISTS payment_method,
    DROP COLUMN IF EXISTS journal_entry_id;

DROP TABLE IF EXISTS meal_booking_finance_settings;
