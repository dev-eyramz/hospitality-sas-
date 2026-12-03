-- Existing values are preserved. New tenant, payment, platform-plan,
-- and meal-contract records must use an explicitly configured currency.
ALTER TABLE tenants ALTER COLUMN currency_code DROP DEFAULT;
ALTER TABLE tenants ALTER COLUMN timezone DROP DEFAULT;
ALTER TABLE payments ALTER COLUMN currency DROP DEFAULT;
ALTER TABLE platform_subscription_plans ALTER COLUMN currency DROP DEFAULT;
ALTER TABLE contract_entities ALTER COLUMN currency DROP DEFAULT;
ALTER TABLE contract_entities ALTER COLUMN cutoff_hours_before DROP DEFAULT;
ALTER TABLE contract_entities ALTER COLUMN active_days DROP DEFAULT;
ALTER TABLE contract_meal_plans ALTER COLUMN currency DROP DEFAULT;
ALTER TABLE contract_meal_plans ALTER COLUMN cutoff_hours_before DROP DEFAULT;
ALTER TABLE contract_meal_plans ALTER COLUMN active_days DROP DEFAULT;
ALTER TABLE credit_ledger ALTER COLUMN currency DROP DEFAULT;
ALTER TABLE entity_invoices ALTER COLUMN currency DROP DEFAULT;
