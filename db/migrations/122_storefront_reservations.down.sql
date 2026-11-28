DROP INDEX IF EXISTS idx_reservations_tenant_customer_time;

ALTER TABLE reservations
    DROP CONSTRAINT IF EXISTS fk_reservations_customer_account_tenant,
    DROP COLUMN IF EXISTS customer_account_id;

ALTER TABLE customer_accounts
    DROP CONSTRAINT IF EXISTS uq_customer_accounts_tenant_id_id;
