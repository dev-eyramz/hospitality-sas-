DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM ar_invoices WHERE idempotency_key IS NOT NULL)
       OR EXISTS (SELECT 1 FROM ap_invoices WHERE idempotency_key IS NOT NULL)
       OR EXISTS (SELECT 1 FROM ar_receipts WHERE idempotency_key IS NOT NULL)
       OR EXISTS (SELECT 1 FROM ap_payments WHERE idempotency_key IS NOT NULL)
       OR EXISTS (SELECT 1 FROM bank_reconciliations)
       OR EXISTS (SELECT 1 FROM bank_transactions
                  WHERE idempotency_key IS NOT NULL OR reconciliation_id IS NOT NULL)
       OR EXISTS (SELECT 1 FROM bank_accounts WHERE gl_account_id IS NOT NULL)
       OR EXISTS (SELECT 1 FROM journal_lines WHERE transaction_currency_code IS NOT NULL) THEN
        RAISE EXCEPTION
            'Cannot roll back Finance settlement/reconciliation migration: transactional data or currency detail would be lost.';
    END IF;
END $$;

DROP TRIGGER IF EXISTS trg_audit_ar_invoices ON ar_invoices;
DROP TRIGGER IF EXISTS trg_audit_ap_invoices ON ap_invoices;
DROP TRIGGER IF EXISTS trg_audit_ar_receipts ON ar_receipts;
DROP TRIGGER IF EXISTS trg_audit_ap_payments ON ap_payments;
DROP TRIGGER IF EXISTS trg_audit_bank_accounts ON bank_accounts;
DROP TRIGGER IF EXISTS trg_audit_bank_transactions ON bank_transactions;
DROP TRIGGER IF EXISTS trg_audit_bank_reconciliations ON bank_reconciliations;

DROP TRIGGER IF EXISTS ar_invoices_tenant_refs ON ar_invoices;
DROP TRIGGER IF EXISTS ap_invoices_tenant_refs ON ap_invoices;
DROP TRIGGER IF EXISTS ar_receipts_tenant_refs ON ar_receipts;
DROP TRIGGER IF EXISTS ap_payments_tenant_refs ON ap_payments;
DROP TRIGGER IF EXISTS bank_accounts_tenant_refs ON bank_accounts;
DROP TRIGGER IF EXISTS bank_transactions_tenant_refs ON bank_transactions;
DROP TRIGGER IF EXISTS bank_reconciliations_tenant_refs ON bank_reconciliations;
DROP TRIGGER IF EXISTS journal_lines_prevent_posted_insert ON journal_lines;

DROP TRIGGER IF EXISTS ar_invoices_prevent_posted_mutation ON ar_invoices;
DROP TRIGGER IF EXISTS ap_invoices_prevent_posted_mutation ON ap_invoices;
DROP TRIGGER IF EXISTS ar_receipts_prevent_posted_mutation ON ar_receipts;
DROP TRIGGER IF EXISTS ap_payments_prevent_posted_mutation ON ap_payments;
DROP TRIGGER IF EXISTS bank_transactions_prevent_reconciled_mutation ON bank_transactions;
DROP TRIGGER IF EXISTS bank_reconciliations_prevent_completed_mutation ON bank_reconciliations;

DROP FUNCTION IF EXISTS assert_finance_document_tenant_refs();
DROP FUNCTION IF EXISTS prevent_finance_posted_document_mutation();
DROP FUNCTION IF EXISTS prevent_completed_bank_reconciliation_mutation();
DROP FUNCTION IF EXISTS prevent_posted_journal_line_insert();

DROP POLICY IF EXISTS tenant_isolation_select ON bank_reconciliations;
DROP POLICY IF EXISTS tenant_isolation_insert ON bank_reconciliations;
DROP POLICY IF EXISTS tenant_isolation_update ON bank_reconciliations;
DROP POLICY IF EXISTS tenant_isolation_delete ON bank_reconciliations;
ALTER TABLE bank_transactions
    DROP CONSTRAINT IF EXISTS bank_transactions_reconciliation_fk;
