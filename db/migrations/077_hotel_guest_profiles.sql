CREATE TABLE hotel_corporate_accounts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    code TEXT NOT NULL CHECK (length(code) BETWEEN 1 AND 40),
    name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 160),
    billing_email TEXT CHECK (billing_email IS NULL OR length(billing_email) <= 254),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, id)
);

CREATE UNIQUE INDEX hotel_corporate_accounts_code_ci_uq
    ON hotel_corporate_accounts (tenant_id, lower(code));

CREATE INDEX hotel_corporate_accounts_name_idx
    ON hotel_corporate_accounts (tenant_id, lower(name));

ALTER TABLE hotel_guests
    ADD COLUMN preferences_json JSONB NOT NULL DEFAULT '{}'::JSONB,
    ADD COLUMN corporate_account_id UUID REFERENCES hotel_corporate_accounts(id) ON DELETE RESTRICT,
    ADD COLUMN merged_into_guest_id UUID REFERENCES hotel_guests(id) ON DELETE RESTRICT,
    ADD COLUMN merged_at TIMESTAMPTZ,
    ADD CONSTRAINT hotel_guests_preferences_object_check
        CHECK (jsonb_typeof(preferences_json) = 'object'),
    ADD CONSTRAINT hotel_guests_merge_pair_check
        CHECK ((merged_into_guest_id IS NULL) = (merged_at IS NULL)),
    ADD CONSTRAINT hotel_guests_not_merged_into_self_check
        CHECK (merged_into_guest_id IS NULL OR merged_into_guest_id <> id);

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
            'identity_document_last4', 'nationality', 'preferences_json',
            'idempotency_key', 'request_hash'
        ];
    END IF;
    IF TG_OP <> 'DELETE' THEN
        new_row := to_jsonb(NEW) - ARRAY[
            'first_name', 'last_name', 'email', 'phone', 'identity_document_type',
            'identity_document_last4', 'nationality', 'preferences_json',
            'idempotency_key', 'request_hash'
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

CREATE INDEX hotel_guests_corporate_account_idx
    ON hotel_guests (tenant_id, corporate_account_id)
    WHERE corporate_account_id IS NOT NULL;

CREATE INDEX hotel_guests_merged_into_idx
    ON hotel_guests (tenant_id, merged_into_guest_id)
    WHERE merged_into_guest_id IS NOT NULL;

CREATE FUNCTION assert_hotel_guest_profile_refs()
RETURNS TRIGGER AS $$
DECLARE
    ref_tenant UUID;
    target_is_merged BOOLEAN;
BEGIN
    IF NEW.corporate_account_id IS NOT NULL THEN
        SELECT tenant_id INTO ref_tenant
        FROM hotel_corporate_accounts
        WHERE id = NEW.corporate_account_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id THEN
            RAISE EXCEPTION 'Guest corporate account must belong to the same tenant.'
                USING ERRCODE = '23514';
        END IF;
    END IF;

    IF NEW.merged_into_guest_id IS NOT NULL THEN
        IF EXISTS (
            SELECT 1 FROM hotel_guests
            WHERE merged_into_guest_id = NEW.id
        ) THEN
            RAISE EXCEPTION 'A guest profile with merged duplicates cannot be merged again.'
                USING ERRCODE = '23514';
        END IF;
        SELECT tenant_id, merged_into_guest_id IS NOT NULL
          INTO ref_tenant, target_is_merged
          FROM hotel_guests
         WHERE id = NEW.merged_into_guest_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id OR target_is_merged THEN
            RAISE EXCEPTION 'Merged guest target must be an unmerged guest in the same tenant.'
                USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_guests_profile_refs
    BEFORE INSERT OR UPDATE OF tenant_id, corporate_account_id, merged_into_guest_id
    ON hotel_guests
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_guest_profile_refs();

CREATE FUNCTION assert_reservation_guest_is_active()
RETURNS TRIGGER AS $$
DECLARE
    guest_tenant UUID;
    merged_into UUID;
BEGIN
    SELECT tenant_id, merged_into_guest_id
      INTO guest_tenant, merged_into
      FROM hotel_guests
     WHERE id = NEW.guest_id
     FOR KEY SHARE;
    IF guest_tenant IS DISTINCT FROM NEW.tenant_id OR merged_into IS NOT NULL THEN
        RAISE EXCEPTION 'Reservation guest must be an active profile in the same tenant.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_reservations_active_guest
    BEFORE INSERT OR UPDATE OF guest_id ON hotel_reservations
    FOR EACH ROW EXECUTE FUNCTION assert_reservation_guest_is_active();

DO $$
BEGIN
    ALTER TABLE hotel_corporate_accounts ENABLE ROW LEVEL SECURITY;
    ALTER TABLE hotel_corporate_accounts FORCE ROW LEVEL SECURITY;
    CREATE POLICY hotel_corporate_accounts_select
        ON hotel_corporate_accounts FOR SELECT
        USING (tenant_id = current_tenant_id());
    CREATE POLICY hotel_corporate_accounts_insert
        ON hotel_corporate_accounts FOR INSERT
        WITH CHECK (tenant_id = current_tenant_id());
    CREATE POLICY hotel_corporate_accounts_update
        ON hotel_corporate_accounts FOR UPDATE
        USING (tenant_id = current_tenant_id())
        WITH CHECK (tenant_id = current_tenant_id());
    CREATE POLICY hotel_corporate_accounts_delete
        ON hotel_corporate_accounts FOR DELETE
        USING (tenant_id = current_tenant_id());
END $$;

CREATE TRIGGER trg_audit_hotel_corporate_accounts
    AFTER INSERT OR UPDATE OR DELETE ON hotel_corporate_accounts
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

GRANT SELECT, INSERT, UPDATE, DELETE ON hotel_corporate_accounts TO app_user;
