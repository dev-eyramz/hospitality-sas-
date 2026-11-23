DO $$
DECLARE duplicate_name RECORD;
BEGIN
    SELECT tenant_id, venue_id, lower(name) AS normalized_name
    INTO duplicate_name
    FROM room_types
    GROUP BY tenant_id, venue_id, lower(name)
    HAVING COUNT(*) > 1
    LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION
            'Cannot enable unique room-type names: duplicate "%" in venue % for tenant %.',
            duplicate_name.normalized_name, duplicate_name.venue_id, duplicate_name.tenant_id;
    END IF;

    SELECT tenant_id, venue_id, lower(room_number) AS normalized_number
    INTO duplicate_name
    FROM rooms
    GROUP BY tenant_id, venue_id, lower(room_number)
    HAVING COUNT(*) > 1
    LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION
            'Cannot enable unique room numbers: duplicate "%" in venue % for tenant %.',
            duplicate_name.normalized_number, duplicate_name.venue_id, duplicate_name.tenant_id;
    END IF;

    IF EXISTS (
        SELECT 1
        FROM guest_folios
        GROUP BY tenant_id, reservation_id
        HAVING COUNT(*) > 1
    ) THEN
        RAISE EXCEPTION
            'Cannot enforce one guest folio per reservation: duplicate folios already exist.';
    END IF;

    IF EXISTS (SELECT 1 FROM room_types WHERE base_rate < 0) THEN
        RAISE EXCEPTION
            'Cannot enable nonnegative room rates: negative room-type rates already exist.';
    END IF;

    IF EXISTS (SELECT 1 FROM hotel_reservations WHERE adults <= 0 OR children < 0) THEN
        RAISE EXCEPTION
            'Cannot enable valid party sizes: invalid adult/child counts already exist.';
    END IF;

    IF EXISTS (
        SELECT 1
        FROM housekeeping_tasks
        WHERE status IN ('Pending', 'InProgress')
        GROUP BY tenant_id, room_id
        HAVING COUNT(*) > 1
    ) THEN
        RAISE EXCEPTION
            'Cannot enforce one active housekeeping task per room: duplicate active tasks already exist.';
    END IF;
END $$;

ALTER TABLE hotel_guests
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD COLUMN updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ADD CONSTRAINT hotel_guests_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL));

CREATE UNIQUE INDEX hotel_guests_tenant_idempotency_uq
    ON hotel_guests (tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

ALTER TABLE room_types
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD CONSTRAINT room_types_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL)),
    ADD CONSTRAINT room_types_base_rate_nonnegative
        CHECK (base_rate >= 0);

CREATE UNIQUE INDEX room_types_tenant_idempotency_uq
    ON room_types (tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE UNIQUE INDEX room_types_tenant_venue_name_uq
    ON room_types (tenant_id, venue_id, lower(name));

ALTER TABLE rooms
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD CONSTRAINT rooms_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL));

CREATE UNIQUE INDEX rooms_tenant_idempotency_uq
    ON rooms (tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE UNIQUE INDEX rooms_tenant_venue_room_number_ci_uq
    ON rooms (tenant_id, venue_id, lower(room_number));

ALTER TABLE hotel_reservations
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD COLUMN checked_in_at TIMESTAMPTZ,
    ADD COLUMN checked_out_at TIMESTAMPTZ,
    ADD COLUMN cancelled_at TIMESTAMPTZ,
    ADD COLUMN no_show_at TIMESTAMPTZ,
    ADD COLUMN updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ADD CONSTRAINT hotel_reservations_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL)),
    ADD CONSTRAINT hotel_reservations_party_size_check
        CHECK (adults > 0 AND children >= 0);

