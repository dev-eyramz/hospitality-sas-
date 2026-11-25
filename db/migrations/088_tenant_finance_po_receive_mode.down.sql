ALTER TABLE tenant_finance_settings
    DROP CONSTRAINT IF EXISTS tenant_finance_settings_po_receive_finance_mode_chk;

ALTER TABLE tenant_finance_settings
    DROP COLUMN IF EXISTS purchase_order_receive_finance_mode;
