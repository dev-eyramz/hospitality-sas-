ALTER TABLE storefront_settings
    ADD COLUMN page_builder jsonb;

ALTER TABLE storefront_settings
    ADD CONSTRAINT storefront_settings_page_builder_check
        CHECK (
            page_builder IS NULL
            OR (jsonb_typeof(page_builder) = 'object'
                AND octet_length(page_builder::text) <= 100000)
        );
