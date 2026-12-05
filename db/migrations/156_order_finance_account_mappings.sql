ALTER TABLE tenant_payment_account_mappings
    ADD COLUMN sales_revenue_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN sales_tax_liability_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN tips_payable_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN sales_discount_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN inventory_asset_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN cost_of_goods_sold_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN cash_tender_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN bank_tender_account_id uuid REFERENCES chart_of_accounts(id) ON DELETE RESTRICT;

CREATE OR REPLACE FUNCTION assert_tenant_payment_account_mapping()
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

    FOR account IN
        SELECT mapped.mapping_role, chart.account_type, chart.normal_balance,
               chart.tenant_id, chart.venue_id, chart.is_active
        FROM (VALUES
            (NEW.sales_revenue_account_id, 'sales_revenue'),
            (NEW.sales_tax_liability_account_id, 'sales_tax_liability'),
            (NEW.tips_payable_account_id, 'tips_payable'),
            (NEW.sales_discount_account_id, 'sales_discount'),
            (NEW.inventory_asset_account_id, 'inventory_asset'),
            (NEW.cost_of_goods_sold_account_id, 'cost_of_goods_sold'),
            (NEW.cash_tender_account_id, 'cash_tender'),
            (NEW.bank_tender_account_id, 'bank_tender')
        ) AS mapped(account_id, mapping_role)
        LEFT JOIN chart_of_accounts chart ON chart.id = mapped.account_id
        WHERE mapped.account_id IS NOT NULL
    LOOP
        IF account.tenant_id IS DISTINCT FROM NEW.tenant_id
            OR account.venue_id IS NOT NULL
            OR account.is_active IS DISTINCT FROM TRUE THEN
            RAISE EXCEPTION 'Order finance mappings must reference active tenant-wide chart accounts';
        END IF;

        IF (account.mapping_role IN ('sales_revenue', 'sales_discount')
                AND (account.account_type <> 'Revenue' OR account.normal_balance <> 'Credit'))
            OR (account.mapping_role IN ('sales_tax_liability', 'tips_payable')
                AND (account.account_type <> 'Liability' OR account.normal_balance <> 'Credit'))
            OR (account.mapping_role IN ('inventory_asset', 'cash_tender', 'bank_tender')
                AND (account.account_type <> 'Asset' OR account.normal_balance <> 'Debit'))
            OR (account.mapping_role = 'cost_of_goods_sold'
                AND (account.account_type <> 'Expense' OR account.normal_balance <> 'Debit')) THEN
            RAISE EXCEPTION 'Order finance mapping accounts have an incompatible type or normal balance';
        END IF;
    END LOOP;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
