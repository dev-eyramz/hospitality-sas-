BEGIN;

SELECT set_config('phase2.test.tenant_id', gen_random_uuid()::text, true);
SELECT set_config(
    'app.current_tenant_id',
    current_setting('phase2.test.tenant_id'),
    true
);

INSERT INTO tenants (id, name, subdomain, currency_code)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    'Finance Phase 2 test tenant',
    'finance-p2-' || LEFT(REPLACE(current_setting('phase2.test.tenant_id'), '-', ''), 20),
    'USD'
);

SELECT set_config('phase2.test.actor_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.approver_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.rate_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.source_currency', (
    SELECT code FROM iso_currencies
    WHERE code <> (
        SELECT base_currency_code
        FROM tenant_finance_settings
        WHERE tenant_id = current_setting('phase2.test.tenant_id')::uuid
    )
    ORDER BY code
    LIMIT 1
), true);
SELECT set_config('phase2.test.debit_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.credit_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.period_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.journal_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.idempotency_key', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.new_tenant_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.customer_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.supplier_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.receivable_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.payable_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.expense_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.fx_gain_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.fx_loss_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ar_invoice_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ap_invoice_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ar_journal_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ap_journal_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.receipt_journal_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.payment_journal_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.receipt_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.payment_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.bank_account_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.reconciliation_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ar_bank_line_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ap_bank_line_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ar_transaction_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ap_transaction_id', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ar_invoice_key', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.ap_invoice_key', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.receipt_key', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.payment_key', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.bank_import_ar_key', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.bank_import_ap_key', gen_random_uuid()::text, true);
SELECT set_config('phase2.test.settlement_rate_id', gen_random_uuid()::text, true);

SET LOCAL ROLE app_user;

DO $$
DECLARE
    visible_settings INTEGER;
BEGIN
    SELECT COUNT(*) INTO visible_settings FROM tenant_finance_settings;
    IF visible_settings <> 1 THEN
        RAISE EXCEPTION 'Tenant Finance settings RLS returned % rows instead of one.', visible_settings;
    END IF;
END $$;

INSERT INTO tenants (id, name, subdomain, currency_code)
VALUES (
    current_setting('phase2.test.new_tenant_id')::uuid,
    'Finance onboarding trigger test tenant',
    'finance-onboarding-' || LEFT(REPLACE(current_setting('phase2.test.new_tenant_id'), '-', ''), 20),
    'EUR'
);

RESET ROLE;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM tenant_finance_settings
        WHERE tenant_id = current_setting('phase2.test.new_tenant_id')::uuid
          AND base_currency_code = 'EUR'
    ) THEN
        RAISE EXCEPTION 'New tenant Finance settings were not initialized.';
    END IF;
END $$;

SET LOCAL ROLE app_user;

INSERT INTO tenant_exchange_rates (
    id,
    tenant_id,
    source_currency_code,
    target_currency_code,
    rate,
    effective_from,
    status,
    rate_source,
    created_by_user_id
)
SELECT
    current_setting('phase2.test.rate_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.source_currency'),
    settings.base_currency_code,
    1.25,
    DATE '2099-01-01',
    'Draft',
    'Phase 2 database test',
    current_setting('phase2.test.actor_id')::uuid
FROM tenant_finance_settings settings
WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;

UPDATE tenant_exchange_rates
SET status = 'Approved',
    reviewed_by_user_id = current_setting('phase2.test.approver_id')::uuid,
    reviewed_at = NOW()
WHERE id = current_setting('phase2.test.rate_id')::uuid;

DO $$
BEGIN
    BEGIN
        UPDATE tenant_exchange_rates
        SET rate = 1.5
        WHERE id = current_setting('phase2.test.rate_id')::uuid;
        RAISE EXCEPTION 'Approved exchange-rate mutation was accepted.';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;

    BEGIN
        INSERT INTO tenant_exchange_rates (
            tenant_id, source_currency_code, target_currency_code, rate,
            effective_from, status, rate_source, created_by_user_id,
            reviewed_by_user_id, reviewed_at
        )
        SELECT
            current_setting('phase2.test.tenant_id')::uuid,
            current_setting('phase2.test.source_currency'),
            settings.base_currency_code,
            1.3,
            DATE '2099-01-01',
            'Approved',
            'Duplicate approved rate test',
            current_setting('phase2.test.actor_id')::uuid,
            current_setting('phase2.test.approver_id')::uuid,
            NOW()
        FROM tenant_finance_settings settings
        WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;
        RAISE EXCEPTION 'Duplicate approved effective-dated rate was accepted.';
    EXCEPTION WHEN unique_violation THEN
        NULL;
    END;
