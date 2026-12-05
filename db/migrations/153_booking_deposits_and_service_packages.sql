ALTER TABLE reservations
    DROP CONSTRAINT IF EXISTS reservations_status_check,
    ADD CONSTRAINT reservations_status_check
        CHECK (status IN ('PaymentPending', 'Requested', 'Confirmed', 'Seated', 'Completed', 'Cancelled', 'NoShow')),
    ADD COLUMN service_package_id UUID,
    ADD COLUMN service_package_snapshot_json JSONB,
    ADD COLUMN service_total NUMERIC(12,2) NOT NULL DEFAULT 0 CHECK (service_total >= 0),
    ADD COLUMN deposit_required_amount NUMERIC(12,2) NOT NULL DEFAULT 0 CHECK (deposit_required_amount >= 0),
    ADD COLUMN deposit_collected_amount NUMERIC(12,2) NOT NULL DEFAULT 0 CHECK (deposit_collected_amount >= 0),
    ADD COLUMN no_show_fee_amount NUMERIC(12,2) NOT NULL DEFAULT 0 CHECK (no_show_fee_amount >= 0),
    ADD COLUMN payment_hold_expires_at TIMESTAMPTZ;

ALTER TABLE hotel_reservations
    DROP CONSTRAINT IF EXISTS hotel_reservations_status_check,
    ADD CONSTRAINT hotel_reservations_status_check
        CHECK (status IN ('Reserved', 'PaymentPending', 'CheckedIn', 'CheckedOut', 'Cancelled', 'NoShow')),
    ADD COLUMN payment_hold_expires_at TIMESTAMPTZ;

CREATE TABLE tenant_booking_payment_settings (
    tenant_id UUID PRIMARY KEY REFERENCES tenants(id) ON DELETE CASCADE,
    table_deposit_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    table_deposit_calculation_type TEXT NOT NULL DEFAULT 'Percentage'
        CHECK (table_deposit_calculation_type IN ('Fixed', 'Percentage')),
    table_deposit_value NUMERIC(12,2) NOT NULL DEFAULT 50
        CHECK (table_deposit_value >= 0 AND table_deposit_value <= 100000000),
    table_no_show_fee_calculation_type TEXT NOT NULL DEFAULT 'Percentage'
        CHECK (table_no_show_fee_calculation_type IN ('Fixed', 'Percentage')),
    table_no_show_fee_value NUMERIC(12,2) NOT NULL DEFAULT 0
        CHECK (table_no_show_fee_value >= 0 AND table_no_show_fee_value <= 100000000),
    payment_hold_minutes INT NOT NULL DEFAULT 15 CHECK (payment_hold_minutes BETWEEN 1 AND 1440),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE reservation_service_packages (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    description TEXT,
    price NUMERIC(12,2) NOT NULL CHECK (price >= 0),
    pricing_basis TEXT NOT NULL DEFAULT 'PerGuest' CHECK (pricing_basis IN ('PerGuest', 'PerBooking')),
    currency_code TEXT NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_reservation_service_packages_tenant_venue_name UNIQUE (tenant_id, venue_id, name)
);

CREATE INDEX idx_reservation_service_packages_tenant_venue_active
    ON reservation_service_packages (tenant_id, venue_id, is_active, name);

ALTER TABLE reservations
    ADD CONSTRAINT fk_reservations_service_package
        FOREIGN KEY (service_package_id) REFERENCES reservation_service_packages(id) ON DELETE SET NULL;

CREATE TABLE reservation_service_package_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    package_id UUID NOT NULL REFERENCES reservation_service_packages(id) ON DELETE CASCADE,
    menu_item_id UUID NOT NULL REFERENCES menu_items(id) ON DELETE RESTRICT,
    quantity INT NOT NULL CHECK (quantity > 0),
    quantity_basis TEXT NOT NULL DEFAULT 'PerGuest' CHECK (quantity_basis IN ('PerGuest', 'PerBooking')),
    CONSTRAINT uq_reservation_service_package_items_package_menu UNIQUE (tenant_id, package_id, menu_item_id)
);

CREATE TABLE booking_payment_attempts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    booking_type TEXT NOT NULL CHECK (booking_type IN ('TableReservation', 'HotelReservation')),
    reservation_id UUID REFERENCES reservations(id) ON DELETE RESTRICT,
    hotel_reservation_id UUID REFERENCES hotel_reservations(id) ON DELETE RESTRICT,
    provider TEXT NOT NULL,
    provider_payment_intent_id TEXT,
    channel TEXT NOT NULL,
    partner_code TEXT,
    account_number_protected TEXT,
    account_name TEXT,
    amount NUMERIC(12,2) NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Succeeded', 'Failed', 'Expired', 'RefundPending', 'Refunded', 'ManualRefundDue')),
    failure_reason TEXT,
    hold_expires_at TIMESTAMPTZ NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    succeeded_at TIMESTAMPTZ,
    no_show_fee_amount NUMERIC(12,2) NOT NULL DEFAULT 0 CHECK (no_show_fee_amount >= 0),
    refund_amount NUMERIC(12,2) NOT NULL DEFAULT 0 CHECK (refund_amount >= 0),
    refund_reference TEXT,
    refund_failure_reason TEXT,
    refunded_at TIMESTAMPTZ,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_booking_payment_attempt_booking_reference CHECK (
        (booking_type = 'TableReservation' AND reservation_id IS NOT NULL AND hotel_reservation_id IS NULL)
        OR (booking_type = 'HotelReservation' AND hotel_reservation_id IS NOT NULL AND reservation_id IS NULL)
    )
);

