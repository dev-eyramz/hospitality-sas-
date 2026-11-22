BEGIN;

CREATE TEMP TABLE phase1_test_ids (
    tenant_id UUID NOT NULL,
    venue_id UUID NOT NULL,
    room_type_id UUID NOT NULL,
    room_id UUID NOT NULL,
    guest_id UUID NOT NULL,
    debit_account_id UUID,
    credit_account_id UUID,
    journal_id UUID
);

INSERT INTO phase1_test_ids
VALUES (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid());

INSERT INTO tenants (id, name, subdomain, venue_type_default)
SELECT tenant_id, 'Phase 1 test tenant', 'phase1-' || replace(tenant_id::text, '-', ''), 'Restaurant'
FROM phase1_test_ids;

INSERT INTO venues (id, tenant_id, name, venue_type)
SELECT venue_id, tenant_id, 'Phase 1 test venue', 'Restaurant'
FROM phase1_test_ids;

INSERT INTO room_types (id, tenant_id, venue_id, name, base_rate, currency_code, capacity)
SELECT room_type_id, tenant_id, venue_id, 'Test room', 100, 'USD', 2
FROM phase1_test_ids;

INSERT INTO rooms (id, tenant_id, venue_id, room_type_id, room_number, status)
SELECT room_id, tenant_id, venue_id, room_type_id, 'P1', 'VacantClean'
FROM phase1_test_ids;

INSERT INTO hotel_guests (id, tenant_id, first_name, last_name)
SELECT guest_id, tenant_id, 'Phase', 'One'
FROM phase1_test_ids;

INSERT INTO chart_of_accounts (tenant_id, code, name, account_type, normal_balance)
SELECT tenant_id, 'P1-DR', 'Test debit', 'Asset', 'Debit'
FROM phase1_test_ids;

INSERT INTO chart_of_accounts (tenant_id, code, name, account_type, normal_balance)
SELECT tenant_id, 'P1-CR', 'Test credit', 'Revenue', 'Credit'
FROM phase1_test_ids;

UPDATE phase1_test_ids
SET debit_account_id = (
        SELECT ca.id FROM chart_of_accounts ca
        WHERE ca.tenant_id = phase1_test_ids.tenant_id AND ca.code = 'P1-DR'
    ),
    credit_account_id = (
        SELECT ca.id FROM chart_of_accounts ca
        WHERE ca.tenant_id = phase1_test_ids.tenant_id AND ca.code = 'P1-CR'
    );

INSERT INTO accounting_periods (tenant_id, period_start, period_end)
SELECT tenant_id, DATE '2026-01-01', DATE '2026-01-31'
FROM phase1_test_ids;

INSERT INTO accounting_periods (tenant_id, venue_id, period_start, period_end)
SELECT tenant_id, venue_id, DATE '2026-02-01', DATE '2026-02-28'
FROM phase1_test_ids;

DO $$
DECLARE
    tenant UUID;
    venue UUID;
    guest UUID;
    room UUID;
    overlap_rejected BOOLEAN := FALSE;
BEGIN
    SELECT tenant_id, venue_id, guest_id, room_id
    INTO tenant, venue, guest, room
    FROM phase1_test_ids;

    BEGIN
        INSERT INTO accounting_periods (tenant_id, period_start, period_end)
        VALUES (tenant, DATE '2026-02-15', DATE '2026-03-15');
    EXCEPTION WHEN exclusion_violation THEN
        overlap_rejected := TRUE;
    END;
    IF NOT overlap_rejected THEN
        RAISE EXCEPTION 'Overlapping tenant accounting period was accepted.';
    END IF;

    INSERT INTO hotel_reservations (
        tenant_id, venue_id, guest_id, room_id, check_in, check_out, currency_code, room_rate
    ) VALUES (
        tenant, venue, guest, room, DATE '2026-04-01', DATE '2026-04-03', 'USD', 100
    );

    overlap_rejected := FALSE;
    BEGIN
        INSERT INTO hotel_reservations (
            tenant_id, venue_id, guest_id, room_id, check_in, check_out, currency_code, room_rate
        ) VALUES (
            tenant, venue, guest, room, DATE '2026-04-02', DATE '2026-04-04', 'USD', 100
        );
    EXCEPTION WHEN exclusion_violation THEN
        overlap_rejected := TRUE;
    END;
    IF NOT overlap_rejected THEN
        RAISE EXCEPTION 'Overlapping active room reservation was accepted.';
    END IF;

    INSERT INTO hotel_reservations (
        tenant_id, venue_id, guest_id, room_id, check_in, check_out, currency_code, room_rate
    ) VALUES (
        tenant, venue, guest, room, DATE '2026-04-03', DATE '2026-04-04', 'USD', 100
    );
END $$;

WITH inserted AS (
    INSERT INTO journal_entries (tenant_id, journal_date, source_type, status)
    SELECT tenant_id, DATE '2026-05-01', 'phase1-test', 'Draft'
    FROM phase1_test_ids
    RETURNING id
)
UPDATE phase1_test_ids
SET journal_id = inserted.id
FROM inserted;

INSERT INTO journal_lines (tenant_id, journal_entry_id, account_id, debit)
SELECT tenant_id, journal_id, debit_account_id, 10
FROM phase1_test_ids;

INSERT INTO journal_lines (tenant_id, journal_entry_id, account_id, credit)
SELECT tenant_id, journal_id, credit_account_id, 10
FROM phase1_test_ids;

UPDATE journal_entries
SET status = 'Posted'
WHERE id = (SELECT journal_id FROM phase1_test_ids);

SET CONSTRAINTS journal_entries_posted_balance, journal_lines_posted_balance IMMEDIATE;
SET CONSTRAINTS journal_entries_posted_balance, journal_lines_posted_balance DEFERRED;

DO $$
DECLARE
    tenant UUID;
    invalid_journal_id UUID;
    invalid_rejected BOOLEAN := FALSE;
BEGIN
    SELECT tenant_id INTO tenant FROM phase1_test_ids;

    BEGIN
        INSERT INTO journal_entries (tenant_id, journal_date, source_type, status)
        VALUES (tenant, DATE '2026-05-02', 'phase1-invalid-test', 'Draft')
        RETURNING id INTO invalid_journal_id;

        INSERT INTO journal_lines (tenant_id, journal_entry_id, account_id, debit)
        SELECT tenant, invalid_journal_id, test_ids.debit_account_id, 10
        FROM phase1_test_ids AS test_ids;

        INSERT INTO journal_lines (tenant_id, journal_entry_id, account_id, credit)
        SELECT tenant, invalid_journal_id, test_ids.credit_account_id, 9
        FROM phase1_test_ids AS test_ids;

        UPDATE journal_entries SET status = 'Posted' WHERE id = invalid_journal_id;
        SET CONSTRAINTS journal_entries_posted_balance, journal_lines_posted_balance IMMEDIATE;
    EXCEPTION WHEN check_violation THEN
        invalid_rejected := TRUE;
    END;

    IF NOT invalid_rejected THEN
        RAISE EXCEPTION 'Unbalanced posted journal was accepted.';
    END IF;
END $$;

ROLLBACK;
