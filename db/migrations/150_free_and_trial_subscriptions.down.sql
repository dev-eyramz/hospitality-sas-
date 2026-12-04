DROP INDEX IF EXISTS uq_tenant_subscriptions_current;
CREATE UNIQUE INDEX uq_tenant_subscriptions_current
    ON tenant_subscriptions (tenant_id)
    WHERE status IN ('active', 'pending');

ALTER TABLE tenant_subscriptions
    DROP COLUMN IF EXISTS trial_started_at;

ALTER TABLE platform_subscription_plans
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_free_prices,
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_trial_days,
    DROP CONSTRAINT IF EXISTS ck_platform_subscription_plans_plan_type,
    DROP COLUMN IF EXISTS trial_days,
    DROP COLUMN IF EXISTS plan_type;
