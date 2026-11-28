CREATE TABLE customer_message_campaigns (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    subject TEXT NOT NULL DEFAULT '',
    body TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Queued'
        CHECK (status IN ('Queued', 'Processing', 'Completed', 'PartiallyFailed', 'Failed')),
    created_by_user_account_id UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ,
    UNIQUE (tenant_id, id)
);

CREATE TABLE customer_message_deliveries (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    campaign_id UUID NOT NULL,
    channel TEXT NOT NULL CHECK (channel IN ('Email', 'Sms')),
    recipient_type TEXT NOT NULL CHECK (recipient_type IN ('Crm', 'Storefront')),
    recipient_id UUID NOT NULL,
    recipient_name TEXT NOT NULL,
    destination TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Sending', 'Sent', 'Failed')),
    attempt_count INTEGER NOT NULL DEFAULT 0,
    last_error TEXT,
    sent_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT fk_customer_message_deliveries_campaign
        FOREIGN KEY (tenant_id, campaign_id)
        REFERENCES customer_message_campaigns (tenant_id, id) ON DELETE CASCADE,
    UNIQUE (campaign_id, channel, destination)
);

CREATE INDEX idx_customer_message_campaigns_tenant_created
    ON customer_message_campaigns (tenant_id, created_at DESC);
CREATE INDEX idx_customer_message_deliveries_campaign_status
    ON customer_message_deliveries (tenant_id, campaign_id, status);

ALTER TABLE customer_message_campaigns ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_message_campaigns FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_customer_message_campaigns ON customer_message_campaigns
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

ALTER TABLE customer_message_deliveries ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_message_deliveries FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_customer_message_deliveries ON customer_message_deliveries
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE ON customer_message_campaigns TO app_user;
GRANT SELECT, INSERT, UPDATE ON customer_message_deliveries TO app_user;
GRANT SELECT ON customer_message_campaigns TO app_worker;
GRANT SELECT, UPDATE ON customer_message_deliveries TO app_worker;
