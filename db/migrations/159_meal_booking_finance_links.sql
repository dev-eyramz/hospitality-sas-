ALTER TABLE meal_orders
    ADD COLUMN journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT;

ALTER TABLE entity_invoices
    ADD COLUMN journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT;