DROP TABLE bank_reconciliations;
DROP INDEX IF EXISTS bank_transactions_reconciliation_idx;
DROP INDEX IF EXISTS bank_transactions_matched_journal_line_uq;
DROP INDEX IF EXISTS bank_transactions_account_idempotency_uq;
DROP INDEX IF EXISTS bank_accounts_tenant_gl_account_uq;
ALTER TABLE bank_transactions
    DROP COLUMN reconciliation_id,
    DROP COLUMN idempotency_key;
ALTER TABLE bank_accounts DROP COLUMN gl_account_id;

DROP INDEX IF EXISTS ar_receipts_tenant_idempotency_uq;
DROP INDEX IF EXISTS ap_payments_tenant_idempotency_uq;
ALTER TABLE ar_receipts
    DROP CONSTRAINT IF EXISTS ar_receipts_settlement_fields_check,
    DROP CONSTRAINT IF EXISTS ar_receipts_idempotency_pair_check,
    DROP COLUMN bank_account_id,
    DROP COLUMN settlement_amount,
    DROP COLUMN settlement_currency_code,
    DROP COLUMN settlement_fx_rate,
    DROP COLUMN invoice_settlement_fx_rate,
    DROP COLUMN base_amount,
    DROP COLUMN carrying_base_amount,
    DROP COLUMN journal_entry_id,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash;
ALTER TABLE ap_payments
    DROP CONSTRAINT IF EXISTS ap_payments_settlement_fields_check,
    DROP CONSTRAINT IF EXISTS ap_payments_idempotency_pair_check,
    DROP COLUMN bank_account_id,
    DROP COLUMN settlement_amount,
    DROP COLUMN settlement_currency_code,
    DROP COLUMN settlement_fx_rate,
    DROP COLUMN invoice_settlement_fx_rate,
    DROP COLUMN base_amount,
    DROP COLUMN carrying_base_amount,
    DROP COLUMN journal_entry_id,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash;

DROP INDEX IF EXISTS ar_invoices_tenant_idempotency_uq;
DROP INDEX IF EXISTS ap_invoices_tenant_idempotency_uq;
DROP INDEX IF EXISTS ar_invoices_tenant_number_uq;
DROP INDEX IF EXISTS ap_invoices_tenant_supplier_number_uq;
ALTER TABLE ar_invoices
    DROP CONSTRAINT IF EXISTS ar_invoices_base_amounts_nonnegative,
    DROP CONSTRAINT IF EXISTS ar_invoices_idempotency_pair_check,
    DROP CONSTRAINT IF EXISTS ar_invoices_new_amounts_check,
    DROP COLUMN invoice_date,
    DROP COLUMN accounting_basis,
    DROP COLUMN invoice_fx_rate,
    DROP COLUMN base_total,
    DROP COLUMN base_balance,
    DROP COLUMN receivable_account_id,
    DROP COLUMN revenue_account_id,
    DROP COLUMN tax_account_id,
    DROP COLUMN journal_entry_id,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash,
    DROP COLUMN memo;
ALTER TABLE ap_invoices
    DROP CONSTRAINT IF EXISTS ap_invoices_base_amounts_nonnegative,
    DROP CONSTRAINT IF EXISTS ap_invoices_idempotency_pair_check,
    DROP CONSTRAINT IF EXISTS ap_invoices_new_amounts_check,
    DROP COLUMN invoice_date,
    DROP COLUMN accounting_basis,
    DROP COLUMN invoice_fx_rate,
    DROP COLUMN base_total,
    DROP COLUMN base_balance,
    DROP COLUMN payable_account_id,
    DROP COLUMN expense_account_id,
    DROP COLUMN tax_account_id,
    DROP COLUMN journal_entry_id,
    DROP COLUMN idempotency_key,
    DROP COLUMN request_hash,
    DROP COLUMN memo;

ALTER TABLE journal_lines
    DROP CONSTRAINT IF EXISTS journal_lines_transaction_amount_pair_check,
    DROP COLUMN transaction_currency_code,
    DROP COLUMN transaction_amount;
