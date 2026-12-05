ALTER TABLE orders
    ADD COLUMN payment_method TEXT,
    ADD CONSTRAINT ck_orders_payment_method
        CHECK (payment_method IS NULL OR payment_method IN ('cash', 'mobile_money', 'card'));