END $$;

INSERT INTO chart_of_accounts (
    id, tenant_id, code, name, account_type, normal_balance
)
VALUES (
    current_setting('phase2.test.debit_account_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    'P2-' || LEFT(REPLACE(current_setting('phase2.test.debit_account_id'), '-', ''), 20),
    'Phase 2 debit account',
    'Asset',
    'Debit'
);

INSERT INTO chart_of_accounts (
    id, tenant_id, code, name, account_type, normal_balance
)
VALUES (
    current_setting('phase2.test.credit_account_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    'P2-' || LEFT(REPLACE(current_setting('phase2.test.credit_account_id'), '-', ''), 20),
    'Phase 2 credit account',
    'Revenue',
    'Credit'
);

INSERT INTO accounting_periods (id, tenant_id, period_start, period_end)
VALUES (
    current_setting('phase2.test.period_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    DATE '2099-01-01',
    DATE '2099-12-31'
);

INSERT INTO journal_entries (
    id, tenant_id, journal_date, source_type, status,
    idempotency_key, request_hash, currency_code
)
SELECT
    current_setting('phase2.test.journal_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    DATE '2099-01-02',
    'phase2-database-test',
    'Draft',
    current_setting('phase2.test.idempotency_key')::uuid,
    'phase2-database-test-hash',
    settings.base_currency_code
FROM tenant_finance_settings settings
WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;

INSERT INTO journal_lines (tenant_id, journal_entry_id, account_id, debit)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.journal_id')::uuid,
    current_setting('phase2.test.debit_account_id')::uuid,
    25
);

INSERT INTO journal_lines (tenant_id, journal_entry_id, account_id, credit)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.journal_id')::uuid,
    current_setting('phase2.test.credit_account_id')::uuid,
    25
);

UPDATE journal_entries
SET status = 'Posted', posted_at = NOW()
WHERE id = current_setting('phase2.test.journal_id')::uuid;

SET CONSTRAINTS journal_entries_posted_balance, journal_lines_posted_balance IMMEDIATE;
SET CONSTRAINTS journal_entries_posted_balance, journal_lines_posted_balance DEFERRED;

DO $$
BEGIN
    BEGIN
        UPDATE journal_entries
        SET description = 'Mutated posted journal'
        WHERE id = current_setting('phase2.test.journal_id')::uuid;
        RAISE EXCEPTION 'Posted journal mutation was accepted.';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;

    BEGIN
        UPDATE journal_lines
        SET debit = 30
        WHERE journal_entry_id = current_setting('phase2.test.journal_id')::uuid
          AND debit > 0;
        RAISE EXCEPTION 'Posted journal-line mutation was accepted.';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;

    BEGIN
        INSERT INTO journal_entries (
            tenant_id, journal_date, source_type, status, idempotency_key, request_hash
        )
        VALUES (
            current_setting('phase2.test.tenant_id')::uuid,
            DATE '2099-01-03',
            'phase2-duplicate-idempotency-test',
            'Draft',
            current_setting('phase2.test.idempotency_key')::uuid,
            'different-request-hash'
        );
        RAISE EXCEPTION 'Duplicate journal idempotency key was accepted.';
    EXCEPTION WHEN unique_violation THEN
        NULL;
    END;
END $$;

INSERT INTO customers (id, tenant_id, first_name, last_name)
VALUES (
    current_setting('phase2.test.customer_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    'Finance',
    'Customer'
);
INSERT INTO suppliers (id, tenant_id, name)
VALUES (
    current_setting('phase2.test.supplier_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    'Finance Supplier'
);

INSERT INTO chart_of_accounts (id, tenant_id, code, name, account_type, normal_balance)
VALUES
    (current_setting('phase2.test.receivable_account_id')::uuid, current_setting('phase2.test.tenant_id')::uuid, 'P2-AR', 'Accounts receivable', 'Asset', 'Debit'),
    (current_setting('phase2.test.payable_account_id')::uuid, current_setting('phase2.test.tenant_id')::uuid, 'P2-AP', 'Accounts payable', 'Liability', 'Credit'),
    (current_setting('phase2.test.expense_account_id')::uuid, current_setting('phase2.test.tenant_id')::uuid, 'P2-EXP', 'Accounts payable expense', 'Expense', 'Debit'),
    (current_setting('phase2.test.fx_gain_account_id')::uuid, current_setting('phase2.test.tenant_id')::uuid, 'P2-FXG', 'Realized FX gain', 'Revenue', 'Credit'),
    (current_setting('phase2.test.fx_loss_account_id')::uuid, current_setting('phase2.test.tenant_id')::uuid, 'P2-FXL', 'Realized FX loss', 'Expense', 'Debit');

UPDATE tenant_finance_settings
SET realized_fx_gain_account_id = current_setting('phase2.test.fx_gain_account_id')::uuid,
    realized_fx_loss_account_id = current_setting('phase2.test.fx_loss_account_id')::uuid
WHERE tenant_id = current_setting('phase2.test.tenant_id')::uuid;

INSERT INTO tenant_exchange_rates (
    id, tenant_id, source_currency_code, target_currency_code, rate,
    effective_from, status, rate_source, created_by_user_id, reviewed_by_user_id, reviewed_at
)
SELECT
    current_setting('phase2.test.settlement_rate_id')::uuid,
    settings.tenant_id,
    current_setting('phase2.test.source_currency'),
    settings.base_currency_code,
    1.30,
    DATE '2099-02-01',
    'Approved',
    'Phase 2 settlement FX test',
    current_setting('phase2.test.actor_id')::uuid,
    current_setting('phase2.test.approver_id')::uuid,
    NOW()
FROM tenant_finance_settings settings
WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;

INSERT INTO bank_accounts (
    id, tenant_id, gl_account_id, name, currency_code, opening_balance
)
VALUES (
    current_setting('phase2.test.bank_account_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.debit_account_id')::uuid,
    'Finance test operating bank',
    'USD',
    0
);

INSERT INTO journal_entries (
    id, tenant_id, journal_date, source_type, status, posted_at,
    idempotency_key, request_hash, currency_code
)
SELECT
    current_setting('phase2.test.ar_journal_id')::uuid,
    settings.tenant_id,
    DATE '2099-01-10',
    'ar_invoice',
    'Draft',
    NULL,
    gen_random_uuid(),
    'phase2-ar-invoice-journal',
    settings.base_currency_code
FROM tenant_finance_settings settings
WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;

INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, debit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.ar_journal_id')::uuid,
    current_setting('phase2.test.receivable_account_id')::uuid,
    125,
    current_setting('phase2.test.source_currency'),
    100
);
INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, credit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.ar_journal_id')::uuid,
    current_setting('phase2.test.credit_account_id')::uuid,
    125,
    current_setting('phase2.test.source_currency'),
    -100
);

INSERT INTO ar_invoices (
    id, tenant_id, customer_id, invoice_number, currency_code, subtotal, tax, total, balance,
    status, invoice_date, accounting_basis, invoice_fx_rate, base_total, base_balance,
    receivable_account_id, revenue_account_id, journal_entry_id, idempotency_key, request_hash
)
VALUES (
    current_setting('phase2.test.ar_invoice_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.customer_id')::uuid,
    'P2-AR-100',
    current_setting('phase2.test.source_currency'),
    100,
    0,
    100,
    100,
    'Open',
    DATE '2099-01-10',
    'Accrual',
    1.25,
    125,
    125,
    current_setting('phase2.test.receivable_account_id')::uuid,
    current_setting('phase2.test.credit_account_id')::uuid,
    current_setting('phase2.test.ar_journal_id')::uuid,
    current_setting('phase2.test.ar_invoice_key')::uuid,
    'phase2-ar-invoice-hash'
);
UPDATE journal_entries
SET status = 'Posted', posted_at = NOW()
WHERE id = current_setting('phase2.test.ar_journal_id')::uuid;

INSERT INTO journal_entries (
    id, tenant_id, journal_date, source_type, status, posted_at,
    idempotency_key, request_hash, currency_code
)
SELECT
    current_setting('phase2.test.ap_journal_id')::uuid,
    settings.tenant_id,
    DATE '2099-01-10',
    'ap_invoice',
    'Draft',
    NULL,
    gen_random_uuid(),
    'phase2-ap-payment-journal',
    settings.base_currency_code
FROM tenant_finance_settings settings
WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;

INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, debit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.ap_journal_id')::uuid,
    current_setting('phase2.test.expense_account_id')::uuid,
    125,
    current_setting('phase2.test.source_currency'),
    100
);
INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, credit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.ap_journal_id')::uuid,
    current_setting('phase2.test.payable_account_id')::uuid,
    125,
    current_setting('phase2.test.source_currency'),
    -100
);

