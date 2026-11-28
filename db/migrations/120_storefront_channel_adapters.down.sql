DROP TABLE IF EXISTS storefront_channel_inbound_orders;

DROP INDEX IF EXISTS uq_orders_tenant_external_channel_order;
ALTER TABLE orders
    DROP CONSTRAINT IF EXISTS ck_orders_external_channel_provider,
    DROP CONSTRAINT IF EXISTS ck_orders_external_channel_pair,
    DROP COLUMN IF EXISTS external_order_id,
    DROP COLUMN IF EXISTS external_channel;

REVOKE SELECT (id, tenant_id, provider, is_active, webhook_secret_hash)
    ON storefront_channel_connections FROM app_worker;

ALTER TABLE storefront_channel_change_reviews
    DROP CONSTRAINT storefront_channel_change_reviews_status_check;
ALTER TABLE storefront_channel_change_reviews
    ADD CONSTRAINT storefront_channel_change_reviews_status_check
        CHECK (status IN ('pending_review', 'rejected', 'syncing', 'synced', 'failed'));
