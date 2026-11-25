ALTER TABLE platform_billing_config
    DROP CONSTRAINT IF EXISTS ck_platform_billing_config_entitlement_ui_mode,
    DROP CONSTRAINT IF EXISTS ck_platform_billing_config_usage_billing_mode,
    DROP COLUMN IF EXISTS strict_module_entitlement_enforcement,
    DROP COLUMN IF EXISTS entitlement_ui_mode,
    DROP COLUMN IF EXISTS usage_billing_mode,
    DROP COLUMN IF EXISTS public_storefront_bypass;
