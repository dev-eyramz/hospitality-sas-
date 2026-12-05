ALTER TABLE tenant_payment_account_mappings
    ADD COLUMN reservation_deposit_liability_account_id uuid
        REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN gift_card_liability_account_id uuid
        REFERENCES chart_of_accounts(id) ON DELETE RESTRICT;

CREATE FUNCTION assert_tenant_payment_stored_value_accounts()
RETURNS TRIGGER AS $$
DECLARE
    account RECORD;
BEGIN
    FOR account IN
        SELECT mapped.mapping_role, chart.account_type, chart.normal_balance,
               chart.tenant_id, chart.venue_id, chart.is_active
        FROM (VALUES
            (NEW.reservation_deposit_liability_account_id, 'reservation_deposit'),
            (NEW.gift_card_liability_account_id, 'gift_card_liability')
        ) AS mapped(account_id, mapping_role)
        LEFT JOIN chart_of_accounts chart ON chart.id = mapped.account_id
        WHERE mapped.account_id IS NOT NULL
    LOOP
        IF account.tenant_id IS DISTINCT FROM NEW.tenant_id
            OR account.venue_id IS NOT NULL
            OR account.is_active IS DISTINCT FROM TRUE THEN
            RAISE EXCEPTION 'Stored-value mappings must reference active tenant-wide chart accounts';
        END IF;

        IF account.account_type <> 'Liability' OR account.normal_balance <> 'Credit' THEN
            RAISE EXCEPTION 'Stored-value mappings must use liability accounts with credit normal balance';
        END IF;
    END LOOP;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER tenant_payment_account_mappings_stored_value_accounts_valid
    BEFORE INSERT OR UPDATE ON tenant_payment_account_mappings
    FOR EACH ROW EXECUTE FUNCTION assert_tenant_payment_stored_value_accounts();

ALTER TABLE booking_payment_attempts
    ADD COLUMN journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT,
    ADD COLUMN refund_journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT,
    ADD COLUMN no_show_fee_journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT;

ALTER TABLE gift_card_transactions
    ADD COLUMN journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT,
    ADD COLUMN payment_method text;
