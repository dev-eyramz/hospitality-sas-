ALTER TABLE user_account_job_roles
    ADD CONSTRAINT user_account_job_roles_role_key_check
    CHECK (
        job_role IN (
            'GeneralStaff', 'FrontDesk', 'Housekeeping', 'Finance', 'PayrollHr',
            'RestaurantOperations', 'KitchenManager', 'KitchenStaff',
            'InventoryPurchasing', 'Server', 'Host', 'Bartender', 'Cashier'
        )
        OR job_role ~ '^custom:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
    );
