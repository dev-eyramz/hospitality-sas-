BEGIN;

SELECT set_config('hotel_pms.test.tenant_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.other_tenant_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.venue_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.other_venue_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.room_type_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.other_room_type_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.room_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.guest_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.other_guest_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.reservation_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.folio_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.task_id', gen_random_uuid()::text, true);
SELECT set_config('hotel_pms.test.second_task_id', gen_random_uuid()::text, true);
SELECT set_config(
    'app.current_tenant_id',
    current_setting('hotel_pms.test.tenant_id'),
    true
);

INSERT INTO tenants (id, name, subdomain, currency_code)
VALUES (
    current_setting('hotel_pms.test.tenant_id')::uuid,
    'Hotel PMS test tenant',
    'hotel-pms-' || LEFT(REPLACE(current_setting('hotel_pms.test.tenant_id'), '-', ''), 20),
    'USD'
);
INSERT INTO tenants (id, name, subdomain, currency_code)
VALUES (
    current_setting('hotel_pms.test.other_tenant_id')::uuid,
    'Hotel PMS other tenant',
    'hotel-pms-other-' || LEFT(REPLACE(current_setting('hotel_pms.test.other_tenant_id'), '-', ''), 16),
    'USD'
);
INSERT INTO venues (id, tenant_id, name, venue_type)
VALUES (
    current_setting('hotel_pms.test.venue_id')::uuid,
    current_setting('hotel_pms.test.tenant_id')::uuid,
    'Hotel PMS venue',
    'Restaurant'
);
INSERT INTO venues (id, tenant_id, name, venue_type)
VALUES (
    current_setting('hotel_pms.test.other_venue_id')::uuid,
    current_setting('hotel_pms.test.other_tenant_id')::uuid,
    'Other Hotel PMS venue',
    'Restaurant'
);

SET LOCAL ROLE app_user;

INSERT INTO hotel_guests (
    id, tenant_id, first_name, last_name, email, phone, identity_document_type,
    identity_document_last4, nationality, idempotency_key, request_hash
)
VALUES (
    current_setting('hotel_pms.test.guest_id')::uuid,
    current_setting('hotel_pms.test.tenant_id')::uuid,
    'TestGuestName', 'TestGuestSurname', 'guest@example.test', '+233200000000',
    'Passport', '9876', 'Ghana', gen_random_uuid(), 'guest-test-hash'
);
INSERT INTO hotel_guests (id, tenant_id, first_name, last_name, idempotency_key, request_hash)
VALUES (
    current_setting('hotel_pms.test.other_guest_id')::uuid,
    current_setting('hotel_pms.test.tenant_id')::uuid,
    'Second', 'Guest', gen_random_uuid(), 'second-guest-test-hash'
);

INSERT INTO room_types (
    id, tenant_id, venue_id, name, base_rate, currency_code, capacity, idempotency_key, request_hash
)
VALUES (
    current_setting('hotel_pms.test.room_type_id')::uuid,
    current_setting('hotel_pms.test.tenant_id')::uuid,
    current_setting('hotel_pms.test.venue_id')::uuid,
    'Standard', 180.00, 'USD', 2, gen_random_uuid(), 'room-type-test-hash'
);

RESET ROLE;

INSERT INTO room_types (id, tenant_id, venue_id, name, base_rate, currency_code, capacity)
VALUES (
    current_setting('hotel_pms.test.other_room_type_id')::uuid,
    current_setting('hotel_pms.test.other_tenant_id')::uuid,
    current_setting('hotel_pms.test.other_venue_id')::uuid,
    'Standard', 180.00, 'USD', 2
);

SET LOCAL ROLE app_user;

INSERT INTO rooms (
    id, tenant_id, venue_id, room_type_id, room_number, status, idempotency_key, request_hash
)
VALUES (
    current_setting('hotel_pms.test.room_id')::uuid,
    current_setting('hotel_pms.test.tenant_id')::uuid,
    current_setting('hotel_pms.test.venue_id')::uuid,
    current_setting('hotel_pms.test.room_type_id')::uuid,
    '101', 'VacantClean', gen_random_uuid(), 'room-test-hash'
);

