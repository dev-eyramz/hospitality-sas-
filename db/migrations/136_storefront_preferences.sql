ALTER TABLE storefront_settings
    ADD COLUMN storefront_slug text,
    ADD COLUMN banner_image_url text,
    ADD COLUMN header_content text,
    ADD COLUMN footer_content text,
    ADD COLUMN product_transition text NOT NULL DEFAULT 'smooth';

ALTER TABLE storefront_settings
    ADD CONSTRAINT storefront_settings_storefront_slug_check
        CHECK (
            storefront_slug IS NULL
            OR (char_length(storefront_slug) BETWEEN 1 AND 80
                AND storefront_slug ~ '^[a-z0-9]+(-[a-z0-9]+)*$')
        ),
    ADD CONSTRAINT storefront_settings_banner_image_url_check
        CHECK (
            banner_image_url IS NULL
            OR (char_length(banner_image_url) <= 500
                AND (banner_image_url ~ '^https://[^[:space:]]+$'
                     OR (banner_image_url ~ '^/[^/]'
                         AND banner_image_url !~ '[[:space:]]'
                         AND position(chr(92) in banner_image_url) = 0)))
        ),
    ADD CONSTRAINT storefront_settings_header_content_check
        CHECK (header_content IS NULL OR char_length(header_content) <= 1000),
    ADD CONSTRAINT storefront_settings_footer_content_check
        CHECK (footer_content IS NULL OR char_length(footer_content) <= 4000),
    ADD CONSTRAINT storefront_settings_product_transition_check
        CHECK (product_transition IN ('none', 'fast', 'smooth', 'slow'));

ALTER TABLE storefront_settings
    DROP CONSTRAINT IF EXISTS storefront_settings_product_hover_effect_check,
    ADD CONSTRAINT storefront_settings_product_hover_effect_check
        CHECK (product_hover_effect IN ('none', 'lift', 'reveal', 'scale', 'glow'));