CREATE INDEX idx_booking_payment_attempts_tenant_status_expiry
    ON booking_payment_attempts (tenant_id, status, hold_expires_at);
CREATE INDEX idx_booking_payment_attempts_provider_intent
    ON booking_payment_attempts (provider, provider_payment_intent_id)
    WHERE provider_payment_intent_id IS NOT NULL;
CREATE INDEX idx_booking_payment_attempts_reservation
    ON booking_payment_attempts (tenant_id, reservation_id)
    WHERE reservation_id IS NOT NULL;
CREATE INDEX idx_booking_payment_attempts_hotel_reservation
    ON booking_payment_attempts (tenant_id, hotel_reservation_id)
    WHERE hotel_reservation_id IS NOT NULL;

CREATE OR REPLACE FUNCTION assert_reservation_package_item_tenant()
RETURNS TRIGGER AS $$
DECLARE
    package_tenant_id UUID;
    package_venue_id UUID;
    item_tenant_id UUID;
    item_venue_id UUID;
BEGIN
    SELECT tenant_id, venue_id INTO package_tenant_id, package_venue_id
    FROM reservation_service_packages WHERE id = NEW.package_id;
    SELECT tenant_id, venue_id INTO item_tenant_id, item_venue_id
    FROM menu_items WHERE id = NEW.menu_item_id;

    IF package_tenant_id IS NULL OR item_tenant_id IS NULL
       OR package_tenant_id <> NEW.tenant_id OR item_tenant_id <> NEW.tenant_id
       OR package_venue_id <> item_venue_id THEN
        RAISE EXCEPTION 'Reservation package items must use menu items from the same tenant and venue';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE FUNCTION assert_reservation_package_tenant()
RETURNS TRIGGER AS $$
DECLARE
    package_tenant_id UUID;
    package_venue_id UUID;
BEGIN
    IF NEW.service_package_id IS NULL THEN
        RETURN NEW;
    END IF;

    SELECT tenant_id, venue_id INTO package_tenant_id, package_venue_id
    FROM reservation_service_packages WHERE id = NEW.service_package_id;
    IF package_tenant_id IS NULL OR package_tenant_id <> NEW.tenant_id OR package_venue_id <> NEW.venue_id THEN
        RAISE EXCEPTION 'Reservation service package must belong to the same tenant and venue';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE FUNCTION assert_booking_payment_attempt_tenant()
RETURNS TRIGGER AS $$
DECLARE
    booking_tenant_id UUID;
    booking_venue_id UUID;
BEGIN
    IF NEW.booking_type = 'TableReservation' THEN
        SELECT tenant_id, venue_id INTO booking_tenant_id, booking_venue_id
        FROM reservations WHERE id = NEW.reservation_id;
    ELSE
        SELECT tenant_id, venue_id INTO booking_tenant_id, booking_venue_id
        FROM hotel_reservations WHERE id = NEW.hotel_reservation_id;
    END IF;

    IF booking_tenant_id IS NULL OR booking_tenant_id <> NEW.tenant_id OR booking_venue_id <> NEW.venue_id THEN
        RAISE EXCEPTION 'Booking payment attempt must belong to the same tenant and venue as its booking';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_reservations_service_package_tenant_check
    BEFORE INSERT OR UPDATE ON reservations
    FOR EACH ROW EXECUTE FUNCTION assert_reservation_package_tenant();
CREATE TRIGGER trg_reservation_service_packages_venue_tenant_check
    BEFORE INSERT OR UPDATE ON reservation_service_packages
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();
CREATE TRIGGER trg_reservation_service_package_items_tenant_check
    BEFORE INSERT OR UPDATE ON reservation_service_package_items
    FOR EACH ROW EXECUTE FUNCTION assert_reservation_package_item_tenant();
CREATE TRIGGER trg_booking_payment_attempts_venue_tenant_check
    BEFORE INSERT OR UPDATE ON booking_payment_attempts
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();
CREATE TRIGGER trg_booking_payment_attempts_booking_tenant_check
    BEFORE INSERT OR UPDATE ON booking_payment_attempts
    FOR EACH ROW EXECUTE FUNCTION assert_booking_payment_attempt_tenant();

ALTER TABLE tenant_booking_payment_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_booking_payment_settings FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_booking_payment_settings FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_booking_payment_settings FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_booking_payment_settings FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON tenant_booking_payment_settings FOR DELETE USING (tenant_id = current_tenant_id());

ALTER TABLE reservation_service_packages ENABLE ROW LEVEL SECURITY;
ALTER TABLE reservation_service_packages FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON reservation_service_packages FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON reservation_service_packages FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON reservation_service_packages FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON reservation_service_packages FOR DELETE USING (tenant_id = current_tenant_id());

ALTER TABLE reservation_service_package_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE reservation_service_package_items FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON reservation_service_package_items FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON reservation_service_package_items FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON reservation_service_package_items FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON reservation_service_package_items FOR DELETE USING (tenant_id = current_tenant_id());

ALTER TABLE booking_payment_attempts ENABLE ROW LEVEL SECURITY;
ALTER TABLE booking_payment_attempts FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON booking_payment_attempts FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON booking_payment_attempts FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON booking_payment_attempts FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON booking_payment_attempts FOR DELETE USING (tenant_id = current_tenant_id());
