ALTER TABLE inventory_items
    ADD COLUMN sku TEXT CHECK (sku IS NULL OR char_length(sku) BETWEEN 1 AND 100);
CREATE UNIQUE INDEX uq_inventory_items_venue_sku
    ON inventory_items (tenant_id, venue_id, lower(sku))
    WHERE sku IS NOT NULL;

ALTER TABLE menu_items
    ADD COLUMN sku TEXT CHECK (sku IS NULL OR char_length(sku) BETWEEN 1 AND 100);
CREATE UNIQUE INDEX uq_menu_items_venue_sku
    ON menu_items (tenant_id, venue_id, lower(sku))
    WHERE sku IS NOT NULL;

ALTER TABLE storefront_settings
    ADD COLUMN shop_name TEXT CHECK (shop_name IS NULL OR char_length(shop_name) BETWEEN 1 AND 120),
    ADD COLUMN terms_and_conditions TEXT CHECK (terms_and_conditions IS NULL OR char_length(terms_and_conditions) <= 12000),
    ADD COLUMN privacy_policy TEXT CHECK (privacy_policy IS NULL OR char_length(privacy_policy) <= 12000);

CREATE TABLE catalog_import_batches (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID,
    import_type TEXT NOT NULL CHECK (import_type IN (
        'inventory_items', 'inventory_categories', 'menu_categories', 'menu_items',
        'contract_meal_plans', 'meal_plan_schedules'
    )),
    file_name TEXT NOT NULL CHECK (char_length(file_name) BETWEEN 1 AND 200),
    status TEXT NOT NULL DEFAULT 'preview' CHECK (status IN ('preview', 'applied')),
    rows_json JSONB NOT NULL,
    preview_json JSONB NOT NULL,
    total_rows INTEGER NOT NULL CHECK (total_rows >= 0),
    valid_rows INTEGER NOT NULL CHECK (valid_rows >= 0),
    error_rows INTEGER NOT NULL CHECK (error_rows >= 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    applied_at TIMESTAMPTZ,
    CONSTRAINT fk_catalog_import_batch_venue
        FOREIGN KEY (tenant_id, venue_id)
        REFERENCES venues (tenant_id, id)
        ON DELETE CASCADE
);

CREATE INDEX idx_catalog_import_batches_tenant_created
    ON catalog_import_batches (tenant_id, created_at DESC);

ALTER TABLE catalog_import_batches ENABLE ROW LEVEL SECURITY;
ALTER TABLE catalog_import_batches FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON catalog_import_batches
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON catalog_import_batches
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON catalog_import_batches
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON catalog_import_batches
    FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON catalog_import_batches TO app_user;
