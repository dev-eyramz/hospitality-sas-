ALTER TABLE payroll_runs
    ADD COLUMN currency_code TEXT,
    ADD COLUMN base_currency_code TEXT,
    ADD COLUMN accrual_fx_rate NUMERIC(18, 8),
    ADD COLUMN accrual_fx_rate_id UUID REFERENCES tenant_exchange_rates(id) ON DELETE RESTRICT,
    ADD COLUMN accrued_net_payable_base_amount NUMERIC(19, 4),
    ADD COLUMN payment_date DATE,
    ADD COLUMN payment_fx_rate NUMERIC(18, 8),
    ADD COLUMN payment_fx_rate_id UUID REFERENCES tenant_exchange_rates(id) ON DELETE RESTRICT,
    ADD COLUMN payment_fx_difference_base_amount NUMERIC(19, 4);

UPDATE payroll_runs run
SET currency_code = COALESCE(
        (SELECT MIN(line.currency_code)
         FROM payroll_line_items line
         WHERE line.payroll_run_id = run.id
           AND line.currency_code IS NOT NULL),
        tenant.currency_code),
    base_currency_code = COALESCE(finance.base_currency_code, tenant.currency_code)
FROM tenants tenant
LEFT JOIN tenant_finance_settings finance ON finance.tenant_id = tenant.id
WHERE tenant.id = run.tenant_id;

UPDATE payroll_runs
SET accrual_fx_rate = 1
WHERE currency_code = base_currency_code;

UPDATE payroll_runs run
SET accrued_net_payable_base_amount = totals.net_pay
FROM (
    SELECT payroll_run_id, COALESCE(SUM(net_pay), 0)::NUMERIC(19, 4) AS net_pay
    FROM payroll_line_items
    GROUP BY payroll_run_id
) totals
WHERE totals.payroll_run_id = run.id
  AND run.currency_code = run.base_currency_code;

UPDATE payroll_runs
SET payment_date = paid_at::DATE,
    payment_fx_rate = 1,
    payment_fx_difference_base_amount = 0
WHERE status = 'Paid'
  AND currency_code = base_currency_code;

ALTER TABLE payroll_runs
    ALTER COLUMN currency_code SET NOT NULL,
    ALTER COLUMN base_currency_code SET NOT NULL,
    ADD CONSTRAINT payroll_runs_currency_code_length
        CHECK (char_length(currency_code) = 3 AND char_length(base_currency_code) = 3);

ALTER TABLE payroll_runs
    DROP CONSTRAINT IF EXISTS payroll_runs_tenant_id_period_start_period_end_key;

CREATE UNIQUE INDEX uq_payroll_runs_tenant_period_currency
    ON payroll_runs (tenant_id, period_start, period_end, currency_code);

CREATE FUNCTION assert_payroll_run_fx_rate_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.currency_code = NEW.base_currency_code THEN
        IF NEW.accrual_fx_rate IS DISTINCT FROM 1 OR NEW.accrual_fx_rate_id IS NOT NULL THEN
            RAISE EXCEPTION 'Payroll runs in the Finance base currency must use a rate of one and no exchange-rate record.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF NEW.accrual_fx_rate IS NULL OR NEW.accrual_fx_rate_id IS NULL THEN
        RAISE EXCEPTION 'Foreign-currency payroll requires an approved period-end exchange-rate snapshot.'
            USING ERRCODE = '23514';
    END IF;

    IF NEW.accrual_fx_rate_id IS NOT NULL AND NOT EXISTS (
        SELECT 1
        FROM tenant_exchange_rates rate
        WHERE rate.id = NEW.accrual_fx_rate_id
          AND rate.tenant_id = NEW.tenant_id
          AND rate.source_currency_code = NEW.currency_code
          AND rate.target_currency_code = NEW.base_currency_code
          AND rate.effective_from <= NEW.period_end
          AND rate.rate = NEW.accrual_fx_rate
          AND rate.status = 'Approved'
    ) THEN
        RAISE EXCEPTION 'Payroll accrual exchange rate must be approved, effective, and tenant-scoped.'
            USING ERRCODE = '23514';
    END IF;

    IF NEW.payment_date IS NULL THEN
        IF NEW.payment_fx_rate IS NOT NULL OR NEW.payment_fx_rate_id IS NOT NULL OR
           NEW.payment_fx_difference_base_amount IS NOT NULL THEN
            RAISE EXCEPTION 'Payroll payment exchange-rate fields require a payment date.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF NEW.currency_code = NEW.base_currency_code THEN
        IF NEW.payment_fx_rate IS DISTINCT FROM 1 OR NEW.payment_fx_rate_id IS NOT NULL THEN
            RAISE EXCEPTION 'Base-currency payroll payments must use a rate of one and no exchange-rate record.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF NEW.payment_fx_rate IS NULL OR NEW.payment_fx_rate_id IS NULL THEN
        RAISE EXCEPTION 'Foreign-currency payroll payments require an approved payment-date exchange-rate snapshot.'
            USING ERRCODE = '23514';
    END IF;

    IF NEW.payment_fx_rate_id IS NOT NULL AND NOT EXISTS (
        SELECT 1
        FROM tenant_exchange_rates rate
        WHERE rate.id = NEW.payment_fx_rate_id
          AND rate.tenant_id = NEW.tenant_id
          AND rate.source_currency_code = NEW.currency_code
          AND rate.target_currency_code = NEW.base_currency_code
          AND rate.effective_from <= NEW.payment_date
          AND rate.rate = NEW.payment_fx_rate
          AND rate.status = 'Approved'
    ) THEN
        RAISE EXCEPTION 'Payroll payment exchange rate must be approved, effective, and tenant-scoped.'
            USING ERRCODE = '23514';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER payroll_runs_fx_rate_tenant
    BEFORE INSERT OR UPDATE OF tenant_id, currency_code, base_currency_code, period_end,
        accrual_fx_rate_id, payment_date, payment_fx_rate_id
    ON payroll_runs
    FOR EACH ROW EXECUTE FUNCTION assert_payroll_run_fx_rate_tenant();
