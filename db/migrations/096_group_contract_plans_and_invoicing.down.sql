DROP TABLE IF EXISTS entity_invoice_meal_orders;

DROP TRIGGER IF EXISTS trg_audit_entity_invoices ON entity_invoices;
DROP POLICY IF EXISTS tenant_entity_invoices ON entity_invoices;
ALTER TABLE entity_invoices DISABLE ROW LEVEL SECURITY;
ALTER TABLE entity_invoices
    DROP CONSTRAINT IF EXISTS uq_entity_invoices_tenant_id;

ALTER TABLE meal_orders
    DROP CONSTRAINT IF EXISTS uq_meal_orders_tenant_id;

DROP INDEX IF EXISTS idx_contract_entities_meal_plan;
ALTER TABLE contract_entities
    DROP CONSTRAINT IF EXISTS fk_contract_entities_meal_plan_tenant;
ALTER TABLE contract_entities
    DROP COLUMN IF EXISTS contract_meal_plan_id;

DROP TABLE IF EXISTS contract_meal_plans;
