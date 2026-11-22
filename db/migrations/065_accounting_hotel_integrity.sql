CREATE EXTENSION IF NOT EXISTS btree_gist;

DO $$
DECLARE
    first_period UUID;
    second_period UUID;
    first_reservation UUID;
    second_reservation UUID;
    invalid_journal UUID;
BEGIN
    SELECT a.id, b.id INTO first_period, second_period
    FROM accounting_periods a
    JOIN accounting_periods b
      ON a.tenant_id = b.tenant_id
     AND a.id < b.id
     AND daterange(a.period_start, a.period_end, '[]')
         && daterange(b.period_start, b.period_end, '[]')
    LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'Cannot add accounting period overlap protection: periods % and % overlap for the same tenant.', first_period, second_period;
    END IF;

    SELECT a.id, b.id INTO first_reservation, second_reservation
    FROM hotel_reservations a
    JOIN hotel_reservations b
      ON a.tenant_id = b.tenant_id
     AND a.venue_id = b.venue_id
     AND a.room_id = b.room_id
     AND a.id < b.id
     AND a.status IN ('Reserved', 'CheckedIn')
     AND b.status IN ('Reserved', 'CheckedIn')
     AND daterange(a.check_in, a.check_out, '[)')
         && daterange(b.check_in, b.check_out, '[)')
    WHERE a.room_id IS NOT NULL
    LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'Cannot add room availability protection: reservations % and % overlap for the same room.', first_reservation, second_reservation;
    END IF;

    SELECT je.id INTO invalid_journal
    FROM journal_entries je
    WHERE je.status = 'Posted'
      AND (
        (SELECT COUNT(*) FROM journal_lines jl WHERE jl.journal_entry_id = je.id) < 2
        OR (SELECT COALESCE(SUM(jl.debit), 0) FROM journal_lines jl WHERE jl.journal_entry_id = je.id) <= 0
        OR (SELECT COALESCE(SUM(jl.debit), 0) FROM journal_lines jl WHERE jl.journal_entry_id = je.id)
           <> (SELECT COALESCE(SUM(jl.credit), 0) FROM journal_lines jl WHERE jl.journal_entry_id = je.id)
      )
    LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION 'Cannot enforce posted journal balance: journal entry % has fewer than two lines or is unbalanced.', invalid_journal;
    END IF;
END $$;

ALTER TABLE accounting_periods
    ADD CONSTRAINT accounting_periods_no_overlapping_ranges
    EXCLUDE USING gist (
        tenant_id WITH =,
        daterange(period_start, period_end, '[]') WITH &&
    );

ALTER TABLE hotel_reservations
    ADD CONSTRAINT hotel_reservations_no_room_overlap
    EXCLUDE USING gist (
        tenant_id WITH =,
        venue_id WITH =,
        room_id WITH =,
        daterange(check_in, check_out, '[)') WITH &&
    )
    WHERE (room_id IS NOT NULL AND status IN ('Reserved', 'CheckedIn'));

ALTER TABLE journal_entries
    ALTER COLUMN status SET DEFAULT 'Draft';

CREATE FUNCTION assert_posted_journal_entry_balanced(entry_id UUID)
RETURNS VOID AS $$
DECLARE
    entry_status TEXT;
    line_count BIGINT;
    debit_total NUMERIC;
    credit_total NUMERIC;
BEGIN
    SELECT status INTO entry_status
    FROM journal_entries
    WHERE id = entry_id
    FOR UPDATE;

    IF NOT FOUND OR entry_status <> 'Posted' THEN
        RETURN;
    END IF;

    SELECT COUNT(*), COALESCE(SUM(debit), 0), COALESCE(SUM(credit), 0)
    INTO line_count, debit_total, credit_total
    FROM journal_lines
    WHERE journal_entry_id = entry_id;

    IF line_count < 2 OR debit_total <= 0 OR debit_total <> credit_total THEN
        RAISE EXCEPTION 'Posted journal entry % must have at least two lines and equal, non-zero debit and credit totals.', entry_id
            USING ERRCODE = '23514';
    END IF;
END;
$$ LANGUAGE plpgsql;

CREATE FUNCTION check_posted_journal_entry_balance()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_TABLE_NAME = 'journal_entries' THEN
        PERFORM assert_posted_journal_entry_balanced(
            CASE WHEN TG_OP = 'DELETE' THEN OLD.id ELSE NEW.id END
        );
    ELSE
        IF TG_OP IN ('UPDATE', 'DELETE') THEN
            PERFORM assert_posted_journal_entry_balanced(OLD.journal_entry_id);
        END IF;
        IF TG_OP IN ('INSERT', 'UPDATE') THEN
            PERFORM assert_posted_journal_entry_balanced(NEW.journal_entry_id);
        END IF;
    END IF;
    RETURN NULL;
END;
$$ LANGUAGE plpgsql;

CREATE CONSTRAINT TRIGGER journal_entries_posted_balance
AFTER INSERT OR UPDATE OR DELETE ON journal_entries
DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW EXECUTE FUNCTION check_posted_journal_entry_balance();

CREATE CONSTRAINT TRIGGER journal_lines_posted_balance
AFTER INSERT OR UPDATE OR DELETE ON journal_lines
DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW EXECUTE FUNCTION check_posted_journal_entry_balance();
