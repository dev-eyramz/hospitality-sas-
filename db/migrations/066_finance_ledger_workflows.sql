DO $$
DECLARE
    duplicate_tenant UUID;
    duplicate_code TEXT;
BEGIN
    SELECT tenant_id, code INTO duplicate_tenant, duplicate_code
    FROM chart_of_accounts
    WHERE venue_id IS NULL
    GROUP BY tenant_id, code
    HAVING COUNT(*) > 1
    LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'Cannot add tenant-wide account code uniqueness: tenant % has duplicate account code %.', duplicate_tenant, duplicate_code;
    END IF;
END $$;

ALTER TABLE accounting_periods
    ADD COLUMN closed_by_user_id UUID,
    ADD COLUMN reopened_at TIMESTAMPTZ,
    ADD COLUMN reopened_by_user_id UUID,
    ADD COLUMN last_reopen_reason TEXT;

ALTER TABLE journal_entries
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD COLUMN currency_code TEXT REFERENCES iso_currencies(code),
    ADD COLUMN reversal_of_id UUID REFERENCES journal_entries(id);

ALTER TABLE journal_entries
    ADD CONSTRAINT journal_entries_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL));

DO $$
DECLARE
    invalid_tenant UUID;
BEGIN
    SELECT t.id INTO invalid_tenant
    FROM tenants t
    LEFT JOIN iso_currencies c ON c.code = UPPER(t.currency_code)
    WHERE c.code IS NULL
    LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'Cannot initialize Finance settings: tenant % has an unsupported currency_code.', invalid_tenant;
    END IF;
END $$;

