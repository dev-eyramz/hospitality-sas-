DROP INDEX IF EXISTS idx_payments_refund_journal_entry_id;
DROP INDEX IF EXISTS idx_payments_journal_entry_id;

ALTER TABLE payments
    DROP COLUMN IF EXISTS refund_reference,
    DROP COLUMN IF EXISTS refund_payment_method,
    DROP COLUMN IF EXISTS refund_journal_entry_id,
    DROP COLUMN IF EXISTS journal_entry_id;