INSERT INTO ap_invoices (
    id, tenant_id, supplier_id, invoice_number, currency_code, subtotal, tax, total, balance,
    status, invoice_date, accounting_basis, invoice_fx_rate, base_total, base_balance,
    payable_account_id, expense_account_id, journal_entry_id, idempotency_key, request_hash
)
VALUES (
    current_setting('phase2.test.ap_invoice_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.supplier_id')::uuid,
    'P2-AP-100',
    current_setting('phase2.test.source_currency'),
    100,
    0,
    100,
    100,
    'Open',
    DATE '2099-01-10',
    'Accrual',
    1.25,
    125,
    125,
    current_setting('phase2.test.payable_account_id')::uuid,
    current_setting('phase2.test.expense_account_id')::uuid,
    current_setting('phase2.test.ap_journal_id')::uuid,
    current_setting('phase2.test.ap_invoice_key')::uuid,
    'phase2-ap-invoice-hash'
);
UPDATE journal_entries
SET status = 'Posted', posted_at = NOW()
WHERE id = current_setting('phase2.test.ap_journal_id')::uuid;

INSERT INTO journal_entries (
    id, tenant_id, journal_date, source_type, status,
    idempotency_key, request_hash, currency_code
)
SELECT
    current_setting('phase2.test.receipt_journal_id')::uuid,
    settings.tenant_id,
    DATE '2099-02-15',
    'ar_receipt',
    'Draft',
    gen_random_uuid(),
    'phase2-ar-receipt-journal',
    settings.base_currency_code
