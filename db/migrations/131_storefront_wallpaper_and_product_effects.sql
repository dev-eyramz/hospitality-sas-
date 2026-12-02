ALTER TABLE storefront_settings
    ADD COLUMN wallpaper_url text,
    ADD COLUMN product_hover_effect text NOT NULL DEFAULT 'lift'
        CHECK (product_hover_effect IN ('none', 'lift', 'reveal'));

ALTER TABLE storefront_settings
    DROP CONSTRAINT IF EXISTS storefront_settings_logo_url_check,
    ADD CONSTRAINT storefront_settings_logo_url_check
        CHECK (
            logo_url IS NULL
            OR (char_length(logo_url) <= 500
                AND (logo_url ~ '^https://[^[:space:]]+$'
                     OR (logo_url ~ '^/[^/]'
                         AND logo_url !~ '[[:space:]]'
                         AND position(chr(92) in logo_url) = 0)))
        ),
    ADD CONSTRAINT storefront_settings_wallpaper_url_check
        CHECK (
            wallpaper_url IS NULL
            OR (char_length(wallpaper_url) <= 500
                AND (wallpaper_url ~ '^https://[^[:space:]]+$'
                     OR (wallpaper_url ~ '^/[^/]'
                         AND wallpaper_url !~ '[[:space:]]'
                         AND position(chr(92) in wallpaper_url) = 0)))
        );
