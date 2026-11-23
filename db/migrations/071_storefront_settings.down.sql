DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM storefront_settings) THEN
        RAISE EXCEPTION 'Cannot roll back migration 071: tenant storefront settings would be lost.';
    END IF;
END $$;

DROP TABLE IF EXISTS storefront_settings;
