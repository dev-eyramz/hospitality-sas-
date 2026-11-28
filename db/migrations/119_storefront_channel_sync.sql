-- Paid Storefront add-on for reviewed catalog publishing to external sales channels.

INSERT INTO platform_modules (
    module_key, display_name, description, category, is_addon,
    default_monthly_price, default_annual_price, currency, sort_order, metadata
)
VALUES (
    'storefront_channel_sync',
    'Storefront Sales Channels',
    'Review and publish storefront menu catalog updates to connected sales channels',
    'digital',
    TRUE,
    NULL,
    NULL,
    'GHS',
    165,
    '{"requires_module":"storefront_online_ordering","bundle_fit":["digital","online"]}'
)
ON CONFLICT (module_key) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    category = EXCLUDED.category,
    is_addon = EXCLUDED.is_addon,
    sort_order = EXCLUDED.sort_order,
    metadata = EXCLUDED.metadata,
    updated_at = NOW();

INSERT INTO platform_bundle_modules (bundle_id, module_id, included_by_default)
SELECT b.id, m.id, FALSE
FROM platform_bundles b
CROSS JOIN platform_modules m
WHERE m.module_key = 'storefront_channel_sync'
ON CONFLICT (bundle_id, module_id) DO UPDATE
SET included_by_default = FALSE;

ALTER TABLE menu_items
    ADD CONSTRAINT uq_menu_items_tenant_id UNIQUE (tenant_id, id);
ALTER TABLE venues
    ADD CONSTRAINT uq_venues_tenant_id UNIQUE (tenant_id, id);

CREATE TABLE storefront_channel_connections (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL,
    provider TEXT NOT NULL CHECK (provider IN ('meta', 'jumia', 'bolt_food', 'uber_eats')),
    external_account_id TEXT NOT NULL,
    protected_access_token TEXT NOT NULL,
    webhook_secret_hash TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_storefront_channel_connection UNIQUE (tenant_id, venue_id, provider),
    CONSTRAINT uq_storefront_channel_connection_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT fk_storefront_channel_connection_venue
        FOREIGN KEY (tenant_id, venue_id)
        REFERENCES venues (tenant_id, id)
        ON DELETE CASCADE
);

CREATE TABLE storefront_channel_change_reviews (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    connection_id UUID NOT NULL,
    menu_item_id UUID NOT NULL,
    operation TEXT NOT NULL CHECK (operation IN ('upsert', 'delete')),
    snapshot_json JSONB NOT NULL,
    status TEXT NOT NULL DEFAULT 'pending_review'
        CHECK (status IN ('pending_review', 'rejected', 'syncing', 'synced', 'failed')),
    last_error TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reviewed_at TIMESTAMPTZ,
    synced_at TIMESTAMPTZ,
    CONSTRAINT fk_storefront_channel_review_connection
        FOREIGN KEY (tenant_id, connection_id)
        REFERENCES storefront_channel_connections (tenant_id, id)
        ON DELETE CASCADE,
    CONSTRAINT fk_storefront_channel_review_menu_item
        FOREIGN KEY (tenant_id, menu_item_id)
        REFERENCES menu_items (tenant_id, id)
        ON DELETE CASCADE
);

CREATE UNIQUE INDEX uq_storefront_channel_review_pending_item
    ON storefront_channel_change_reviews (connection_id, menu_item_id)
    WHERE status = 'pending_review';
CREATE INDEX idx_storefront_channel_reviews_tenant_status
    ON storefront_channel_change_reviews (tenant_id, status, created_at DESC);

CREATE TABLE storefront_channel_item_mappings (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    connection_id UUID NOT NULL,
    menu_item_id UUID NOT NULL,
    remote_product_id TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_storefront_channel_item_mapping UNIQUE (tenant_id, connection_id, menu_item_id),
    CONSTRAINT uq_storefront_channel_remote_product UNIQUE (tenant_id, connection_id, remote_product_id),
    CONSTRAINT fk_storefront_channel_mapping_connection
        FOREIGN KEY (tenant_id, connection_id)
        REFERENCES storefront_channel_connections (tenant_id, id)
        ON DELETE CASCADE,
    CONSTRAINT fk_storefront_channel_mapping_menu_item
        FOREIGN KEY (tenant_id, menu_item_id)
        REFERENCES menu_items (tenant_id, id)
        ON DELETE CASCADE
);

ALTER TABLE storefront_channel_connections ENABLE ROW LEVEL SECURITY;
ALTER TABLE storefront_channel_connections FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON storefront_channel_connections
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON storefront_channel_connections
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON storefront_channel_connections
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON storefront_channel_connections
    FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON storefront_channel_connections TO app_user;

ALTER TABLE storefront_channel_change_reviews ENABLE ROW LEVEL SECURITY;
ALTER TABLE storefront_channel_change_reviews FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON storefront_channel_change_reviews
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON storefront_channel_change_reviews
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON storefront_channel_change_reviews
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON storefront_channel_change_reviews
    FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON storefront_channel_change_reviews TO app_user;

ALTER TABLE storefront_channel_item_mappings ENABLE ROW LEVEL SECURITY;
ALTER TABLE storefront_channel_item_mappings FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON storefront_channel_item_mappings
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON storefront_channel_item_mappings
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON storefront_channel_item_mappings
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON storefront_channel_item_mappings
    FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON storefront_channel_item_mappings TO app_user;
