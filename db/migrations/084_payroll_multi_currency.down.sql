DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM payroll_runs
        GROUP BY tenant_id, period_start, period_end
        HAVING COUNT(*) > 1
    ) THEN
        RAISE EXCEPTION 'Cannot roll back multi-currency payroll while multiple currency runs exist for the same period.';
    END IF;
END;
$$;

DROP TRIGGER IF EXISTS payroll_runs_fx_rate_tenant ON payroll_runs;
DROP FUNCTION IF EXISTS assert_payroll_run_fx_rate_tenant();

DROP INDEX IF EXISTS uq_payroll_runs_tenant_period_currency;
ALTER TABLE payroll_runs
    ADD CONSTRAINT payroll_runs_tenant_id_period_start_period_end_key
        UNIQUE (tenant_id, period_start, period_end);

ALTER TABLE payroll_runs
    DROP CONSTRAINT IF EXISTS payroll_runs_currency_code_length,
    DROP COLUMN IF EXISTS payment_fx_difference_base_amount,
    DROP COLUMN IF EXISTS payment_fx_rate_id,
    DROP COLUMN IF EXISTS payment_fx_rate,
    DROP COLUMN IF EXISTS payment_date,
    DROP COLUMN IF EXISTS accrued_net_payable_base_amount,
    DROP COLUMN IF EXISTS accrual_fx_rate_id,
    DROP COLUMN IF EXISTS accrual_fx_rate,
    DROP COLUMN IF EXISTS base_currency_code,
    DROP COLUMN IF EXISTS currency_code;
