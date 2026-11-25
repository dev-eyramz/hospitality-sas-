ALTER TABLE tenant_finance_settings
    ADD COLUMN IF NOT EXISTS purchase_order_receive_finance_mode TEXT NOT NULL DEFAULT 'Manual';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conname = 'tenant_finance_settings_po_receive_finance_mode_chk'
    ) THEN
        ALTER TABLE tenant_finance_settings
            ADD CONSTRAINT tenant_finance_settings_po_receive_finance_mode_chk
            CHECK (purchase_order_receive_finance_mode IN ('Manual', 'AutoDraftAp'));
    END IF;
END $$;
