DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM customer_recurring_order_templates) THEN
        RAISE EXCEPTION 'Cannot roll back migration 067: storefront order templates would be lost.';
    END IF;
    IF EXISTS (SELECT 1 FROM orders WHERE customer_account_id IS NOT NULL) THEN
        RAISE EXCEPTION 'Cannot roll back migration 067: customer order attribution would be lost.';
    END IF;
END $$;

DROP TRIGGER IF EXISTS trg_recurring_templates_refs_same_tenant ON customer_recurring_order_templates;
DROP FUNCTION IF EXISTS assert_recurring_template_refs_same_tenant();
DROP TABLE IF EXISTS customer_recurring_order_templates;
DROP TRIGGER IF EXISTS trg_orders_customer_account_tenant_check ON orders;
DROP FUNCTION IF EXISTS assert_order_customer_account_same_tenant();
DROP INDEX IF EXISTS idx_orders_customer_account;
ALTER TABLE orders DROP COLUMN IF EXISTS customer_account_id;
