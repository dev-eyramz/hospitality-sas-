-- AR/AP posting, settlement, currency conversion and bank reconciliation.
-- Transaction amounts remain in their originating currency; posted journal
-- debit/credit amounts are always in the tenant's base currency.

ALTER TABLE journal_lines
    ADD COLUMN transaction_currency_code TEXT REFERENCES iso_currencies(code),
    ADD COLUMN transaction_amount NUMERIC(18,4),
    ADD CONSTRAINT journal_lines_transaction_amount_pair_check
        CHECK ((transaction_currency_code IS NULL) = (transaction_amount IS NULL));

ALTER TABLE ar_invoices
    ADD COLUMN invoice_date DATE NOT NULL DEFAULT CURRENT_DATE,
    ADD COLUMN accounting_basis TEXT CHECK (accounting_basis IN ('Accrual', 'Cash')),
    ADD COLUMN invoice_fx_rate NUMERIC(18,8),
    ADD COLUMN base_total NUMERIC(18,4),
    ADD COLUMN base_balance NUMERIC(18,4),
    ADD COLUMN receivable_account_id UUID REFERENCES chart_of_accounts(id),
    ADD COLUMN revenue_account_id UUID REFERENCES chart_of_accounts(id),
    ADD COLUMN tax_account_id UUID REFERENCES chart_of_accounts(id),
    ADD COLUMN journal_entry_id UUID REFERENCES journal_entries(id),
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD COLUMN memo TEXT,
    ADD CONSTRAINT ar_invoices_base_amounts_nonnegative
        CHECK ((base_total IS NULL OR base_total >= 0) AND (base_balance IS NULL OR base_balance >= 0)),
    ADD CONSTRAINT ar_invoices_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL)),
    ADD CONSTRAINT ar_invoices_new_amounts_check
        CHECK (idempotency_key IS NULL OR (
            subtotal > 0 AND tax >= 0 AND total = subtotal + tax AND balance BETWEEN 0 AND total
            AND accounting_basis IS NOT NULL AND invoice_fx_rate > 0
            AND base_total > 0 AND base_balance >= 0 AND revenue_account_id IS NOT NULL
            AND (accounting_basis <> 'Accrual' OR receivable_account_id IS NOT NULL)
            AND (tax = 0 OR tax_account_id IS NOT NULL)
        ));

ALTER TABLE ap_invoices
    ADD COLUMN invoice_date DATE NOT NULL DEFAULT CURRENT_DATE,
    ADD COLUMN accounting_basis TEXT CHECK (accounting_basis IN ('Accrual', 'Cash')),
    ADD COLUMN invoice_fx_rate NUMERIC(18,8),
    ADD COLUMN base_total NUMERIC(18,4),
    ADD COLUMN base_balance NUMERIC(18,4),
    ADD COLUMN payable_account_id UUID REFERENCES chart_of_accounts(id),
    ADD COLUMN expense_account_id UUID REFERENCES chart_of_accounts(id),
    ADD COLUMN tax_account_id UUID REFERENCES chart_of_accounts(id),
    ADD COLUMN journal_entry_id UUID REFERENCES journal_entries(id),
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD COLUMN memo TEXT,
    ADD CONSTRAINT ap_invoices_base_amounts_nonnegative
        CHECK ((base_total IS NULL OR base_total >= 0) AND (base_balance IS NULL OR base_balance >= 0)),
    ADD CONSTRAINT ap_invoices_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL)),
    ADD CONSTRAINT ap_invoices_new_amounts_check
        CHECK (idempotency_key IS NULL OR (
            subtotal > 0 AND tax >= 0 AND total = subtotal + tax AND balance BETWEEN 0 AND total
            AND accounting_basis IS NOT NULL AND invoice_fx_rate > 0
            AND base_total > 0 AND base_balance >= 0 AND expense_account_id IS NOT NULL
            AND (accounting_basis <> 'Accrual' OR payable_account_id IS NOT NULL)
            AND (tax = 0 OR tax_account_id IS NOT NULL)
        ));

