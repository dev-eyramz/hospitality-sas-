ALTER TABLE platform_subscription_plans
    ADD COLUMN IF NOT EXISTS discount_type TEXT NOT NULL DEFAULT 'none',
    ADD COLUMN IF NOT EXISTS discount_value NUMERIC(12,2);

ALTER TABLE platform_subscription_plans
    ADD CONSTRAINT ck_platform_subscription_plans_discount_type
    CHECK (discount_type IN ('none', 'percentage', 'fixed'));

ALTER TABLE platform_subscription_plans
    ADD CONSTRAINT ck_platform_subscription_plans_discount_value
    CHECK (
        (discount_type = 'none' AND discount_value IS NULL)
        OR (
            discount_type = 'percentage'
            AND discount_value IS NOT NULL
            AND discount_value BETWEEN 0 AND 100
        )
        OR (
            discount_type = 'fixed'
            AND discount_value IS NOT NULL
            AND discount_value >= 0
            AND discount_value <= monthly_price
            AND (annual_price IS NULL OR discount_value <= annual_price)
        )
    );
