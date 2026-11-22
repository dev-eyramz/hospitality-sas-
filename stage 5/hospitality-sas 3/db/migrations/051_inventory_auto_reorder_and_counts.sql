-- =====================================================================
-- 051_inventory_auto_reorder_and_counts.sql
-- Closes "Par levels / auto-reorder" and "Inventory counts / audits".
-- =====================================================================

-- Auto-reorder needs two things ReorderThreshold alone doesn't give
-- it: WHO to order from, and HOW MUCH to bring stock back up to.
-- Both nullable — an item with either unset is simply skipped by
-- auto-reorder (see InventoryService.GenerateAutoReorderAsync's doc
-- comment), not defaulted to a guessed value.
ALTER TABLE inventory_items ADD COLUMN preferred_supplier_id UUID REFERENCES suppliers(id) ON DELETE SET NULL;
ALTER TABLE inventory_items ADD COLUMN par_level NUMERIC(12, 2);

-- Physical inventory count sessions. A count is a snapshot exercise —
-- Draft while counts are being entered, Completed once reconciled
-- against CurrentQuantity (see InventoryService.CompleteCountAsync,
-- which writes a StockMovement of type Adjusted for every line whose
-- counted quantity differs from what the system had, same as a manual
-- adjustment would, so the discrepancy is visible in normal stock
-- movement history too, not just on this count record).
CREATE TABLE inventory_counts (
    id           UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id    UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id     UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    status       TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Completed')),
    notes        TEXT,
    created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ
);

CREATE TABLE inventory_count_lines (
    id                 UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id          UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    inventory_count_id UUID NOT NULL REFERENCES inventory_counts(id) ON DELETE CASCADE,
    inventory_item_id  UUID NOT NULL REFERENCES inventory_items(id) ON DELETE CASCADE,
    -- Snapshotted at the moment the line is counted, same reasoning as
    -- every other *_snapshot column in this codebase (payroll_line_items,
    -- order_line_items) — what the system THOUGHT the quantity was when
    -- the count happened, so the discrepancy is still visible even
    -- after CurrentQuantity is reconciled to CountedQuantity.
    system_quantity    NUMERIC(12, 2) NOT NULL,
    counted_quantity   NUMERIC(12, 2) NOT NULL,
    created_at         TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_inventory_count_lines_count_item ON inventory_count_lines (inventory_count_id, inventory_item_id);

ALTER TABLE inventory_counts ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_counts FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON inventory_counts FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON inventory_counts FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON inventory_counts FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE ON inventory_counts TO app_user;

ALTER TABLE inventory_count_lines ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_count_lines FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON inventory_count_lines FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON inventory_count_lines FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON inventory_count_lines FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE ON inventory_count_lines TO app_user;
