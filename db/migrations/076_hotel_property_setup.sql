ALTER TABLE room_types
    ADD COLUMN amenities_json JSONB NOT NULL DEFAULT '[]'::jsonb,
    ADD CONSTRAINT ck_room_types_amenities_array
        CHECK (jsonb_typeof(amenities_json) = 'array');

ALTER TABLE rooms
    ADD COLUMN features_json JSONB NOT NULL DEFAULT '[]'::jsonb,
    ADD CONSTRAINT ck_rooms_features_array
        CHECK (jsonb_typeof(features_json) = 'array');

ALTER TABLE night_audits
    ADD COLUMN report_snapshot_json JSONB,
    ADD COLUMN closed_by_user_id UUID;

CREATE TABLE hotel_rate_plans (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    code TEXT NOT NULL,
    name TEXT NOT NULL,
    currency_code TEXT NOT NULL REFERENCES iso_currencies(code),
    cancellation_policy_json JSONB,
    effective_from DATE NOT NULL,
    effective_to DATE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (effective_to IS NULL OR effective_to >= effective_from),
    UNIQUE (tenant_id, venue_id, code)
);

CREATE TABLE hotel_seasonal_rates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    rate_plan_id UUID NOT NULL REFERENCES hotel_rate_plans(id) ON DELETE RESTRICT,
    room_type_id UUID NOT NULL REFERENCES room_types(id) ON DELETE RESTRICT,
    effective_from DATE NOT NULL,
    effective_to DATE NOT NULL,
    nightly_rate NUMERIC(18,4) NOT NULL CHECK (nightly_rate >= 0),
    currency_code TEXT NOT NULL REFERENCES iso_currencies(code),
    minimum_nights INTEGER NOT NULL DEFAULT 1 CHECK (minimum_nights > 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (effective_to >= effective_from)
);

ALTER TABLE hotel_seasonal_rates
    ADD CONSTRAINT ex_hotel_seasonal_rates_no_overlap
    EXCLUDE USING gist (
        tenant_id WITH =,
        rate_plan_id WITH =,
        room_type_id WITH =,
        daterange(effective_from, effective_to, '[]') WITH &&
    );

ALTER TABLE hotel_reservations
    ADD COLUMN rate_plan_id UUID REFERENCES hotel_rate_plans(id) ON DELETE RESTRICT,
    ADD COLUMN rate_snapshot_json JSONB;

CREATE FUNCTION assert_hotel_reservation_rate_plan()
RETURNS TRIGGER AS $$
DECLARE
    plan_tenant UUID;
    plan_venue UUID;
    plan_currency TEXT;
BEGIN
    IF NEW.rate_plan_id IS NOT NULL THEN
        SELECT tenant_id, venue_id, currency_code
          INTO plan_tenant, plan_venue, plan_currency
          FROM hotel_rate_plans
         WHERE id = NEW.rate_plan_id;
        IF plan_tenant IS DISTINCT FROM NEW.tenant_id OR
           plan_venue IS DISTINCT FROM NEW.venue_id OR
           plan_currency IS DISTINCT FROM NEW.currency_code THEN
            RAISE EXCEPTION 'Reservation rate plan must match its tenant, venue, and currency.'
                USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_reservations_rate_plan_ref
    BEFORE INSERT OR UPDATE OF tenant_id, venue_id, currency_code, rate_plan_id
    ON hotel_reservations
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_reservation_rate_plan();

CREATE TABLE hotel_charge_codes (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    gl_account_id UUID NOT NULL REFERENCES chart_of_accounts(id) ON DELETE RESTRICT,
    code TEXT NOT NULL,
    name TEXT NOT NULL,
    category TEXT NOT NULL CHECK (
        category IN ('RoomRevenue','Tax','ServiceCharge','OtherRevenue','DepositLiability')),
    is_taxable BOOLEAN NOT NULL DEFAULT FALSE,
    requires_approval_for_adjustment BOOLEAN NOT NULL DEFAULT TRUE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    UNIQUE (tenant_id, venue_id, code)
);

CREATE TABLE hotel_charge_rules (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    charge_code_id UUID NOT NULL REFERENCES hotel_charge_codes(id) ON DELETE RESTRICT,
    rule_type TEXT NOT NULL CHECK (rule_type IN ('Tax','ServiceCharge')),
    calculation_type TEXT NOT NULL CHECK (calculation_type IN ('Percentage','FixedPerNight')),
    calculation_basis TEXT NOT NULL CHECK (calculation_basis IN ('RoomRevenue','PrecedingCharges')),
    rate NUMERIC(18,6) NOT NULL CHECK (rate >= 0),
    effective_from DATE NOT NULL,
    effective_to DATE,
    is_inclusive BOOLEAN NOT NULL DEFAULT FALSE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    sequence INTEGER NOT NULL DEFAULT 1 CHECK (sequence > 0),
    CHECK (effective_to IS NULL OR effective_to >= effective_from),
    CHECK (calculation_type != 'Percentage' OR rate <= 100)
);

ALTER TABLE hotel_charge_rules
    ADD CONSTRAINT ex_hotel_charge_rules_no_overlap
    EXCLUDE USING gist (
        tenant_id WITH =,
        venue_id WITH =,
        charge_code_id WITH =,
        daterange(effective_from, COALESCE(effective_to, 'infinity'::date), '[]') WITH &&
    ) WHERE (is_active);

