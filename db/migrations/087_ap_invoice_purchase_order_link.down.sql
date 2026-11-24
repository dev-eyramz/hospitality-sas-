DROP TRIGGER IF EXISTS ap_invoices_purchase_order_immutable ON ap_invoices;
DROP FUNCTION IF EXISTS prevent_ap_invoice_purchase_order_change();
DROP TRIGGER IF EXISTS ap_invoices_purchase_order_scope_check ON ap_invoices;
DROP FUNCTION IF EXISTS assert_ap_invoice_purchase_order_scope();
DROP TRIGGER IF EXISTS ap_invoices_tenant_refs ON ap_invoices;
DROP FUNCTION IF EXISTS assert_ap_invoice_tenant_refs();
CREATE TRIGGER ap_invoices_tenant_refs
    BEFORE INSERT OR UPDATE ON ap_invoices
    FOR EACH ROW EXECUTE FUNCTION assert_finance_document_tenant_refs();
DROP INDEX IF EXISTS ap_invoices_tenant_purchase_order_uq;
ALTER TABLE ap_invoices DROP COLUMN IF EXISTS purchase_order_id;