CREATE UNIQUE INDEX ar_invoices_tenant_idempotency_uq
    ON ar_invoices (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL;
CREATE UNIQUE INDEX ap_invoices_tenant_idempotency_uq
    ON ap_invoices (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL;
CREATE UNIQUE INDEX ar_invoices_tenant_number_uq
    ON ar_invoices (tenant_id, LOWER(invoice_number)) WHERE idempotency_key IS NOT NULL;
CREATE UNIQUE INDEX ap_invoices_tenant_supplier_number_uq
    ON ap_invoices (tenant_id, supplier_id, LOWER(invoice_number))
    WHERE idempotency_key IS NOT NULL AND invoice_number IS NOT NULL;

ALTER TABLE ar_receipts
    ADD COLUMN bank_account_id UUID REFERENCES bank_accounts(id),
    ADD COLUMN settlement_amount NUMERIC(18,4),
    ADD COLUMN settlement_currency_code TEXT REFERENCES iso_currencies(code),
    ADD COLUMN settlement_fx_rate NUMERIC(18,8),
    ADD COLUMN invoice_settlement_fx_rate NUMERIC(18,8),
    ADD COLUMN base_amount NUMERIC(18,4),
    ADD COLUMN carrying_base_amount NUMERIC(18,4),
    ADD COLUMN journal_entry_id UUID REFERENCES journal_entries(id),
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD CONSTRAINT ar_receipts_settlement_fields_check
        CHECK (idempotency_key IS NULL OR (
            settlement_amount > 0 AND settlement_fx_rate > 0
            AND invoice_settlement_fx_rate > 0 AND base_amount > 0
            AND carrying_base_amount >= 0 AND request_hash IS NOT NULL AND journal_entry_id IS NOT NULL
        )),
    ADD CONSTRAINT ar_receipts_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL));

ALTER TABLE ap_payments
    ADD COLUMN bank_account_id UUID REFERENCES bank_accounts(id),
    ADD COLUMN settlement_amount NUMERIC(18,4),
    ADD COLUMN settlement_currency_code TEXT REFERENCES iso_currencies(code),
    ADD COLUMN settlement_fx_rate NUMERIC(18,8),
    ADD COLUMN invoice_settlement_fx_rate NUMERIC(18,8),
    ADD COLUMN base_amount NUMERIC(18,4),
    ADD COLUMN carrying_base_amount NUMERIC(18,4),
    ADD COLUMN journal_entry_id UUID REFERENCES journal_entries(id),
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD CONSTRAINT ap_payments_settlement_fields_check
        CHECK (idempotency_key IS NULL OR (
            settlement_amount > 0 AND settlement_fx_rate > 0
            AND invoice_settlement_fx_rate > 0 AND base_amount > 0
            AND carrying_base_amount >= 0 AND request_hash IS NOT NULL AND journal_entry_id IS NOT NULL
        )),
    ADD CONSTRAINT ap_payments_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL));

