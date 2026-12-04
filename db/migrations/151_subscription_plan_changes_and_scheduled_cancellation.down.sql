ALTER TABLE tenant_subscriptions
    DROP CONSTRAINT IF EXISTS fk_tenant_subscriptions_pending_plan,
    DROP CONSTRAINT IF EXISTS ck_tenant_subscriptions_pending_plan_cycle,
    DROP CONSTRAINT IF EXISTS ck_tenant_subscriptions_pending_billing_cycle,
    DROP COLUMN IF EXISTS pending_billing_cycle,
    DROP COLUMN IF EXISTS pending_plan_id,
    DROP COLUMN IF EXISTS cancel_at_period_end;
