-- =====================================================================
-- 039_order_mutation_support.sql (originally 034_order_mutation_support.sql in the phase4 branch; renumbered twice while merging)
--
-- Closes: "Update order (add/remove lines)", "Void line items",
-- "Comps / manager discounts", "Order notes / special instructions".
--
-- order_line_items.tax_amount is new and is only populated going
-- forward (OrderService.PlaceOrderAsync now stores it — previously
-- the per-line tax was computed and summed into orders.tax but
-- discarded rather than persisted per line). Lines placed before this
-- migration will read as tax_amount = 0; voiding one of those old
-- lines removes its share of the subtotal correctly but won't be able
-- to back out a tax amount it never recorded. That's a one-time gap
-- for pre-migration orders, not an ongoing one.
-- =====================================================================

ALTER TABLE order_line_items ADD COLUMN tax_amount NUMERIC(12,2) NOT NULL DEFAULT 0;
ALTER TABLE order_line_items ADD COLUMN is_voided BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE order_line_items ADD COLUMN voided_at TIMESTAMPTZ;
ALTER TABLE order_line_items ADD COLUMN void_reason TEXT;

ALTER TABLE orders ADD COLUMN notes TEXT;
ALTER TABLE orders ADD COLUMN discount_amount NUMERIC(12,2) NOT NULL DEFAULT 0;
ALTER TABLE orders ADD COLUMN discount_reason TEXT;
ALTER TABLE orders ADD COLUMN comped_by_staff_id UUID REFERENCES staff_members(id);
ALTER TABLE orders ADD COLUMN comped_at TIMESTAMPTZ;
