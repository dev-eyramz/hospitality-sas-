-- Preserve the recipe used when each order line consumed stock so voids
-- and cancellations restore the original ingredient quantities.
ALTER TABLE order_line_items
    ADD COLUMN IF NOT EXISTS recipe_snapshot JSONB;
