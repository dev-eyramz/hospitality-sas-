ALTER TABLE payments
    ADD COLUMN journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT,
    ADD COLUMN refund_journal_entry_id uuid REFERENCES journal_entries(id) ON DELETE RESTRICT,
    ADD COLUMN refund_payment_method text,
    ADD COLUMN refund_reference text;

CREATE INDEX idx_payments_journal_entry_id
    ON payments (journal_entry_id)
    WHERE journal_entry_id IS NOT NULL;

CREATE INDEX idx_payments_refund_journal_entry_id
    ON payments (refund_journal_entry_id)
    WHERE refund_journal_entry_id IS NOT NULL;
