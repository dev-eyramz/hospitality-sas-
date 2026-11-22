-- =====================================================================
-- 041_order_splits.sql (originally 036_order_splits.sql in the phase4 branch; renumbered twice while merging)
--
-- Closes "Order splitting (split check)". A split is a sub-check of an
-- order that can be paid independently — order_splits carries its own
-- Subtotal/Tax/Total/PaymentStatus, financially independent rows, not
-- a view over the parent order. order_split_line_allocations is only
-- populated for an ITEMIZED split (assigning specific line item
-- quantities to specific splits); an EVEN split has no allocation rows
-- at all — it divides the order's totals by N with no claim about
-- which guest ordered what.
--
-- payments.order_split_id is nullable and additive: a payment against
-- the whole order (existing behavior) leaves it NULL; a payment
-- against one split sets it. Nothing about the existing NULL-FK
-- payment flow changes.
-- =====================================================================

CREATE TABLE order_splits (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id         UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_id          UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    label             TEXT NOT NULL,
    subtotal          NUMERIC(12,2) NOT NULL,
    tax               NUMERIC(12,2) NOT NULL,
    tip_amount        NUMERIC(12,2) NOT NULL DEFAULT 0,
    total             NUMERIC(12,2) NOT NULL,
    payment_status    TEXT NOT NULL DEFAULT 'Unpaid'
                          CHECK (payment_status IN ('Unpaid','Paid','Refunded')),
    created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_order_splits_order ON order_splits (order_id);

ALTER TABLE order_splits ENABLE ROW LEVEL SECURITY;
ALTER TABLE order_splits FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON order_splits
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON order_splits
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON order_splits
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON order_splits
    FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TABLE order_split_line_allocations (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id             UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_split_id        UUID NOT NULL REFERENCES order_splits(id) ON DELETE CASCADE,
    order_line_item_id    UUID NOT NULL REFERENCES order_line_items(id) ON DELETE CASCADE,
    quantity_allocated    INT NOT NULL CHECK (quantity_allocated > 0)
);

CREATE INDEX idx_split_allocations_split ON order_split_line_allocations (order_split_id);
CREATE INDEX idx_split_allocations_line ON order_split_line_allocations (order_line_item_id);

ALTER TABLE order_split_line_allocations ENABLE ROW LEVEL SECURITY;
ALTER TABLE order_split_line_allocations FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON order_split_line_allocations
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON order_split_line_allocations
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON order_split_line_allocations
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON order_split_line_allocations
    FOR DELETE USING (tenant_id = current_tenant_id());

ALTER TABLE payments ADD COLUMN order_split_id UUID REFERENCES order_splits(id);
