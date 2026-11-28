ALTER TABLE storefront_channel_change_reviews
    DROP CONSTRAINT storefront_channel_change_reviews_status_check;
ALTER TABLE storefront_channel_change_reviews
    ADD CONSTRAINT storefront_channel_change_reviews_status_check
        CHECK (status IN ('pending_review', 'queued', 'rejected', 'syncing', 'synced', 'failed'));

GRANT SELECT (id, tenant_id, provider, is_active, webhook_secret_hash)
    ON storefront_channel_connections TO app_worker;

ALTER TABLE orders
    ADD COLUMN external_channel TEXT,
    ADD COLUMN external_order_id TEXT,
    ADD CONSTRAINT ck_orders_external_channel_pair
        CHECK ((external_channel IS NULL) = (external_order_id IS NULL)),
    ADD CONSTRAINT ck_orders_external_channel_provider
        CHECK (external_channel IS NULL OR external_channel IN ('meta', 'jumia', 'bolt_food', 'uber_eats'));

CREATE UNIQUE INDEX uq_orders_tenant_external_channel_order
    ON orders (tenant_id, venue_id, external_channel, external_order_id)
    WHERE external_channel IS NOT NULL AND external_order_id IS NOT NULL;

CREATE TABLE storefront_channel_inbound_orders (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    connection_id UUID NOT NULL,
    external_order_id TEXT NOT NULL,
    payload_json JSONB NOT NULL,
    status TEXT NOT NULL DEFAULT 'received'
        CHECK (status IN ('received', 'processing', 'imported', 'failed')),
    local_order_id UUID,
    last_error TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    processed_at TIMESTAMPTZ,
    CONSTRAINT fk_storefront_channel_inbound_order_connection
        FOREIGN KEY (tenant_id, connection_id)
        REFERENCES storefront_channel_connections (tenant_id, id)
        ON DELETE CASCADE,
    CONSTRAINT uq_storefront_channel_inbound_order
        UNIQUE (tenant_id, connection_id, external_order_id)
);

CREATE INDEX idx_storefront_channel_inbound_orders_tenant_status
    ON storefront_channel_inbound_orders (tenant_id, status, created_at DESC);

ALTER TABLE storefront_channel_inbound_orders ENABLE ROW LEVEL SECURITY;
ALTER TABLE storefront_channel_inbound_orders FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON storefront_channel_inbound_orders
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON storefront_channel_inbound_orders
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON storefront_channel_inbound_orders
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON storefront_channel_inbound_orders
    FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON storefront_channel_inbound_orders TO app_user;