CREATE TABLE tenant_finance_settings (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL UNIQUE REFERENCES tenants(id) ON DELETE CASCADE,
    base_currency_code TEXT NOT NULL REFERENCES iso_currencies(code),
    accounting_basis TEXT NOT NULL DEFAULT 'Accrual'
        CHECK (accounting_basis IN ('Accrual', 'Cash')),
    fiscal_year_start_month SMALLINT NOT NULL DEFAULT 1
        CHECK (fiscal_year_start_month BETWEEN 1 AND 12),
    fiscal_year_start_day SMALLINT NOT NULL DEFAULT 1
        CHECK (
            fiscal_year_start_day BETWEEN 1 AND
            CASE
                WHEN fiscal_year_start_month = 2 THEN 29
                WHEN fiscal_year_start_month IN (4, 6, 9, 11) THEN 30
                ELSE 31
            END
        ),
    realized_fx_gain_account_id UUID REFERENCES chart_of_accounts(id),
    realized_fx_loss_account_id UUID REFERENCES chart_of_accounts(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE FUNCTION initialize_tenant_finance_settings()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
BEGIN
    INSERT INTO tenant_finance_settings (tenant_id, base_currency_code)
    VALUES (NEW.id, UPPER(NEW.currency_code))
    ON CONFLICT (tenant_id) DO NOTHING;
    RETURN NEW;
END;
$$;

CREATE TRIGGER tenants_initialize_finance_settings
AFTER INSERT ON tenants
FOR EACH ROW EXECUTE FUNCTION initialize_tenant_finance_settings();

INSERT INTO tenant_finance_settings (tenant_id, base_currency_code)
SELECT id, UPPER(currency_code)
FROM tenants
ON CONFLICT (tenant_id) DO NOTHING;

UPDATE journal_entries AS entry
SET currency_code = settings.base_currency_code
FROM tenant_finance_settings AS settings
WHERE settings.tenant_id = entry.tenant_id
  AND entry.currency_code IS NULL;

CREATE TABLE tenant_exchange_rates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    source_currency_code TEXT NOT NULL REFERENCES iso_currencies(code),
    target_currency_code TEXT NOT NULL REFERENCES iso_currencies(code),
    rate NUMERIC(18, 8) NOT NULL CHECK (rate > 0),
    effective_from DATE NOT NULL,
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Approved', 'Rejected')),
    rate_source TEXT NOT NULL DEFAULT 'Manual',
    created_by_user_id UUID NOT NULL,
    reviewed_by_user_id UUID,
    reviewed_at TIMESTAMPTZ,
    review_note TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (source_currency_code <> target_currency_code),
    CHECK (
        (status = 'Draft' AND reviewed_by_user_id IS NULL AND reviewed_at IS NULL)
        OR (status IN ('Approved', 'Rejected') AND reviewed_by_user_id IS NOT NULL AND reviewed_at IS NOT NULL)
    )
);

CREATE UNIQUE INDEX tenant_exchange_rates_approved_effective_date_uq
    ON tenant_exchange_rates (tenant_id, source_currency_code, target_currency_code, effective_from)
    WHERE status = 'Approved';

CREATE INDEX tenant_exchange_rates_lookup_idx
    ON tenant_exchange_rates (tenant_id, source_currency_code, target_currency_code, effective_from DESC)
    WHERE status = 'Approved';

CREATE FUNCTION prevent_approved_exchange_rate_mutation()
RETURNS TRIGGER AS $$
BEGIN
    IF OLD.status = 'Approved' THEN
        RAISE EXCEPTION 'Approved exchange rates are immutable; create a new effective-dated rate.'
            USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER tenant_exchange_rates_prevent_approved_mutation
BEFORE UPDATE OR DELETE ON tenant_exchange_rates
FOR EACH ROW EXECUTE FUNCTION prevent_approved_exchange_rate_mutation();

ALTER TABLE tenant_finance_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_finance_settings FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_finance_settings_isolation ON tenant_finance_settings
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

ALTER TABLE tenant_exchange_rates ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_exchange_rates FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_exchange_rates_isolation ON tenant_exchange_rates
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_finance_settings, tenant_exchange_rates TO app_user;

CREATE TRIGGER trg_audit_tenant_finance_settings
AFTER INSERT OR UPDATE OR DELETE ON tenant_finance_settings
FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE TRIGGER trg_audit_tenant_exchange_rates
AFTER INSERT OR UPDATE OR DELETE ON tenant_exchange_rates
FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE UNIQUE INDEX chart_of_accounts_tenant_global_code_uq
    ON chart_of_accounts (tenant_id, code)
    WHERE venue_id IS NULL;

CREATE UNIQUE INDEX journal_entries_tenant_idempotency_uq
    ON journal_entries (tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE UNIQUE INDEX journal_entries_single_reversal_uq
    ON journal_entries (tenant_id, reversal_of_id)
    WHERE reversal_of_id IS NOT NULL;

CREATE FUNCTION prevent_posted_journal_mutation()
RETURNS TRIGGER AS $$
DECLARE
    entry_status TEXT;
BEGIN
    IF TG_TABLE_NAME = 'journal_entries' THEN
        IF TG_OP = 'DELETE' AND OLD.status = 'Posted' THEN
            RAISE EXCEPTION 'Posted journal entries cannot be deleted; create a reversal entry.'
                USING ERRCODE = '23514';
        END IF;
        IF TG_OP = 'UPDATE' AND OLD.status = 'Posted' THEN
            RAISE EXCEPTION 'Posted journal entries are immutable; create a reversal entry.'
                USING ERRCODE = '23514';
        END IF;
        IF TG_OP = 'DELETE' THEN
            RETURN OLD;
        END IF;
        RETURN NEW;
    END IF;

    SELECT status INTO entry_status
    FROM journal_entries
    WHERE id = OLD.journal_entry_id;

    IF entry_status = 'Posted' THEN
        RAISE EXCEPTION 'Lines on a posted journal entry are immutable; create a reversal entry.'
            USING ERRCODE = '23514';
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER journal_entries_prevent_posted_mutation
BEFORE UPDATE OR DELETE ON journal_entries
FOR EACH ROW EXECUTE FUNCTION prevent_posted_journal_mutation();

CREATE TRIGGER journal_lines_prevent_posted_mutation
BEFORE UPDATE OR DELETE ON journal_lines
FOR EACH ROW EXECUTE FUNCTION prevent_posted_journal_mutation();

CREATE TRIGGER trg_audit_accounting_periods
AFTER INSERT OR UPDATE OR DELETE ON accounting_periods
FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE TRIGGER trg_audit_chart_of_accounts
AFTER INSERT OR UPDATE OR DELETE ON chart_of_accounts
FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE TRIGGER trg_audit_journal_entries
AFTER INSERT OR UPDATE OR DELETE ON journal_entries
FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE TRIGGER trg_audit_journal_lines
AFTER INSERT OR UPDATE OR DELETE ON journal_lines
FOR EACH ROW EXECUTE FUNCTION write_audit_log();