FROM tenant_finance_settings settings
WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;
INSERT INTO journal_entries (
    id, tenant_id, journal_date, source_type, status,
    idempotency_key, request_hash, currency_code
)
SELECT
    current_setting('phase2.test.payment_journal_id')::uuid,
    settings.tenant_id,
    DATE '2099-02-15',
    'ap_payment',
    'Draft',
    gen_random_uuid(),
    'phase2-ap-payment-journal',
    settings.base_currency_code
FROM tenant_finance_settings settings
WHERE settings.tenant_id = current_setting('phase2.test.tenant_id')::uuid;

INSERT INTO journal_lines (
    id, tenant_id, journal_entry_id, account_id, debit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.ar_bank_line_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.receipt_journal_id')::uuid,
    current_setting('phase2.test.debit_account_id')::uuid,
    130,
    'USD',
    130
);
INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, credit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.receipt_journal_id')::uuid,
    current_setting('phase2.test.receivable_account_id')::uuid,
    125,
    current_setting('phase2.test.source_currency'),
    -100
);
INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, credit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.receipt_journal_id')::uuid,
    current_setting('phase2.test.fx_gain_account_id')::uuid,
    5,
    'USD',
    -5
);
UPDATE journal_entries
SET status = 'Posted', posted_at = NOW()
WHERE id = current_setting('phase2.test.receipt_journal_id')::uuid;

INSERT INTO journal_lines (
    id, tenant_id, journal_entry_id, account_id, credit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.ap_bank_line_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.payment_journal_id')::uuid,
    current_setting('phase2.test.debit_account_id')::uuid,
    130,
    'USD',
    -130
);
INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, debit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.payment_journal_id')::uuid,
    current_setting('phase2.test.payable_account_id')::uuid,
    125,
    current_setting('phase2.test.source_currency'),
    100
);
INSERT INTO journal_lines (
    tenant_id, journal_entry_id, account_id, debit, transaction_currency_code, transaction_amount
)
VALUES (
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.payment_journal_id')::uuid,
    current_setting('phase2.test.fx_loss_account_id')::uuid,
    5,
    'USD',
    5
);
UPDATE journal_entries
SET status = 'Posted', posted_at = NOW()
WHERE id = current_setting('phase2.test.payment_journal_id')::uuid;

INSERT INTO ar_receipts (
    id, tenant_id, invoice_id, amount, currency_code, bank_account_id,
    settlement_amount, settlement_currency_code, settlement_fx_rate,
    invoice_settlement_fx_rate, base_amount, carrying_base_amount, journal_entry_id,
    idempotency_key, request_hash
)
VALUES (
    current_setting('phase2.test.receipt_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.ar_invoice_id')::uuid,
    100,
    current_setting('phase2.test.source_currency'),
    current_setting('phase2.test.bank_account_id')::uuid,
    130,
    'USD',
    1,
    1.30,
    130,
    125,
    current_setting('phase2.test.receipt_journal_id')::uuid,
    current_setting('phase2.test.receipt_key')::uuid,
    'phase2-ar-receipt-hash'
);
UPDATE ar_invoices
SET balance = 0, base_balance = 0, status = 'Paid'
WHERE id = current_setting('phase2.test.ar_invoice_id')::uuid;

