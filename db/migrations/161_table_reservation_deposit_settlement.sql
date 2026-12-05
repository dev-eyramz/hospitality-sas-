ALTER TABLE booking_payment_attempts
    ADD COLUMN settlement_journal_entry_id uuid
        REFERENCES journal_entries(id) ON DELETE RESTRICT;
