ALTER TABLE payroll_runs
    ADD COLUMN journal_entry_id UUID REFERENCES journal_entries(id) ON DELETE RESTRICT,
    ADD COLUMN payment_journal_entry_id UUID REFERENCES journal_entries(id) ON DELETE RESTRICT;

ALTER TABLE payroll_payslips
    ADD COLUMN pdf_content BYTEA,
    ADD COLUMN pdf_sha256 TEXT;

DROP TRIGGER trg_audit_payroll_payslips ON payroll_payslips;

CREATE FUNCTION write_payroll_payslip_audit_log()
RETURNS TRIGGER AS $$
DECLARE
    actor_user UUID;
    actor_ip INET;
BEGIN
    BEGIN
        actor_user := NULLIF(current_setting('app.current_user_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN
        actor_user := NULL;
    END;
    BEGIN
        actor_ip := NULLIF(current_setting('app.current_ip', TRUE), '')::INET;
    EXCEPTION WHEN OTHERS THEN
        actor_ip := NULL;
    END;

    IF TG_OP = 'DELETE' THEN
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, old_data)
        VALUES (OLD.tenant_id, TG_TABLE_NAME, OLD.id, TG_OP, actor_user, actor_ip,
                to_jsonb(OLD) - 'pdf_content');
        RETURN OLD;
    ELSIF TG_OP = 'UPDATE' THEN
        INSERT INTO audit_logs
            (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, old_data, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, TG_OP, actor_user, actor_ip,
                to_jsonb(OLD) - 'pdf_content', to_jsonb(NEW) - 'pdf_content');
        RETURN NEW;
    END IF;

    INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, new_data)
    VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, TG_OP, actor_user, actor_ip,
            to_jsonb(NEW) - 'pdf_content');
    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE TRIGGER trg_audit_payroll_payslips
    AFTER INSERT OR UPDATE OR DELETE ON payroll_payslips
    FOR EACH ROW EXECUTE FUNCTION write_payroll_payslip_audit_log();

CREATE TABLE payroll_account_mappings (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL UNIQUE REFERENCES tenants(id) ON DELETE CASCADE,
    wage_expense_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    employer_contribution_expense_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    employee_tax_payable_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    employee_deduction_payable_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    net_payable_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    payment_asset_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE payroll_account_mappings ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_account_mappings FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON payroll_account_mappings
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON payroll_account_mappings
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON payroll_account_mappings
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON payroll_account_mappings
    FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON payroll_account_mappings TO app_user;

CREATE FUNCTION assert_payroll_account_mapping()
RETURNS TRIGGER AS $$
DECLARE
    account RECORD;
BEGIN
    FOR account IN
        SELECT mapping.account_id, mapping.account_type, mapping.normal_balance
        FROM (VALUES
            (NEW.wage_expense_account_id, 'Expense', 'Debit'),
            (NEW.employer_contribution_expense_account_id, 'Expense', 'Debit'),
            (NEW.employee_tax_payable_account_id, 'Liability', 'Credit'),
            (NEW.employee_deduction_payable_account_id, 'Liability', 'Credit'),
            (NEW.net_payable_account_id, 'Liability', 'Credit'),
            (NEW.payment_asset_account_id, 'Asset', 'Debit')
        ) AS mapping(account_id, account_type, normal_balance)
    LOOP
        IF NOT EXISTS (
            SELECT 1 FROM chart_of_accounts chart
             WHERE chart.id = account.account_id
               AND chart.tenant_id = NEW.tenant_id
               AND chart.account_type = account.account_type
               AND chart.normal_balance = account.normal_balance
               AND chart.is_active
        ) THEN
            RAISE EXCEPTION 'Payroll account mapping requires active tenant accounts with the required account types and normal balances.'
                USING ERRCODE = '23514';
        END IF;
    END LOOP;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER payroll_account_mappings_valid_accounts
    BEFORE INSERT OR UPDATE ON payroll_account_mappings
    FOR EACH ROW EXECUTE FUNCTION assert_payroll_account_mapping();

CREATE FUNCTION assert_payroll_run_journal_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF (NEW.journal_entry_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM journal_entries entry
         WHERE entry.id = NEW.journal_entry_id AND entry.tenant_id = NEW.tenant_id
    )) OR (NEW.payment_journal_entry_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM journal_entries entry
         WHERE entry.id = NEW.payment_journal_entry_id AND entry.tenant_id = NEW.tenant_id
    )) THEN
        RAISE EXCEPTION 'Payroll journals must belong to the same tenant as the payroll run.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER payroll_runs_journal_tenant
    BEFORE INSERT OR UPDATE OF tenant_id, journal_entry_id, payment_journal_entry_id ON payroll_runs
    FOR EACH ROW EXECUTE FUNCTION assert_payroll_run_journal_tenant();

CREATE TRIGGER trg_audit_payroll_account_mappings
    AFTER INSERT OR UPDATE OR DELETE ON payroll_account_mappings
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
