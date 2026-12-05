ALTER TABLE entity_invoices
    DROP COLUMN IF EXISTS journal_entry_id;

ALTER TABLE meal_orders
    DROP COLUMN IF EXISTS journal_entry_id;
