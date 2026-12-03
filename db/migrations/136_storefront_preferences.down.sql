ALTER TABLE storefront_settings
    DROP CONSTRAINT IF EXISTS storefront_settings_storefront_slug_check,
    DROP CONSTRAINT IF EXISTS storefront_settings_banner_image_url_check,
    DROP CONSTRAINT IF EXISTS storefront_settings_header_content_check,
    DROP CONSTRAINT IF EXISTS storefront_settings_footer_content_check,
    DROP CONSTRAINT IF EXISTS storefront_settings_product_transition_check,
    DROP CONSTRAINT IF EXISTS storefront_settings_product_hover_effect_check,
    ADD CONSTRAINT storefront_settings_product_hover_effect_check
        CHECK (product_hover_effect IN ('none', 'lift', 'reveal')),
    DROP COLUMN IF EXISTS storefront_slug,
    DROP COLUMN IF EXISTS banner_image_url,
    DROP COLUMN IF EXISTS header_content,
    DROP COLUMN IF EXISTS footer_content,
    DROP COLUMN IF EXISTS product_transition;
