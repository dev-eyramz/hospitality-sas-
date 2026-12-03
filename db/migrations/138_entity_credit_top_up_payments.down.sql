DROP POLICY IF EXISTS tenant_entity_credit_top_up_payments ON entity_credit_top_up_payments;
ALTER TABLE IF EXISTS entity_credit_top_up_payments DISABLE ROW LEVEL SECURITY;
DROP TABLE IF EXISTS entity_credit_top_up_payments;
