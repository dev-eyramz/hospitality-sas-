ALTER TABLE tenant_payment_accounts
    ADD COLUMN settlement_admin_approved BOOLEAN NOT NULL DEFAULT FALSE;

COMMENT ON COLUMN tenant_payment_accounts.settlement_admin_approved IS
    'Only Platform Admin-approved destination and settlement settings may trigger automatic collection settlement.';