CREATE UNIQUE INDEX ar_receipts_tenant_idempotency_uq
    ON ar_receipts (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL;
CREATE UNIQUE INDEX ap_payments_tenant_idempotency_uq
    ON ap_payments (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL;

ALTER TABLE bank_accounts
    ADD COLUMN gl_account_id UUID REFERENCES chart_of_accounts(id);

ALTER TABLE bank_transactions
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN reconciliation_id UUID;

CREATE UNIQUE INDEX bank_transactions_account_idempotency_uq
    ON bank_transactions (tenant_id, bank_account_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;
CREATE UNIQUE INDEX bank_transactions_matched_journal_line_uq
    ON bank_transactions (tenant_id, matched_journal_line_id)
    WHERE matched_journal_line_id IS NOT NULL;
CREATE UNIQUE INDEX bank_accounts_tenant_gl_account_uq
    ON bank_accounts (tenant_id, gl_account_id) WHERE gl_account_id IS NOT NULL;

CREATE TABLE bank_reconciliations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    bank_account_id UUID NOT NULL REFERENCES bank_accounts(id) ON DELETE RESTRICT,
    statement_from DATE NOT NULL,
    statement_to DATE NOT NULL,
    opening_balance NUMERIC(18,4) NOT NULL,
    closing_balance NUMERIC(18,4) NOT NULL,
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Completed')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    completed_by_user_id UUID,
    CHECK (statement_to >= statement_from),
    CHECK (
        (status = 'Draft' AND completed_at IS NULL AND completed_by_user_id IS NULL)
        OR (status = 'Completed' AND completed_at IS NOT NULL AND completed_by_user_id IS NOT NULL)
    )
);

ALTER TABLE bank_transactions
    ADD CONSTRAINT bank_transactions_reconciliation_fk
        FOREIGN KEY (reconciliation_id) REFERENCES bank_reconciliations(id) ON DELETE RESTRICT;

CREATE UNIQUE INDEX bank_reconciliations_account_statement_uq
    ON bank_reconciliations (tenant_id, bank_account_id, statement_from, statement_to);
CREATE INDEX bank_transactions_reconciliation_idx
    ON bank_transactions (tenant_id, reconciliation_id, transaction_date);

CREATE FUNCTION assert_finance_document_tenant_refs()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_TABLE_NAME = 'ar_invoices' THEN
        IF NEW.venue_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM venues WHERE id = NEW.venue_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AR venue is outside the invoice tenant.'; END IF;
        IF NEW.customer_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM customers WHERE id = NEW.customer_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AR customer is outside the invoice tenant.'; END IF;
        IF NEW.receivable_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM chart_of_accounts account
            WHERE account.id = NEW.receivable_account_id AND account.tenant_id = NEW.tenant_id
              AND account.account_type = 'Asset' AND account.normal_balance = 'Debit'
              AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
        ) THEN RAISE EXCEPTION 'AR requires an active debit-balance asset receivable account.'; END IF;
        IF NEW.revenue_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM chart_of_accounts account
            WHERE account.id = NEW.revenue_account_id AND account.tenant_id = NEW.tenant_id
              AND account.account_type = 'Revenue' AND account.normal_balance = 'Credit'
              AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
        ) THEN RAISE EXCEPTION 'AR requires an active credit-balance revenue account.'; END IF;
        IF NEW.tax_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM chart_of_accounts account
            WHERE account.id = NEW.tax_account_id AND account.tenant_id = NEW.tenant_id
              AND account.account_type = 'Liability' AND account.normal_balance = 'Credit'
              AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
        ) THEN RAISE EXCEPTION 'AR requires an active credit-balance tax liability account.'; END IF;
        IF NEW.journal_entry_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM journal_entries WHERE id = NEW.journal_entry_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AR journal is outside the invoice tenant.'; END IF;
    ELSIF TG_TABLE_NAME = 'ap_invoices' THEN
        IF NEW.venue_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM venues WHERE id = NEW.venue_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AP venue is outside the invoice tenant.'; END IF;
        IF NEW.supplier_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM suppliers WHERE id = NEW.supplier_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AP supplier is outside the invoice tenant.'; END IF;
        IF NEW.payable_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM chart_of_accounts account
            WHERE account.id = NEW.payable_account_id AND account.tenant_id = NEW.tenant_id
              AND account.account_type = 'Liability' AND account.normal_balance = 'Credit'
              AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
        ) THEN RAISE EXCEPTION 'AP requires an active credit-balance liability payable account.'; END IF;
        IF NEW.expense_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM chart_of_accounts account
            WHERE account.id = NEW.expense_account_id AND account.tenant_id = NEW.tenant_id
              AND account.account_type = 'Expense' AND account.normal_balance = 'Debit'
              AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
        ) THEN RAISE EXCEPTION 'AP requires an active debit-balance expense account.'; END IF;
        IF NEW.tax_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM chart_of_accounts account
            WHERE account.id = NEW.tax_account_id AND account.tenant_id = NEW.tenant_id
              AND account.account_type = 'Asset' AND account.normal_balance = 'Debit'
              AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
        ) THEN RAISE EXCEPTION 'AP requires an active debit-balance recoverable tax account.'; END IF;
        IF NEW.journal_entry_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM journal_entries WHERE id = NEW.journal_entry_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AP journal is outside the invoice tenant.'; END IF;
    ELSIF TG_TABLE_NAME IN ('ar_receipts', 'ap_payments') THEN
        IF TG_TABLE_NAME = 'ar_receipts' AND NOT EXISTS (
            SELECT 1 FROM ar_invoices WHERE id = NEW.invoice_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AR settlement invoice is outside its tenant.'; END IF;
        IF TG_TABLE_NAME = 'ap_payments' AND NOT EXISTS (
            SELECT 1 FROM ap_invoices WHERE id = NEW.invoice_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'AP settlement invoice is outside its tenant.'; END IF;
        IF NEW.bank_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM bank_accounts WHERE id = NEW.bank_account_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'Settlement bank account is outside its tenant.'; END IF;
        IF NEW.journal_entry_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM journal_entries WHERE id = NEW.journal_entry_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'Settlement journal is outside its tenant.'; END IF;
    ELSIF TG_TABLE_NAME = 'bank_accounts' THEN
        IF NEW.venue_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM venues WHERE id = NEW.venue_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'Bank account venue is outside its tenant.'; END IF;
        IF NEW.gl_account_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM chart_of_accounts account
            WHERE account.id = NEW.gl_account_id AND account.tenant_id = NEW.tenant_id
              AND account.account_type = 'Asset' AND account.normal_balance = 'Debit'
              AND account.is_active
              AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
        ) THEN RAISE EXCEPTION 'Bank account requires an active-scope debit-balance asset account.'; END IF;
    ELSIF TG_TABLE_NAME = 'bank_reconciliations' THEN
        IF NOT EXISTS (
            SELECT 1 FROM bank_accounts
            WHERE id = NEW.bank_account_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'Reconciliation bank account is outside its tenant.'; END IF;
    ELSIF TG_TABLE_NAME = 'bank_transactions' THEN
        IF NOT EXISTS (
            SELECT 1 FROM bank_accounts
            WHERE id = NEW.bank_account_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'Bank transaction account is outside its tenant.'; END IF;
        IF NEW.matched_journal_line_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM journal_lines WHERE id = NEW.matched_journal_line_id AND tenant_id = NEW.tenant_id
        ) THEN RAISE EXCEPTION 'Matched journal line is outside the bank transaction tenant.'; END IF;
        IF NEW.reconciliation_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM bank_reconciliations
            WHERE id = NEW.reconciliation_id AND tenant_id = NEW.tenant_id
              AND bank_account_id = NEW.bank_account_id
              AND NEW.transaction_date BETWEEN statement_from AND statement_to
              AND status = 'Draft'
        ) THEN RAISE EXCEPTION 'Reconciliation is outside the bank transaction account.'; END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER ar_invoices_tenant_refs
BEFORE INSERT OR UPDATE ON ar_invoices
FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();
CREATE TRIGGER ap_invoices_tenant_refs
BEFORE INSERT OR UPDATE ON ap_invoices
FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();
CREATE TRIGGER ar_receipts_tenant_refs
BEFORE INSERT OR UPDATE ON ar_receipts
FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();
CREATE TRIGGER ap_payments_tenant_refs
BEFORE INSERT OR UPDATE ON ap_payments
FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();
CREATE TRIGGER bank_accounts_tenant_refs
BEFORE INSERT OR UPDATE ON bank_accounts
FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();
CREATE TRIGGER bank_reconciliations_tenant_refs
BEFORE INSERT OR UPDATE ON bank_reconciliations
FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();
CREATE TRIGGER bank_transactions_tenant_refs
BEFORE INSERT OR UPDATE ON bank_transactions
FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();

CREATE FUNCTION prevent_posted_journal_line_insert()
RETURNS TRIGGER AS $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM journal_entries
        WHERE id = NEW.journal_entry_id AND status = 'Posted'
    ) THEN
        RAISE EXCEPTION 'Lines cannot be added to a posted journal entry.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER journal_lines_prevent_posted_insert