INSERT INTO hotel_reservations (
    id, tenant_id, venue_id, guest_id, room_id, status,
    check_in, check_out, adults, children, currency_code, room_rate,
    idempotency_key, request_hash
)
VALUES (
    current_setting('hotel_pms.test.reservation_id')::uuid,
    current_setting('hotel_pms.test.tenant_id')::uuid,
    current_setting('hotel_pms.test.venue_id')::uuid,
    current_setting('hotel_pms.test.guest_id')::uuid,
    current_setting('hotel_pms.test.room_id')::uuid,
    'Reserved', DATE '2099-01-01', DATE '2099-01-03', 2, 0,
    'USD', 180.00, gen_random_uuid(), 'reservation-test-hash'
);
INSERT INTO guest_folios (id, tenant_id, reservation_id, currency_code)
VALUES (
    current_setting('hotel_pms.test.folio_id')::uuid,
    current_setting('hotel_pms.test.tenant_id')::uuid,
    current_setting('hotel_pms.test.reservation_id')::uuid,
    'USD'
);

DO $$
BEGIN
    BEGIN
        INSERT INTO hotel_reservations (
            tenant_id, venue_id, guest_id, room_id, status,
            check_in, check_out, adults, children, currency_code, room_rate
        )
        VALUES (
            current_setting('hotel_pms.test.tenant_id')::uuid,
            current_setting('hotel_pms.test.venue_id')::uuid,
            current_setting('hotel_pms.test.other_guest_id')::uuid,
            current_setting('hotel_pms.test.room_id')::uuid,
            'Reserved', DATE '2099-01-02', DATE '2099-01-04', 1, 0,
            'USD', 180.00
        );
        RAISE EXCEPTION 'Overlapping hotel room reservation was accepted.';
    EXCEPTION WHEN exclusion_violation THEN
        NULL;
    END;

    BEGIN
        INSERT INTO guest_folios (tenant_id, reservation_id, currency_code)
        VALUES (
            current_setting('hotel_pms.test.tenant_id')::uuid,
            current_setting('hotel_pms.test.reservation_id')::uuid,
            'USD'
        );
        RAISE EXCEPTION 'Multiple folios for one reservation were accepted.';
    EXCEPTION WHEN unique_violation THEN
        NULL;
    END;

    BEGIN
        INSERT INTO rooms (tenant_id, venue_id, room_type_id, room_number, status)
        VALUES (
            current_setting('hotel_pms.test.tenant_id')::uuid,
            current_setting('hotel_pms.test.venue_id')::uuid,
            current_setting('hotel_pms.test.other_room_type_id')::uuid,
            '999', 'VacantClean'
        );
        RAISE EXCEPTION 'Cross-tenant room type reference was accepted.';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;

    INSERT INTO housekeeping_tasks (
        id, tenant_id, venue_id, room_id, status, priority, source_reservation_id
    )
    VALUES (
        current_setting('hotel_pms.test.task_id')::uuid,
        current_setting('hotel_pms.test.tenant_id')::uuid,
        current_setting('hotel_pms.test.venue_id')::uuid,
        current_setting('hotel_pms.test.room_id')::uuid,
        'Pending', 'Normal', current_setting('hotel_pms.test.reservation_id')::uuid
    );

    BEGIN
        INSERT INTO housekeeping_tasks (id, tenant_id, venue_id, room_id, status, priority)
        VALUES (
            current_setting('hotel_pms.test.second_task_id')::uuid,
            current_setting('hotel_pms.test.tenant_id')::uuid,
            current_setting('hotel_pms.test.venue_id')::uuid,
            current_setting('hotel_pms.test.room_id')::uuid,
            'InProgress', 'Normal'
        );
        RAISE EXCEPTION 'Multiple active housekeeping tasks for a room were accepted.';
    EXCEPTION WHEN unique_violation THEN
        NULL;
    END;
END $$;

DO $$
DECLARE visible_guests INTEGER;
BEGIN
    SELECT COUNT(*) INTO visible_guests FROM hotel_guests;
    IF visible_guests <> 2 THEN
        RAISE EXCEPTION 'Tenant-scoped guest reads returned % rows instead of two.', visible_guests;
    END IF;
    PERFORM set_config(
        'app.current_tenant_id',
        current_setting('hotel_pms.test.other_tenant_id'),
        true
    );
    SELECT COUNT(*) INTO visible_guests FROM hotel_guests;
    IF visible_guests <> 0 THEN
        RAISE EXCEPTION 'Hotel guest RLS exposed % rows from another tenant.', visible_guests;
    END IF;
END $$;

RESET ROLE;

DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM audit_logs
        WHERE table_name = 'hotel_guests'
          AND row_id = current_setting('hotel_pms.test.guest_id')::uuid
          AND (
              new_data ? 'first_name'
              OR new_data ? 'last_name'
              OR new_data ? 'email'
              OR new_data ? 'phone'
              OR new_data ? 'identity_document_last4'
              OR new_data ? 'nationality'
          )
    ) THEN
        RAISE EXCEPTION 'Hotel guest audit record contains unredacted personal data.';
    END IF;
END $$;

ROLLBACK;
