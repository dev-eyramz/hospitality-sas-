DROP TRIGGER IF EXISTS trg_audit_hotel_corporate_accounts ON hotel_corporate_accounts;
DROP TRIGGER IF EXISTS hotel_guests_profile_refs ON hotel_guests;
DROP TRIGGER IF EXISTS hotel_reservations_active_guest ON hotel_reservations;
DROP FUNCTION IF EXISTS assert_hotel_guest_profile_refs();
DROP FUNCTION IF EXISTS assert_reservation_guest_is_active();

CREATE OR REPLACE FUNCTION write_hotel_guest_audit_log()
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

ALTER TABLE hotel_guests
    DROP CONSTRAINT IF EXISTS hotel_guests_preferences_object_check,
    DROP CONSTRAINT IF EXISTS hotel_guests_merge_pair_check,
    DROP CONSTRAINT IF EXISTS hotel_guests_not_merged_into_self_check,
    DROP COLUMN IF EXISTS preferences_json,
    DROP COLUMN IF EXISTS corporate_account_id,
    DROP COLUMN IF EXISTS merged_into_guest_id,
    DROP COLUMN IF EXISTS merged_at;

DROP INDEX IF EXISTS hotel_guests_corporate_account_idx;
DROP INDEX IF EXISTS hotel_guests_merged_into_idx;
DROP INDEX IF EXISTS hotel_corporate_accounts_code_ci_uq;
DROP INDEX IF EXISTS hotel_corporate_accounts_name_idx;
DROP TABLE IF EXISTS hotel_corporate_accounts;
