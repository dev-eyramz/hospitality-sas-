ALTER TABLE platform_subscription_plans
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_discount_value,
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_discount_type,
    DROP COLUMN IF EXISTS discount_value,
    DROP COLUMN IF EXISTS discount_type;