BEFORE INSERT ON journal_lines
FOR EACH ROW EXECUTE FUNCTION prevent_posted_journal_line_insert();

CREATE FUNCTION prevent_completed_bank_reconciliation_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF OLD.status = 'Completed' THEN
        RAISE EXCEPTION 'Completed bank reconciliations are immutable.'
            USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER bank_reconciliations_prevent_completed_mutation
BEFORE UPDATE OR DELETE ON bank_reconciliations
FOR EACH ROW EXECUTE FUNCTION prevent_completed_bank_reconciliation_mutation();

CREATE FUNCTION prevent_finance_posted_document_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF TG_TABLE_NAME IN ('ar_invoices', 'ap_invoices') THEN
            IF OLD.journal_entry_id IS NOT NULL OR OLD.idempotency_key IS NOT NULL THEN
                RAISE EXCEPTION 'Posted finance documents cannot be deleted; use a reversal or correction.'
                    USING ERRCODE = '23514';
            END IF;
        ELSIF TG_TABLE_NAME IN ('ar_receipts', 'ap_payments') THEN
            IF OLD.journal_entry_id IS NOT NULL THEN
                RAISE EXCEPTION 'Posted finance documents cannot be deleted; use a reversal or correction.'
                    USING ERRCODE = '23514';
            END IF;
        ELSIF TG_TABLE_NAME = 'bank_transactions' AND OLD.reconciliation_id IS NOT NULL THEN
            RAISE EXCEPTION 'Posted finance documents cannot be deleted; use a reversal or correction.'
                USING ERRCODE = '23514';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_TABLE_NAME = 'ar_invoices' THEN
        IF OLD.idempotency_key IS NOT NULL AND (
            NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
            OR NEW.venue_id IS DISTINCT FROM OLD.venue_id
            OR NEW.customer_id IS DISTINCT FROM OLD.customer_id
            OR NEW.invoice_number IS DISTINCT FROM OLD.invoice_number
            OR NEW.currency_code IS DISTINCT FROM OLD.currency_code
            OR NEW.subtotal IS DISTINCT FROM OLD.subtotal
            OR NEW.tax IS DISTINCT FROM OLD.tax
            OR NEW.total IS DISTINCT FROM OLD.total
            OR NEW.invoice_date IS DISTINCT FROM OLD.invoice_date
            OR NEW.accounting_basis IS DISTINCT FROM OLD.accounting_basis
            OR NEW.invoice_fx_rate IS DISTINCT FROM OLD.invoice_fx_rate
            OR NEW.base_total IS DISTINCT FROM OLD.base_total
            OR NEW.journal_entry_id IS DISTINCT FROM OLD.journal_entry_id
            OR NEW.idempotency_key IS DISTINCT FROM OLD.idempotency_key
            OR NEW.request_hash IS DISTINCT FROM OLD.request_hash
            OR NEW.memo IS DISTINCT FROM OLD.memo
            OR NEW.due_date IS DISTINCT FROM OLD.due_date
            OR NEW.receivable_account_id IS DISTINCT FROM OLD.receivable_account_id
            OR NEW.revenue_account_id IS DISTINCT FROM OLD.revenue_account_id
            OR NEW.tax_account_id IS DISTINCT FROM OLD.tax_account_id
        ) THEN
            RAISE EXCEPTION 'Invoice terms are immutable after creation; use a credit note or reversal.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'ap_invoices' THEN
        IF OLD.idempotency_key IS NOT NULL AND (
            NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
            OR NEW.venue_id IS DISTINCT FROM OLD.venue_id
            OR NEW.supplier_id IS DISTINCT FROM OLD.supplier_id
            OR NEW.invoice_number IS DISTINCT FROM OLD.invoice_number
            OR NEW.currency_code IS DISTINCT FROM OLD.currency_code
            OR NEW.subtotal IS DISTINCT FROM OLD.subtotal
            OR NEW.tax IS DISTINCT FROM OLD.tax
            OR NEW.total IS DISTINCT FROM OLD.total
            OR NEW.invoice_date IS DISTINCT FROM OLD.invoice_date
            OR NEW.accounting_basis IS DISTINCT FROM OLD.accounting_basis
            OR NEW.invoice_fx_rate IS DISTINCT FROM OLD.invoice_fx_rate
            OR NEW.base_total IS DISTINCT FROM OLD.base_total
            OR NEW.journal_entry_id IS DISTINCT FROM OLD.journal_entry_id
            OR NEW.idempotency_key IS DISTINCT FROM OLD.idempotency_key
            OR NEW.request_hash IS DISTINCT FROM OLD.request_hash
            OR NEW.memo IS DISTINCT FROM OLD.memo
            OR NEW.due_date IS DISTINCT FROM OLD.due_date
            OR NEW.payable_account_id IS DISTINCT FROM OLD.payable_account_id
            OR NEW.expense_account_id IS DISTINCT FROM OLD.expense_account_id
            OR NEW.tax_account_id IS DISTINCT FROM OLD.tax_account_id
        ) THEN
            RAISE EXCEPTION 'Invoice terms are immutable after creation; use a credit note or reversal.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME IN ('ar_receipts', 'ap_payments') THEN
        IF OLD.journal_entry_id IS NOT NULL THEN
            RAISE EXCEPTION 'Posted settlements are immutable; correct them with a reversal.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'bank_transactions' THEN
        IF OLD.reconciliation_id IS NOT NULL AND (
            NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
            OR NEW.bank_account_id IS DISTINCT FROM OLD.bank_account_id
            OR NEW.transaction_date IS DISTINCT FROM OLD.transaction_date
            OR NEW.amount IS DISTINCT FROM OLD.amount
            OR NEW.external_reference IS DISTINCT FROM OLD.external_reference
            OR NEW.idempotency_key IS DISTINCT FROM OLD.idempotency_key
            OR NEW.reconciliation_id IS DISTINCT FROM OLD.reconciliation_id
        ) THEN
            RAISE EXCEPTION 'Statement transactions are immutable once assigned to a reconciliation.'
                USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER ar_invoices_prevent_posted_mutation
