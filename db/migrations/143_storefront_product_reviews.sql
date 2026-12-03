CREATE TABLE storefront_product_reviews (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    menu_item_id UUID NOT NULL,
    customer_account_id UUID NOT NULL,
    rating INTEGER NOT NULL CHECK (rating BETWEEN 1 AND 5),
    comment TEXT CHECK (comment IS NULL OR char_length(comment) <= 2000),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_storefront_product_review_customer
        UNIQUE (tenant_id, menu_item_id, customer_account_id),
    CONSTRAINT fk_storefront_product_review_menu_item
        FOREIGN KEY (tenant_id, menu_item_id)
        REFERENCES menu_items (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_storefront_product_review_customer
        FOREIGN KEY (tenant_id, customer_account_id)
        REFERENCES customer_accounts (tenant_id, id) ON DELETE CASCADE
);

CREATE INDEX idx_storefront_product_reviews_item_created
    ON storefront_product_reviews (tenant_id, menu_item_id, created_at DESC);

ALTER TABLE storefront_product_reviews ENABLE ROW LEVEL SECURITY;
ALTER TABLE storefront_product_reviews FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON storefront_product_reviews
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON storefront_product_reviews
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON storefront_product_reviews
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON storefront_product_reviews
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON storefront_product_reviews TO app_user;
