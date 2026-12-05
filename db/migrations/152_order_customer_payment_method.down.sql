ALTER TABLE orders
    DROP CONSTRAINT IF EXISTS ck_orders_payment_method,
    DROP COLUMN IF EXISTS payment_method;