BEFORE UPDATE OR DELETE ON ar_invoices
FOR EACH ROW EXECUTE FUNCTION prevent_finance_posted_document_mutation();
CREATE TRIGGER ap_invoices_prevent_posted_mutation
BEFORE UPDATE OR DELETE ON ap_invoices
FOR EACH ROW EXECUTE FUNCTION prevent_finance_posted_document_mutation();
CREATE TRIGGER ar_receipts_prevent_posted_mutation
BEFORE UPDATE OR DELETE ON ar_receipts
FOR EACH ROW EXECUTE FUNCTION prevent_finance_posted_document_mutation();
CREATE TRIGGER ap_payments_prevent_posted_mutation
BEFORE UPDATE OR DELETE ON ap_payments
FOR EACH ROW EXECUTE FUNCTION prevent_finance_posted_document_mutation();
CREATE TRIGGER bank_transactions_prevent_reconciled_mutation
BEFORE UPDATE OR DELETE ON bank_transactions
FOR EACH ROW EXECUTE FUNCTION prevent_finance_posted_document_mutation();

ALTER TABLE bank_reconciliations ENABLE ROW LEVEL SECURITY;
ALTER TABLE bank_reconciliations FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON bank_reconciliations FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON bank_reconciliations FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON bank_reconciliations FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON bank_reconciliations FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON bank_reconciliations TO app_user;

CREATE TRIGGER trg_audit_ar_invoices
AFTER INSERT OR UPDATE OR DELETE ON ar_invoices
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_ap_invoices
AFTER INSERT OR UPDATE OR DELETE ON ap_invoices
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_ar_receipts
AFTER INSERT OR UPDATE OR DELETE ON ar_receipts
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_ap_payments
AFTER INSERT OR UPDATE OR DELETE ON ap_payments
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_bank_accounts
AFTER INSERT OR UPDATE OR DELETE ON bank_accounts
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_bank_transactions
AFTER INSERT OR UPDATE OR DELETE ON bank_transactions
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_bank_reconciliations
AFTER INSERT OR UPDATE OR DELETE ON bank_reconciliations
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
