ALTER TABLE tenant_subscriptions
    ADD COLUMN auto_renew BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX idx_tenant_subscriptions_due_auto_renewal
    ON tenant_subscriptions (next_payment_attempt)
    WHERE auto_renew AND status = 'active';

ALTER TABLE platform_subscription_invoices
    ADD COLUMN gateway_config_id UUID REFERENCES tenant_payment_gateway_configs(id) ON DELETE SET NULL,
    ADD COLUMN provider_reference TEXT;