CREATE UNIQUE INDEX hotel_reservations_tenant_idempotency_uq
    ON hotel_reservations (tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE INDEX hotel_reservations_tenant_venue_dates_idx
    ON hotel_reservations (tenant_id, venue_id, check_in, check_out)
    WHERE status IN ('Reserved', 'CheckedIn');

CREATE UNIQUE INDEX guest_folios_reservation_uq
    ON guest_folios (tenant_id, reservation_id);

ALTER TABLE housekeeping_tasks
    ADD COLUMN source_reservation_id UUID REFERENCES hotel_reservations(id) ON DELETE SET NULL,
    ADD COLUMN started_at TIMESTAMPTZ,
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN request_hash TEXT,
    ADD CONSTRAINT housekeeping_tasks_idempotency_pair_check
        CHECK ((idempotency_key IS NULL) = (request_hash IS NULL));

CREATE UNIQUE INDEX housekeeping_tasks_source_reservation_uq
    ON housekeeping_tasks (tenant_id, source_reservation_id)
    WHERE source_reservation_id IS NOT NULL;

CREATE UNIQUE INDEX housekeeping_tasks_one_active_per_room_uq
    ON housekeeping_tasks (tenant_id, room_id)
    WHERE status IN ('Pending', 'InProgress');

CREATE UNIQUE INDEX housekeeping_tasks_tenant_idempotency_uq
    ON housekeeping_tasks (tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE INDEX housekeeping_tasks_tenant_venue_status_idx
    ON housekeeping_tasks (tenant_id, venue_id, status, due_at);

CREATE FUNCTION assert_hotel_tenant_refs()
RETURNS TRIGGER AS $$
DECLARE
    referenced_tenant UUID;
    referenced_venue UUID;
BEGIN
    IF TG_TABLE_NAME = 'room_types' THEN
        SELECT tenant_id INTO referenced_tenant FROM venues WHERE id = NEW.venue_id;
        IF referenced_tenant IS DISTINCT FROM NEW.tenant_id THEN
            RAISE EXCEPTION 'Room type venue must belong to the same tenant.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'rooms' THEN
        SELECT tenant_id, venue_id INTO referenced_tenant, referenced_venue
        FROM room_types WHERE id = NEW.room_type_id;
        IF referenced_tenant IS DISTINCT FROM NEW.tenant_id OR
           referenced_venue IS DISTINCT FROM NEW.venue_id THEN
            RAISE EXCEPTION 'Room type and room must belong to the same tenant and venue.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'hotel_reservations' THEN
        SELECT tenant_id INTO referenced_tenant FROM venues WHERE id = NEW.venue_id;
        IF referenced_tenant IS DISTINCT FROM NEW.tenant_id THEN
            RAISE EXCEPTION 'Reservation venue must belong to the same tenant.'
                USING ERRCODE = '23514';
        END IF;
        SELECT tenant_id INTO referenced_tenant FROM hotel_guests WHERE id = NEW.guest_id;
        IF referenced_tenant IS DISTINCT FROM NEW.tenant_id THEN
            RAISE EXCEPTION 'Reservation guest must belong to the same tenant.'
                USING ERRCODE = '23514';
        END IF;
        IF NEW.room_id IS NOT NULL THEN
            SELECT tenant_id, venue_id INTO referenced_tenant, referenced_venue
            FROM rooms WHERE id = NEW.room_id;
            IF referenced_tenant IS DISTINCT FROM NEW.tenant_id OR
               referenced_venue IS DISTINCT FROM NEW.venue_id THEN
                RAISE EXCEPTION 'Reservation room must belong to the same tenant and venue.'
                    USING ERRCODE = '23514';
            END IF;
        END IF;
    ELSIF TG_TABLE_NAME = 'housekeeping_tasks' THEN
        SELECT tenant_id, venue_id INTO referenced_tenant, referenced_venue
        FROM rooms WHERE id = NEW.room_id;
        IF referenced_tenant IS DISTINCT FROM NEW.tenant_id OR
           referenced_venue IS DISTINCT FROM NEW.venue_id THEN
            RAISE EXCEPTION 'Housekeeping room must belong to the same tenant and venue.'
                USING ERRCODE = '23514';
        END IF;
        IF NEW.source_reservation_id IS NOT NULL THEN
            SELECT tenant_id, venue_id INTO referenced_tenant, referenced_venue
            FROM hotel_reservations WHERE id = NEW.source_reservation_id;
            IF referenced_tenant IS DISTINCT FROM NEW.tenant_id OR
               referenced_venue IS DISTINCT FROM NEW.venue_id THEN
                RAISE EXCEPTION 'Housekeeping source reservation must belong to the same tenant and venue.'
                    USING ERRCODE = '23514';
            END IF;
        END IF;
        IF NEW.assigned_to IS NOT NULL THEN
            SELECT tenant_id, venue_id INTO referenced_tenant, referenced_venue
            FROM staff_members WHERE id = NEW.assigned_to;
            IF referenced_tenant IS DISTINCT FROM NEW.tenant_id OR
               referenced_venue IS DISTINCT FROM NEW.venue_id THEN
                RAISE EXCEPTION 'Assigned staff member must belong to the same tenant and venue.'
                    USING ERRCODE = '23514';
            END IF;
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER room_types_tenant_refs
    BEFORE INSERT OR UPDATE OF tenant_id, venue_id ON room_types
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_tenant_refs();
CREATE TRIGGER rooms_tenant_refs
    BEFORE INSERT OR UPDATE OF tenant_id, venue_id, room_type_id ON rooms
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_tenant_refs();
CREATE TRIGGER hotel_reservations_tenant_refs
    BEFORE INSERT OR UPDATE OF tenant_id, venue_id, guest_id, room_id ON hotel_reservations
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_tenant_refs();
CREATE TRIGGER housekeeping_tasks_tenant_refs
    BEFORE INSERT OR UPDATE OF tenant_id, venue_id, room_id, source_reservation_id, assigned_to ON housekeeping_tasks
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_tenant_refs();

CREATE FUNCTION write_hotel_guest_audit_log()
RETURNS TRIGGER AS $$
DECLARE
    actor_user UUID;
    actor_ip INET;
    correlation UUID;
    request UUID;
    device TEXT;
    old_row JSONB;
    new_row JSONB;
BEGIN
    BEGIN actor_user := NULLIF(current_setting('app.current_user_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN actor_user := NULL; END;
    BEGIN actor_ip := NULLIF(current_setting('app.current_ip', TRUE), '')::INET;
    EXCEPTION WHEN OTHERS THEN actor_ip := NULL; END;
    BEGIN correlation := NULLIF(current_setting('app.correlation_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN correlation := NULL; END;
    BEGIN request := NULLIF(current_setting('app.request_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN request := NULL; END;
    BEGIN device := NULLIF(current_setting('app.device_info', TRUE), '');
    EXCEPTION WHEN OTHERS THEN device := NULL; END;

    IF TG_OP <> 'INSERT' THEN
        old_row := to_jsonb(OLD) - ARRAY[
            'first_name', 'last_name', 'email', 'phone', 'identity_document_type',
            'identity_document_last4', 'nationality', 'idempotency_key', 'request_hash'
        ];
    END IF;
    IF TG_OP <> 'DELETE' THEN
        new_row := to_jsonb(NEW) - ARRAY[
            'first_name', 'last_name', 'email', 'phone', 'identity_document_type',
            'identity_document_last4', 'nationality', 'idempotency_key', 'request_hash'
        ];
    END IF;

    INSERT INTO audit_logs (
        tenant_id, table_name, row_id, operation, actor_user_id, actor_ip,
        correlation_id, request_id, device_info, old_data, new_data
    )
    VALUES (
        COALESCE(NEW.tenant_id, OLD.tenant_id), TG_TABLE_NAME,
        COALESCE(NEW.id, OLD.id), TG_OP, actor_user, actor_ip,
        correlation, request, device, old_row, new_row
    );
    RETURN COALESCE(NEW, OLD);
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE TRIGGER trg_audit_hotel_guests
    AFTER INSERT OR UPDATE OR DELETE ON hotel_guests
    FOR EACH ROW EXECUTE FUNCTION write_hotel_guest_audit_log();

CREATE TRIGGER trg_audit_room_types
    AFTER INSERT OR UPDATE OR DELETE ON room_types
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_rooms
    AFTER INSERT OR UPDATE OR DELETE ON rooms
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_reservations
    AFTER INSERT OR UPDATE OR DELETE ON hotel_reservations
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_housekeeping_tasks
    AFTER INSERT OR UPDATE OR DELETE ON housekeeping_tasks
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
