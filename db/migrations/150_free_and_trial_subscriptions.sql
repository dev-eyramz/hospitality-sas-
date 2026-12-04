ALTER TABLE platform_subscription_plans
    ADD COLUMN IF NOT EXISTS plan_type TEXT NOT NULL DEFAULT 'paid',
    ADD COLUMN IF NOT EXISTS trial_days INT;

ALTER TABLE platform_subscription_plans
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_plan_type,
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_trial_days,
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_free_prices;

ALTER TABLE platform_subscription_plans
    ADD CONSTRAINT ck_platform_subscription_plans_plan_type
        CHECK (plan_type IN ('paid', 'free')),
    ADD CONSTRAINT ck_platform_subscription_plans_trial_days
        CHECK (trial_days IS NULL OR trial_days BETWEEN 1 AND 365),
    ADD CONSTRAINT ck_platform_subscription_plans_free_prices
        CHECK (
            plan_type <> 'free'
            OR ((monthly_price IS NULL OR monthly_price = 0)
                AND (annual_price IS NULL OR annual_price = 0))
        );

ALTER TABLE tenant_subscriptions
    ADD COLUMN IF NOT EXISTS trial_started_at TIMESTAMPTZ;

DROP INDEX IF EXISTS uq_tenant_subscriptions_current;
CREATE UNIQUE INDEX uq_tenant_subscriptions_current
    ON tenant_subscriptions (tenant_id)
    WHERE status IN ('active', 'pending', 'trialing');