INSERT INTO ap_payments (
    id, tenant_id, invoice_id, amount, currency_code, bank_account_id,
    settlement_amount, settlement_currency_code, settlement_fx_rate,
    invoice_settlement_fx_rate, base_amount, carrying_base_amount, journal_entry_id,
    idempotency_key, request_hash
)
VALUES (
    current_setting('phase2.test.payment_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.ap_invoice_id')::uuid,
    100,
    current_setting('phase2.test.source_currency'),
    current_setting('phase2.test.bank_account_id')::uuid,
    130,
    'USD',
    1,
    1.30,
    130,
    125,
    current_setting('phase2.test.payment_journal_id')::uuid,
    current_setting('phase2.test.payment_key')::uuid,
    'phase2-ap-payment-hash'
);
UPDATE ap_invoices
SET balance = 0, base_balance = 0, status = 'Paid'
WHERE id = current_setting('phase2.test.ap_invoice_id')::uuid;

INSERT INTO bank_reconciliations (
    id, tenant_id, bank_account_id, statement_from, statement_to, opening_balance, closing_balance
)
VALUES (
    current_setting('phase2.test.reconciliation_id')::uuid,
    current_setting('phase2.test.tenant_id')::uuid,
    current_setting('phase2.test.bank_account_id')::uuid,
    DATE '2099-02-01',
    DATE '2099-02-28',
    0,
    0
);
INSERT INTO bank_transactions (
    id, tenant_id, bank_account_id, transaction_date, amount, matched_journal_line_id,
    reconciled_at, idempotency_key, reconciliation_id
)
VALUES
    (current_setting('phase2.test.ar_transaction_id')::uuid, current_setting('phase2.test.tenant_id')::uuid,
     current_setting('phase2.test.bank_account_id')::uuid, DATE '2099-02-15', 130,
     current_setting('phase2.test.ar_bank_line_id')::uuid, NOW(),
     current_setting('phase2.test.bank_import_ar_key')::uuid,
     current_setting('phase2.test.reconciliation_id')::uuid),
    (current_setting('phase2.test.ap_transaction_id')::uuid, current_setting('phase2.test.tenant_id')::uuid,
     current_setting('phase2.test.bank_account_id')::uuid, DATE '2099-02-15', -130,
     current_setting('phase2.test.ap_bank_line_id')::uuid, NOW(),
     current_setting('phase2.test.bank_import_ap_key')::uuid,
     current_setting('phase2.test.reconciliation_id')::uuid);

UPDATE bank_reconciliations
SET status = 'Completed', completed_at = NOW(),
    completed_by_user_id = current_setting('phase2.test.actor_id')::uuid
WHERE id = current_setting('phase2.test.reconciliation_id')::uuid;

DO $$
DECLARE
    fx_gain NUMERIC;
    fx_loss NUMERIC;
    statement_net NUMERIC;
BEGIN
    SELECT SUM(credit) INTO fx_gain FROM journal_lines
    WHERE journal_entry_id = current_setting('phase2.test.receipt_journal_id')::uuid
      AND account_id = current_setting('phase2.test.fx_gain_account_id')::uuid;
    SELECT SUM(debit) INTO fx_loss FROM journal_lines
    WHERE journal_entry_id = current_setting('phase2.test.payment_journal_id')::uuid
      AND account_id = current_setting('phase2.test.fx_loss_account_id')::uuid;
    SELECT SUM(amount) INTO statement_net FROM bank_transactions
    WHERE reconciliation_id = current_setting('phase2.test.reconciliation_id')::uuid;
    IF fx_gain <> 5 OR fx_loss <> 5 OR statement_net <> 0 THEN
        RAISE EXCEPTION 'FX settlement or bank reconciliation amounts are incorrect: gain %, loss %, bank net %.',
            fx_gain, fx_loss, statement_net;
    END IF;
    BEGIN
        UPDATE ar_invoices SET total = 90
        WHERE id = current_setting('phase2.test.ar_invoice_id')::uuid;
        RAISE EXCEPTION 'Posted invoice terms were mutable.';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;
    BEGIN
        UPDATE bank_reconciliations SET closing_balance = 1
        WHERE id = current_setting('phase2.test.reconciliation_id')::uuid;
        RAISE EXCEPTION 'Completed bank reconciliation was mutable.';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;
END $$;

ROLLBACK;
