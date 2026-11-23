DROP INDEX IF EXISTS folio_charges_tenant_idempotency_uq;
DROP INDEX IF EXISTS folio_charges_business_date_idx;

ALTER TABLE folio_charges
    DROP CONSTRAINT IF EXISTS folio_charges_window_folio_fk,
    DROP CONSTRAINT IF EXISTS folio_charges_idempotency_pair_check,
    DROP CONSTRAINT IF EXISTS folio_charges_void_pair_check,
    DROP COLUMN IF EXISTS folio_window_id,
    DROP COLUMN IF EXISTS charge_code_id,
    DROP COLUMN IF EXISTS journal_entry_id,
    DROP COLUMN IF EXISTS idempotency_key,
    DROP COLUMN IF EXISTS business_date,
    DROP COLUMN IF EXISTS adjustment_reason,
    DROP COLUMN IF EXISTS approved_by_user_id,
    DROP COLUMN IF EXISTS voided_at,
    DROP COLUMN IF EXISTS void_reason;

ALTER TABLE folio_payments
    DROP CONSTRAINT IF EXISTS folio_payments_window_folio_fk,
    DROP COLUMN IF EXISTS folio_window_id,
    DROP COLUMN IF EXISTS is_deposit;

DROP TABLE IF EXISTS hotel_folio_transfers;
DROP TABLE IF EXISTS hotel_folio_windows;
DROP FUNCTION IF EXISTS assert_hotel_folio_transfer_refs();
DROP FUNCTION IF EXISTS assert_hotel_folio_window_tenant();
