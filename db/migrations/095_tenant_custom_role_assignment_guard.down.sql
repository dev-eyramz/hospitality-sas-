DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM user_account_job_roles WHERE job_role LIKE 'custom:%'
    ) THEN
        RAISE EXCEPTION 'Cannot remove custom-role assignment support while custom roles are assigned.';
    END IF;
END $$;

ALTER TABLE user_account_job_roles
    DROP CONSTRAINT IF EXISTS user_account_job_roles_role_key_check;

ALTER TABLE user_account_job_roles
    ADD CONSTRAINT user_account_job_roles_job_role_check
    CHECK (job_role IN (
        'GeneralStaff', 'FrontDesk', 'Housekeeping', 'Finance', 'PayrollHr',
        'RestaurantOperations', 'KitchenManager', 'KitchenStaff',
        'InventoryPurchasing', 'Server', 'Host', 'Bartender', 'Cashier'
    ));
