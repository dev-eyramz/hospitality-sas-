DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM tenant_finance_settings settings
        JOIN tenants tenant ON tenant.id = settings.tenant_id
        WHERE settings.base_currency_code <> UPPER(tenant.currency_code)
           OR settings.accounting_basis <> 'Accrual'
           OR settings.fiscal_year_start_month <> 1
           OR settings.fiscal_year_start_day <> 1
           OR settings.realized_fx_gain_account_id IS NOT NULL
           OR settings.realized_fx_loss_account_id IS NOT NULL
    ) THEN
        RAISE EXCEPTION 'Cannot roll back Finance migration 066: tenant Finance settings contain operator changes.';
    END IF;

    IF EXISTS (SELECT 1 FROM tenant_exchange_rates) THEN
        RAISE EXCEPTION 'Cannot roll back Finance migration 066: exchange-rate records would be lost.';
    END IF;

    IF EXISTS (
        SELECT 1
        FROM journal_entries entry
        LEFT JOIN tenant_finance_settings settings ON settings.tenant_id = entry.tenant_id
        WHERE entry.idempotency_key IS NOT NULL
           OR entry.request_hash IS NOT NULL
           OR entry.reversal_of_id IS NOT NULL
           OR (
               entry.currency_code IS NOT NULL
               AND entry.currency_code <> settings.base_currency_code
           )
    ) THEN
        RAISE EXCEPTION 'Cannot roll back Finance migration 066: journal workflow metadata or transaction currency would be lost.';
    END IF;

    IF EXISTS (
        SELECT 1
        FROM accounting_periods
        WHERE closed_by_user_id IS NOT NULL
           OR reopened_at IS NOT NULL
           OR reopened_by_user_id IS NOT NULL
           OR last_reopen_reason IS NOT NULL
    ) THEN
        RAISE EXCEPTION 'Cannot roll back Finance migration 066: accounting-period audit metadata would be lost.';
    END IF;
END $$;

DROP TRIGGER IF EXISTS trg_audit_tenant_exchange_rates ON tenant_exchange_rates;
DROP TRIGGER IF EXISTS trg_audit_tenant_finance_settings ON tenant_finance_settings;
DROP TRIGGER IF EXISTS tenants_initialize_finance_settings ON tenants;
DROP FUNCTION IF EXISTS initialize_tenant_finance_settings();
DROP TRIGGER IF EXISTS tenant_exchange_rates_prevent_approved_mutation ON tenant_exchange_rates;
DROP FUNCTION IF EXISTS prevent_approved_exchange_rate_mutation();
DROP TABLE IF EXISTS tenant_exchange_rates;
DROP TABLE IF EXISTS tenant_finance_settings;

DROP TRIGGER IF EXISTS trg_audit_journal_lines ON journal_lines;
DROP TRIGGER IF EXISTS trg_audit_journal_entries ON journal_entries;
DROP TRIGGER IF EXISTS trg_audit_chart_of_accounts ON chart_of_accounts;
DROP TRIGGER IF EXISTS trg_audit_accounting_periods ON accounting_periods;
DROP TRIGGER IF EXISTS journal_lines_prevent_posted_mutation ON journal_lines;
DROP TRIGGER IF EXISTS journal_entries_prevent_posted_mutation ON journal_entries;
DROP FUNCTION IF EXISTS prevent_posted_journal_mutation();

DROP INDEX IF EXISTS journal_entries_single_reversal_uq;
DROP INDEX IF EXISTS journal_entries_tenant_idempotency_uq;
DROP INDEX IF EXISTS chart_of_accounts_tenant_global_code_uq;

ALTER TABLE journal_entries
    DROP CONSTRAINT IF EXISTS journal_entries_idempotency_pair_check,
    DROP COLUMN IF EXISTS reversal_of_id,
    DROP COLUMN IF EXISTS currency_code,
    DROP COLUMN IF EXISTS request_hash,
    DROP COLUMN IF EXISTS idempotency_key;

ALTER TABLE accounting_periods
    DROP COLUMN IF EXISTS last_reopen_reason,
    DROP COLUMN IF EXISTS reopened_by_user_id,
    DROP COLUMN IF EXISTS reopened_at,
    DROP COLUMN IF EXISTS closed_by_user_id;
