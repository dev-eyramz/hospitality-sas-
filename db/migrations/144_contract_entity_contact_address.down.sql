CREATE TABLE meal_booking_finance_settings (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL UNIQUE REFERENCES tenants(id) ON DELETE CASCADE,
    collection_account_id uuid REFERENCES chart_of_accounts(id),
    prepaid_liability_account_id uuid REFERENCES chart_of_accounts(id),
    receivable_account_id uuid REFERENCES chart_of_accounts(id),
    meal_revenue_account_id uuid REFERENCES chart_of_accounts(id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);
ALTER TABLE meal_booking_finance_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE meal_booking_finance_settings FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_meal_booking_finance_settings ON meal_booking_finance_settings
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON meal_booking_finance_settings TO app_user;

ALTER TABLE credit_ledger DROP COLUMN payment_due_at;
ALTER TABLE contract_entities
    DROP CONSTRAINT ck_contract_entity_pay_as_you_eat_collection_days,
    DROP COLUMN pay_as_you_eat_collection_days,
    DROP COLUMN contact_address;
