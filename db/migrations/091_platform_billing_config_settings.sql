-- 091_platform_billing_config_settings.sql
-- Add platform billing/entitlement policy settings.

ALTER TABLE platform_billing_config
    ADD COLUMN IF NOT EXISTS strict_module_entitlement_enforcement BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS entitlement_ui_mode TEXT NOT NULL DEFAULT 'hide',
    ADD COLUMN IF NOT EXISTS usage_billing_mode TEXT NOT NULL DEFAULT 'tracked_only',
    ADD COLUMN IF NOT EXISTS public_storefront_bypass BOOLEAN NOT NULL DEFAULT TRUE;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'ck_platform_billing_config_entitlement_ui_mode'
    ) THEN
        ALTER TABLE platform_billing_config
            ADD CONSTRAINT ck_platform_billing_config_entitlement_ui_mode
            CHECK (entitlement_ui_mode IN ('hide', 'lock'));
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'ck_platform_billing_config_usage_billing_mode'
    ) THEN
        ALTER TABLE platform_billing_config
            ADD CONSTRAINT ck_platform_billing_config_usage_billing_mode
            CHECK (usage_billing_mode IN ('tracked_only', 'bill_overage'));
    END IF;
END $$;
