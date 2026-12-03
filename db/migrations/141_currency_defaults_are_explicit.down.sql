ALTER TABLE entity_invoices ALTER COLUMN currency SET DEFAULT 'GHS';
ALTER TABLE credit_ledger ALTER COLUMN currency SET DEFAULT 'GHS';
ALTER TABLE contract_meal_plans ALTER COLUMN active_days
    SET DEFAULT 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY';
ALTER TABLE contract_meal_plans ALTER COLUMN cutoff_hours_before SET DEFAULT 14;
ALTER TABLE contract_meal_plans ALTER COLUMN currency SET DEFAULT 'GHS';
ALTER TABLE contract_entities ALTER COLUMN active_days
    SET DEFAULT 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY';
ALTER TABLE contract_entities ALTER COLUMN cutoff_hours_before SET DEFAULT 14;
ALTER TABLE contract_entities ALTER COLUMN currency SET DEFAULT 'GHS';
ALTER TABLE platform_subscription_plans ALTER COLUMN currency SET DEFAULT 'GHS';
ALTER TABLE payments ALTER COLUMN currency SET DEFAULT 'usd';
ALTER TABLE tenants ALTER COLUMN timezone SET DEFAULT 'UTC';
ALTER TABLE tenants ALTER COLUMN currency_code SET DEFAULT 'USD';
