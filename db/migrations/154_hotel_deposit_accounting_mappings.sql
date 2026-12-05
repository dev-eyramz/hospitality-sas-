CREATE TABLE hotel_deposit_accounting_mappings (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    asset_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    deposit_liability_charge_code_id UUID NOT NULL REFERENCES hotel_charge_codes(id) ON DELETE RESTRICT,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, venue_id)
);

CREATE FUNCTION assert_hotel_deposit_accounting_mapping()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM venues venue
        WHERE venue.id = NEW.venue_id AND venue.tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Hotel deposit accounting venue must belong to the same tenant.';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM chart_of_accounts account
        WHERE account.id = NEW.asset_account_id
          AND account.tenant_id = NEW.tenant_id
          AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
          AND account.is_active
          AND account.account_type = 'Asset'
          AND account.normal_balance = 'Debit'
    ) THEN
        RAISE EXCEPTION 'Hotel deposit clearing account must be an active debit-normal Asset account for the selected tenant and venue.';
    END IF;

    IF NOT EXISTS (
        SELECT 1
        FROM hotel_charge_codes code
        JOIN chart_of_accounts account ON account.id = code.gl_account_id
        WHERE code.id = NEW.deposit_liability_charge_code_id
          AND code.tenant_id = NEW.tenant_id
          AND code.venue_id = NEW.venue_id
          AND code.category = 'DepositLiability'
          AND code.is_active
          AND account.tenant_id = NEW.tenant_id
          AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
          AND account.is_active
          AND account.account_type = 'Liability'
          AND account.normal_balance = 'Credit'
    ) THEN
        RAISE EXCEPTION 'Hotel deposit charge code must map to an active credit-normal Liability account for the selected tenant and venue.';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_deposit_accounting_mappings_valid_accounts
    BEFORE INSERT OR UPDATE ON hotel_deposit_accounting_mappings
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_deposit_accounting_mapping();

CREATE TRIGGER trg_audit_hotel_deposit_accounting_mappings
    AFTER INSERT OR UPDATE OR DELETE ON hotel_deposit_accounting_mappings
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

ALTER TABLE hotel_deposit_accounting_mappings ENABLE ROW LEVEL SECURITY;
ALTER TABLE hotel_deposit_accounting_mappings FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON hotel_deposit_accounting_mappings
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON hotel_deposit_accounting_mappings
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON hotel_deposit_accounting_mappings
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON hotel_deposit_accounting_mappings
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON hotel_deposit_accounting_mappings TO app_user;