CREATE TABLE folio_payments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    folio_id UUID NOT NULL REFERENCES guest_folios(id) ON DELETE RESTRICT,
    journal_entry_id UUID REFERENCES journal_entries(id) ON DELETE RESTRICT,
    idempotency_key UUID NOT NULL,
    request_hash TEXT NOT NULL,
    amount NUMERIC(18,4) NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL REFERENCES iso_currencies(code),
    payment_method TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Posted' CHECK (status IN ('Posted','Voided','Refunded')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    voided_at TIMESTAMPTZ,
    void_reason TEXT,
    UNIQUE (tenant_id, idempotency_key),
    CHECK ((status = 'Voided' AND voided_at IS NOT NULL AND void_reason IS NOT NULL)
        OR status != 'Voided')
);

CREATE FUNCTION assert_hotel_property_setup_refs()
RETURNS TRIGGER AS $$
DECLARE
    ref_tenant UUID;
    ref_venue UUID;
    room_tenant UUID;
    room_venue UUID;
    plan_currency TEXT;
    room_currency TEXT;
BEGIN
    IF TG_TABLE_NAME = 'hotel_rate_plans' THEN
        SELECT tenant_id INTO ref_tenant FROM venues WHERE id = NEW.venue_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id THEN
            RAISE EXCEPTION 'Rate plan venue must belong to the same tenant.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'hotel_seasonal_rates' THEN
        SELECT tenant_id, venue_id, currency_code
          INTO ref_tenant, ref_venue, plan_currency
          FROM hotel_rate_plans WHERE id = NEW.rate_plan_id;
        SELECT tenant_id, venue_id, currency_code
          INTO room_tenant, room_venue, room_currency
          FROM room_types WHERE id = NEW.room_type_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id OR
           room_tenant IS DISTINCT FROM NEW.tenant_id OR
           ref_venue IS DISTINCT FROM room_venue OR
           plan_currency IS DISTINCT FROM NEW.currency_code OR
           room_currency IS DISTINCT FROM NEW.currency_code THEN
            RAISE EXCEPTION 'Seasonal rate plan, room type, and currency must match tenant and venue.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'hotel_charge_codes' THEN
        SELECT tenant_id, venue_id INTO ref_tenant, ref_venue
          FROM chart_of_accounts WHERE id = NEW.gl_account_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id OR
           (ref_venue IS NOT NULL AND ref_venue IS DISTINCT FROM NEW.venue_id) THEN
            RAISE EXCEPTION 'Charge code GL account must belong to the same tenant and venue.'
                USING ERRCODE = '23514';
        END IF;
        SELECT tenant_id INTO ref_tenant FROM venues WHERE id = NEW.venue_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id THEN
            RAISE EXCEPTION 'Charge code venue must belong to the same tenant.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'hotel_charge_rules' THEN
        SELECT tenant_id, venue_id INTO ref_tenant, ref_venue
          FROM hotel_charge_codes WHERE id = NEW.charge_code_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id OR
           ref_venue IS DISTINCT FROM NEW.venue_id THEN
            RAISE EXCEPTION 'Charge rule and charge code must belong to the same tenant and venue.'
                USING ERRCODE = '23514';
        END IF;
    ELSIF TG_TABLE_NAME = 'folio_payments' THEN
        SELECT tenant_id, currency_code INTO ref_tenant, plan_currency
          FROM guest_folios WHERE id = NEW.folio_id;
        IF ref_tenant IS DISTINCT FROM NEW.tenant_id OR
           plan_currency IS DISTINCT FROM NEW.currency_code THEN
            RAISE EXCEPTION 'Folio payment tenant and currency must match its folio.'
                USING ERRCODE = '23514';
        END IF;
        IF NEW.journal_entry_id IS NOT NULL THEN
            SELECT tenant_id INTO ref_tenant FROM journal_entries WHERE id = NEW.journal_entry_id;
            IF ref_tenant IS DISTINCT FROM NEW.tenant_id THEN
                RAISE EXCEPTION 'Folio payment journal must belong to the same tenant.'
                    USING ERRCODE = '23514';
            END IF;
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_rate_plans_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_rate_plans
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_property_setup_refs();
CREATE TRIGGER hotel_seasonal_rates_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_seasonal_rates
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_property_setup_refs();
CREATE TRIGGER hotel_charge_codes_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_charge_codes
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_property_setup_refs();
CREATE TRIGGER hotel_charge_rules_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_charge_rules
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_property_setup_refs();
CREATE TRIGGER folio_payments_tenant_refs
    BEFORE INSERT OR UPDATE ON folio_payments
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_property_setup_refs();

DO $$
DECLARE table_name TEXT;
BEGIN
    FOREACH table_name IN ARRAY ARRAY[
        'hotel_rate_plans', 'hotel_seasonal_rates', 'hotel_charge_codes',
        'hotel_charge_rules', 'folio_payments'
    ]
    LOOP
        EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', table_name);
        EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_select ON %I FOR SELECT USING (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_insert ON %I FOR INSERT WITH CHECK (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_update ON %I FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_delete ON %I FOR DELETE USING (tenant_id = current_tenant_id())', table_name);
    END LOOP;
END $$;

CREATE TRIGGER trg_audit_hotel_rate_plans
    AFTER INSERT OR UPDATE OR DELETE ON hotel_rate_plans
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_seasonal_rates
    AFTER INSERT OR UPDATE OR DELETE ON hotel_seasonal_rates
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_charge_codes
    AFTER INSERT OR UPDATE OR DELETE ON hotel_charge_codes
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_charge_rules
    AFTER INSERT OR UPDATE OR DELETE ON hotel_charge_rules
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_folio_payments
    AFTER INSERT OR UPDATE OR DELETE ON folio_payments
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

GRANT SELECT, INSERT, UPDATE, DELETE ON
    hotel_rate_plans, hotel_seasonal_rates, hotel_charge_codes, hotel_charge_rules, folio_payments
TO app_user;
