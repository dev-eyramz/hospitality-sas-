DROP TRIGGER IF EXISTS journal_lines_posted_balance ON journal_lines;
DROP TRIGGER IF EXISTS journal_entries_posted_balance ON journal_entries;
DROP FUNCTION IF EXISTS check_posted_journal_entry_balance();
DROP FUNCTION IF EXISTS assert_posted_journal_entry_balanced(UUID);

ALTER TABLE journal_entries
    ALTER COLUMN status SET DEFAULT 'Posted';

ALTER TABLE hotel_reservations
    DROP CONSTRAINT IF EXISTS hotel_reservations_no_room_overlap;

ALTER TABLE accounting_periods
    DROP CONSTRAINT IF EXISTS accounting_periods_no_overlapping_ranges;
