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

ROLLBACK;
