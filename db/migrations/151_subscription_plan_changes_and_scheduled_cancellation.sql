ALTER TABLE tenant_subscriptions
    ADD COLUMN IF NOT EXISTS cancel_at_period_end BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS pending_plan_id UUID,
    ADD COLUMN IF NOT EXISTS pending_billing_cycle TEXT;

ALTER TABLE tenant_subscriptions
    DROP CONSTRAINT IF EXISTS ck_tenant_subscriptions_pending_billing_cycle,
    DROP CONSTRAINT IF EXISTS ck_tenant_subscriptions_pending_plan_cycle,
    DROP CONSTRAINT IF EXISTS fk_tenant_subscriptions_pending_plan;

ALTER TABLE tenant_subscriptions
    ADD CONSTRAINT ck_tenant_subscriptions_pending_billing_cycle
        CHECK (pending_billing_cycle IS NULL OR pending_billing_cycle IN ('monthly', 'annual')),
    ADD CONSTRAINT ck_tenant_subscriptions_pending_plan_cycle
        CHECK (pending_plan_id IS NULL OR pending_billing_cycle IS NOT NULL),
    ADD CONSTRAINT fk_tenant_subscriptions_pending_plan
        FOREIGN KEY (pending_plan_id) REFERENCES platform_subscription_plans(id) ON DELETE RESTRICT;
