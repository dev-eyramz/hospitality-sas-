ALTER TABLE tenant_payment_accounts
    ADD COLUMN IF NOT EXISTS collection_available_balance NUMERIC(14,2),
    ADD COLUMN IF NOT EXISTS payout_available_balance NUMERIC(14,2);

CREATE TABLE tenant_payment_account_mappings (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL UNIQUE REFERENCES tenants(id) ON DELETE CASCADE,
    collection_asset_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    collection_counter_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    payout_asset_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    payout_counter_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    refund_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    provider_fee_expense_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_payment_account_mappings_distinct_clearing_accounts
        CHECK (collection_asset_account_id <> payout_asset_account_id)
);

ALTER TABLE tenant_payment_account_mappings ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_payment_account_mappings FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON tenant_payment_account_mappings
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_payment_account_mappings
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_payment_account_mappings
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON tenant_payment_account_mappings
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_payment_account_mappings TO app_user;

CREATE FUNCTION assert_tenant_payment_account_mapping()
RETURNS TRIGGER AS $$
DECLARE
    account RECORD;
BEGIN
    FOR account IN
        SELECT mapped.mapping_role, chart.account_type, chart.normal_balance,
               chart.tenant_id, chart.venue_id, chart.is_active
        FROM (VALUES
            (NEW.collection_asset_account_id, 'collection_asset'),
            (NEW.collection_counter_account_id, 'collection_counter'),
            (NEW.payout_asset_account_id, 'payout_asset'),
            (NEW.payout_counter_account_id, 'payout_counter'),
            (NEW.refund_account_id, 'refund'),
            (NEW.provider_fee_expense_account_id, 'provider_fee')
        ) AS mapped(account_id, mapping_role)
        LEFT JOIN chart_of_accounts chart ON chart.id = mapped.account_id
    LOOP
        IF account.tenant_id IS DISTINCT FROM NEW.tenant_id
            OR account.venue_id IS NOT NULL
            OR account.is_active IS DISTINCT FROM TRUE THEN
            RAISE EXCEPTION 'Payment mappings must reference active tenant-wide chart accounts';
        END IF;

        IF (account.mapping_role IN ('collection_asset', 'payout_asset')
                AND (account.account_type <> 'Asset' OR account.normal_balance <> 'Debit'))
            OR (account.mapping_role = 'collection_counter'
                AND NOT ((account.account_type = 'Asset' AND account.normal_balance = 'Debit')
                    OR (account.account_type IN ('Liability', 'Revenue') AND account.normal_balance = 'Credit')))
            OR (account.mapping_role = 'payout_counter'
                AND NOT ((account.account_type = 'Expense' AND account.normal_balance = 'Debit')
                    OR (account.account_type = 'Liability' AND account.normal_balance = 'Credit')))
            OR (account.mapping_role = 'refund'
                AND NOT ((account.account_type = 'Expense' AND account.normal_balance = 'Debit')
                    OR (account.account_type = 'Revenue' AND account.normal_balance = 'Credit')))
            OR (account.mapping_role = 'provider_fee'
                AND (account.account_type <> 'Expense' OR account.normal_balance <> 'Debit')) THEN
            RAISE EXCEPTION 'Payment mapping chart accounts have an incompatible type or normal balance';
        END IF;
    END LOOP;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER payment_account_mappings_valid_accounts
    BEFORE INSERT OR UPDATE ON tenant_payment_account_mappings
    FOR EACH ROW EXECUTE FUNCTION assert_tenant_payment_account_mapping();

CREATE TRIGGER trg_audit_tenant_payment_account_mappings
    AFTER INSERT OR UPDATE OR DELETE ON tenant_payment_account_mappings
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
