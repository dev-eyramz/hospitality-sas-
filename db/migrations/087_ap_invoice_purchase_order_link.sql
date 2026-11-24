ALTER TABLE ap_invoices
    ADD COLUMN purchase_order_id UUID REFERENCES purchase_orders(id) ON DELETE RESTRICT;

CREATE UNIQUE INDEX ap_invoices_tenant_purchase_order_uq
    ON ap_invoices (tenant_id, purchase_order_id)
    WHERE purchase_order_id IS NOT NULL;

DROP TRIGGER ap_invoices_tenant_refs ON ap_invoices;

CREATE FUNCTION assert_ap_invoice_tenant_refs()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.venue_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM venues WHERE id = NEW.venue_id AND tenant_id = NEW.tenant_id
    ) THEN RAISE EXCEPTION 'AP venue is outside the invoice tenant.'; END IF;
    IF NEW.supplier_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM suppliers WHERE id = NEW.supplier_id AND tenant_id = NEW.tenant_id
    ) THEN RAISE EXCEPTION 'AP supplier is outside the invoice tenant.'; END IF;
    IF NEW.payable_account_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM chart_of_accounts account
        WHERE account.id = NEW.payable_account_id AND account.tenant_id = NEW.tenant_id
          AND account.account_type = 'Liability' AND account.normal_balance = 'Credit'
          AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
    ) THEN RAISE EXCEPTION 'AP requires an active credit-balance liability payable account.'; END IF;
    IF NEW.expense_account_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM chart_of_accounts account
        WHERE account.id = NEW.expense_account_id AND account.tenant_id = NEW.tenant_id
          AND account.account_type = CASE WHEN NEW.purchase_order_id IS NULL THEN 'Expense' ELSE 'Asset' END
          AND account.normal_balance = 'Debit'
          AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
    ) THEN RAISE EXCEPTION 'AP requires an active debit-balance expense or inventory asset account.'; END IF;
    IF NEW.tax_account_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM chart_of_accounts account
        WHERE account.id = NEW.tax_account_id AND account.tenant_id = NEW.tenant_id
          AND account.account_type = 'Asset' AND account.normal_balance = 'Debit'
          AND account.is_active AND (account.venue_id IS NULL OR account.venue_id = NEW.venue_id)
    ) THEN RAISE EXCEPTION 'AP requires an active debit-balance recoverable tax account.'; END IF;
    IF NEW.journal_entry_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM journal_entries WHERE id = NEW.journal_entry_id AND tenant_id = NEW.tenant_id
    ) THEN RAISE EXCEPTION 'AP journal is outside the invoice tenant.'; END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER ap_invoices_tenant_refs
BEFORE INSERT OR UPDATE ON ap_invoices
FOR EACH ROW EXECUTE FUNCTION assert_ap_invoice_tenant_refs();

CREATE FUNCTION assert_ap_invoice_purchase_order_scope()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.purchase_order_id IS NOT NULL AND NOT EXISTS (
        SELECT 1
        FROM purchase_orders purchase_order
        WHERE purchase_order.id = NEW.purchase_order_id
          AND purchase_order.tenant_id = NEW.tenant_id
          AND purchase_order.supplier_id = NEW.supplier_id
          AND purchase_order.venue_id = NEW.venue_id
          AND purchase_order.status = 'Received'
    ) THEN
        RAISE EXCEPTION 'AP invoice must match a received purchase order in the same tenant, venue, and supplier.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER ap_invoices_purchase_order_scope_check
    BEFORE INSERT OR UPDATE OF purchase_order_id, tenant_id, venue_id, supplier_id
    ON ap_invoices
    FOR EACH ROW EXECUTE FUNCTION assert_ap_invoice_purchase_order_scope();

CREATE FUNCTION prevent_ap_invoice_purchase_order_change()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.purchase_order_id IS DISTINCT FROM OLD.purchase_order_id THEN
        RAISE EXCEPTION 'AP invoice purchase-order links are immutable after creation.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER ap_invoices_purchase_order_immutable
    BEFORE UPDATE OF purchase_order_id ON ap_invoices
    FOR EACH ROW EXECUTE FUNCTION prevent_ap_invoice_purchase_order_change();
