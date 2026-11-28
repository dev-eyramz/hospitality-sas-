DROP TABLE IF EXISTS catalog_import_batches;

ALTER TABLE storefront_settings
    DROP COLUMN IF EXISTS privacy_policy,
    DROP COLUMN IF EXISTS terms_and_conditions,
    DROP COLUMN IF EXISTS shop_name;

DROP INDEX IF EXISTS uq_menu_items_venue_sku;
ALTER TABLE menu_items DROP COLUMN IF EXISTS sku;

DROP INDEX IF EXISTS uq_inventory_items_venue_sku;
ALTER TABLE inventory_items DROP COLUMN IF EXISTS sku;
