-- 053_platform_billing_and_subscriptions.sql
-- Platform subscription billing: plans, tenant subscriptions, and
-- the platform's own Eganow payment config for collecting subscription
-- fees from tenants.

-- =========================================================================
-- 1. Platform subscription plans
-- =========================================================================
-- Defines what plans are available and how much they cost.
-- The platform admin manages these. Tenants pick a plan when subscribing.
-- Null prices mean the platform admin has not configured that billing cycle yet.
CREATE TABLE IF NOT EXISTS platform_subscription_plans (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    plan_key TEXT NOT NULL UNIQUE,        -- 'starter', 'professional', 'enterprise'
    display_name TEXT NOT NULL,
    description TEXT,
    monthly_price NUMERIC(12,2),
    annual_price NUMERIC(12,2),           -- nullable: null = annual not offered
    currency TEXT NOT NULL DEFAULT 'GHS',
    max_venues INT,                       -- null = unlimited
    max_staff INT,                        -- null = unlimited
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    sort_order INT NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- =========================================================================
-- 2. Tenant subscriptions
-- =========================================================================
-- Each tenant has at most one active subscription. Tracks the plan,
-- billing cycle, payment status, and next renewal date.
CREATE TABLE IF NOT EXISTS tenant_subscriptions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    plan_id UUID NOT NULL REFERENCES platform_subscription_plans(id),
    status TEXT NOT NULL DEFAULT 'pending',  -- pending, active, past_due, cancelled, expired
    billing_cycle TEXT NOT NULL DEFAULT 'monthly', -- monthly, annual
    amount NUMERIC(12,2) NOT NULL,
    currency TEXT NOT NULL DEFAULT 'GHS',
    current_period_start TIMESTAMPTZ NOT NULL,
    current_period_end TIMESTAMPTZ NOT NULL,
    cancelled_at TIMESTAMPTZ,
    -- Payment tracking
    last_payment_at TIMESTAMPTZ,
    last_payment_reference TEXT,
    next_payment_attempt TIMESTAMPTZ,
    -- Tenant's payment info for subscription charges
    tenant_payment_method TEXT,           -- 'mobile_money', 'card', etc.
    tenant_payment_phone TEXT,            -- phone for mobile money charges
    tenant_payment_network TEXT,          -- 'MTN', 'VODAFONE', 'TIGO'
    -- Metadata
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    -- Only one active subscription per tenant at a time
    CONSTRAINT uq_tenant_subscriptions_active UNIQUE (tenant_id)
);

CREATE INDEX IF NOT EXISTS idx_tenant_subscriptions_status
    ON tenant_subscriptions (status);
CREATE INDEX IF NOT EXISTS idx_tenant_subscriptions_period_end
    ON tenant_subscriptions (current_period_end)
    WHERE status = 'active';

-- =========================================================================
-- 3. Platform subscription invoices
-- =========================================================================
-- Record of each charge attempt for audit/billing history.
CREATE TABLE IF NOT EXISTS platform_subscription_invoices (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    subscription_id UUID NOT NULL REFERENCES tenant_subscriptions(id) ON DELETE CASCADE,
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    amount NUMERIC(12,2) NOT NULL,
    currency TEXT NOT NULL DEFAULT 'GHS',
    status TEXT NOT NULL DEFAULT 'pending',  -- pending, paid, failed, refunded
    payment_reference TEXT,                  -- Eganow transaction reference
    payment_method TEXT,
    payment_phone TEXT,
    failure_reason TEXT,
    due_date TIMESTAMPTZ NOT NULL,
    paid_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_sub_invoices_subscription
    ON platform_subscription_invoices (subscription_id);
CREATE INDEX IF NOT EXISTS idx_sub_invoices_tenant
    ON platform_subscription_invoices (tenant_id);
CREATE INDEX IF NOT EXISTS idx_sub_invoices_status
    ON platform_subscription_invoices (status);

-- =========================================================================
-- 4. Platform Eganow config
-- =========================================================================
-- The platform owner's Eganow credentials for collecting subscription
-- payments. This is separate from tenant payment gateway configs.
-- Only one active config at a time (singleton).
CREATE TABLE IF NOT EXISTS platform_billing_config (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    config_key TEXT NOT NULL UNIQUE DEFAULT 'eganow_platform',
    provider TEXT NOT NULL DEFAULT 'eganow',
    api_username TEXT NOT NULL,
    api_password TEXT NOT NULL,
    merchant_code TEXT NOT NULL,           -- Eganow merchant/x-Auth code
    webhook_url TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- =========================================================================
-- 5. Seed default subscription plans
-- =========================================================================
INSERT INTO platform_subscription_plans (plan_key, display_name, description, monthly_price, annual_price, max_venues, max_staff, sort_order) VALUES
    ('starter', 'Starter', 'Perfect for small restaurants getting started', NULL, NULL, 1, 10, 1),
    ('professional', 'Professional', 'For growing restaurants with multiple locations', NULL, NULL, 5, 50, 2),
    ('enterprise', 'Enterprise', 'For large restaurant chains with unlimited needs', NULL, NULL, NULL, NULL, 3)
ON CONFLICT (plan_key) DO NOTHING;

-- =========================================================================
-- 6. Permissions
-- =========================================================================
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_subscription_plans TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_subscriptions TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_subscription_invoices TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON platform_billing_config TO app_user;
