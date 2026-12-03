ALTER TABLE storefront_settings
    DROP CONSTRAINT IF EXISTS storefront_settings_page_builder_check,
    DROP COLUMN IF EXISTS page_builder;
