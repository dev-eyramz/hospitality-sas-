ALTER TABLE storefront_settings
    DROP COLUMN IF EXISTS product_hover_effect,
    DROP COLUMN IF EXISTS wallpaper_url;

ALTER TABLE storefront_settings
    DROP CONSTRAINT IF EXISTS storefront_settings_wallpaper_url_check,
    DROP CONSTRAINT IF EXISTS storefront_settings_logo_url_check,
    ADD CONSTRAINT storefront_settings_logo_url_check
        CHECK (logo_url IS NULL OR (logo_url ~ '^https://[^[:space:]]+$' AND char_length(logo_url) <= 500));
