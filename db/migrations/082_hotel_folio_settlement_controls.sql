ALTER TABLE hotel_corporate_accounts
    ADD COLUMN customer_id UUID REFERENCES customers(id) ON DELETE RESTRICT;

CREATE UNIQUE INDEX hotel_corporate_accounts_customer_uq
    ON hotel_corporate_accounts (tenant_id, customer_id)
    WHERE customer_id IS NOT NULL;

CREATE TABLE hotel_folio_refunds (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    folio_id UUID NOT NULL REFERENCES guest_folios(id) ON DELETE RESTRICT,
    payment_id UUID NOT NULL REFERENCES folio_payments(id) ON DELETE RESTRICT,
    amount NUMERIC(18,4) NOT NULL CHECK (amount > 0),
    reason TEXT NOT NULL CHECK (length(trim(reason)) BETWEEN 1 AND 500),
    journal_entry_id UUID NOT NULL REFERENCES journal_entries(id) ON DELETE RESTRICT,
    idempotency_key UUID NOT NULL,
    request_hash TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, idempotency_key)
);

CREATE TABLE hotel_folio_deposit_applications (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    folio_id UUID NOT NULL REFERENCES guest_folios(id) ON DELETE RESTRICT,
    payment_id UUID NOT NULL REFERENCES folio_payments(id) ON DELETE RESTRICT,
    amount NUMERIC(18,4) NOT NULL CHECK (amount > 0),
    journal_entry_id UUID NOT NULL REFERENCES journal_entries(id) ON DELETE RESTRICT,
    idempotency_key UUID NOT NULL,
    request_hash TEXT NOT NULL,
    applied_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, idempotency_key)
);

CREATE TABLE hotel_folio_adjustment_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    folio_id UUID NOT NULL REFERENCES guest_folios(id) ON DELETE RESTRICT,
    action_type TEXT NOT NULL CHECK (action_type IN ('Adjustment','Void')),
    folio_window_id UUID REFERENCES hotel_folio_windows(id) ON DELETE RESTRICT,
    charge_code_id UUID REFERENCES hotel_charge_codes(id) ON DELETE RESTRICT,
    charge_id UUID REFERENCES folio_charges(id) ON DELETE RESTRICT,
    amount NUMERIC(18,4) NOT NULL,
    description TEXT NOT NULL CHECK (length(trim(description)) BETWEEN 1 AND 250),
    reason TEXT NOT NULL CHECK (length(trim(reason)) BETWEEN 1 AND 500),
    status TEXT NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Approved','Rejected')),
    requested_by_user_id UUID NOT NULL,
    decided_by_user_id UUID,
    decision_reason TEXT,
    posted_charge_id UUID REFERENCES folio_charges(id) ON DELETE RESTRICT,
    journal_entry_id UUID REFERENCES journal_entries(id) ON DELETE RESTRICT,
    idempotency_key UUID NOT NULL,
    request_hash TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    decided_at TIMESTAMPTZ,
    UNIQUE (tenant_id, idempotency_key),
    CHECK (
        (action_type = 'Adjustment' AND folio_window_id IS NOT NULL AND charge_code_id IS NOT NULL
            AND charge_id IS NULL AND amount <> 0) OR
        (action_type = 'Void' AND folio_window_id IS NULL AND charge_code_id IS NULL
            AND charge_id IS NOT NULL AND amount = 0)
    ),
    CHECK ((status = 'Pending' AND decided_by_user_id IS NULL AND decided_at IS NULL) OR
           (status <> 'Pending' AND decided_by_user_id IS NOT NULL AND decided_at IS NOT NULL)),
    CHECK ((status = 'Approved') = (journal_entry_id IS NOT NULL)),
    CHECK (((status = 'Approved') AND action_type = 'Adjustment') = (posted_charge_id IS NOT NULL))
);

CREATE TABLE hotel_folio_settlements (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    folio_id UUID NOT NULL REFERENCES guest_folios(id) ON DELETE RESTRICT,
    settlement_type TEXT NOT NULL CHECK (settlement_type IN ('DirectPayment','CityLedger','ZeroBalanceClose')),
    amount NUMERIC(18,4) NOT NULL CHECK (amount >= 0),
    ar_invoice_id UUID REFERENCES ar_invoices(id) ON DELETE RESTRICT,
    idempotency_key UUID NOT NULL,
    request_hash TEXT NOT NULL,
    settled_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK ((settlement_type = 'CityLedger') = (ar_invoice_id IS NOT NULL)),
    CHECK (settlement_type <> 'CityLedger' OR amount > 0),
    UNIQUE (tenant_id, folio_id),
    UNIQUE (tenant_id, idempotency_key)
);

DO $$
DECLARE table_name TEXT;
BEGIN
    FOREACH table_name IN ARRAY ARRAY[
        'hotel_folio_refunds',
        'hotel_folio_deposit_applications',
        'hotel_folio_adjustment_requests',
        'hotel_folio_settlements'
    ]
    LOOP
        EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', table_name);
        EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_select ON %I FOR SELECT USING (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_insert ON %I FOR INSERT WITH CHECK (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_update ON %I FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_delete ON %I FOR DELETE USING (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON %I TO app_user', table_name);
    END LOOP;
END $$;

CREATE FUNCTION assert_hotel_corporate_customer_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.customer_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM customers customer
         WHERE customer.id = NEW.customer_id AND customer.tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Corporate finance customer must belong to the same tenant.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_corporate_customer_tenant_ref
    BEFORE INSERT OR UPDATE OF tenant_id, customer_id ON hotel_corporate_accounts
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_corporate_customer_tenant();

CREATE FUNCTION assert_hotel_folio_settlement_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM guest_folios folio
         WHERE folio.id = NEW.folio_id AND folio.tenant_id = NEW.tenant_id
    ) OR (NEW.ar_invoice_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM ar_invoices invoice
         WHERE invoice.id = NEW.ar_invoice_id AND invoice.tenant_id = NEW.tenant_id
    )) THEN
        RAISE EXCEPTION 'Hotel folio settlement references must belong to the same tenant.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_folio_settlements_tenant_ref
    BEFORE INSERT OR UPDATE ON hotel_folio_settlements
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_folio_settlement_tenant();

CREATE FUNCTION assert_hotel_folio_adjustment_refs()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM guest_folios folio
         WHERE folio.id = NEW.folio_id AND folio.tenant_id = NEW.tenant_id
    ) OR (NEW.charge_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM folio_charges charge
         WHERE charge.id = NEW.charge_id
           AND charge.folio_id = NEW.folio_id
           AND charge.tenant_id = NEW.tenant_id
    )) OR (NEW.folio_window_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM hotel_folio_windows folio_window
         WHERE folio_window.id = NEW.folio_window_id
           AND folio_window.folio_id = NEW.folio_id
           AND folio_window.tenant_id = NEW.tenant_id
    )) OR (NEW.charge_code_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM hotel_charge_codes charge_code
        JOIN guest_folios folio ON folio.id = NEW.folio_id
        JOIN hotel_reservations reservation ON reservation.id = folio.reservation_id
         WHERE charge_code.id = NEW.charge_code_id
           AND charge_code.tenant_id = NEW.tenant_id
           AND charge_code.venue_id = reservation.venue_id
    )) OR (NEW.posted_charge_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM folio_charges charge
         WHERE charge.id = NEW.posted_charge_id
           AND charge.folio_id = NEW.folio_id
           AND charge.tenant_id = NEW.tenant_id
    )) OR (NEW.journal_entry_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM journal_entries entry
         WHERE entry.id = NEW.journal_entry_id
           AND entry.tenant_id = NEW.tenant_id
    )) THEN
        RAISE EXCEPTION 'Hotel folio adjustment references must belong to the same tenant and folio.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_folio_adjustments_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_folio_adjustment_requests
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_folio_adjustment_refs();

CREATE FUNCTION assert_hotel_folio_payment_movement_refs()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM guest_folios folio
         WHERE folio.id = NEW.folio_id AND folio.tenant_id = NEW.tenant_id
    ) OR NOT EXISTS (
        SELECT 1 FROM folio_payments payment
         WHERE payment.id = NEW.payment_id
           AND payment.folio_id = NEW.folio_id
           AND payment.tenant_id = NEW.tenant_id
    ) OR NOT EXISTS (
        SELECT 1 FROM journal_entries entry
         WHERE entry.id = NEW.journal_entry_id
           AND entry.tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Hotel folio payment movement references must belong to the same tenant and folio.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_folio_refunds_payment_refs
    BEFORE INSERT OR UPDATE ON hotel_folio_refunds
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_folio_payment_movement_refs();
CREATE TRIGGER hotel_folio_deposit_applications_payment_refs
    BEFORE INSERT OR UPDATE ON hotel_folio_deposit_applications
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_folio_payment_movement_refs();

CREATE TRIGGER trg_audit_hotel_folio_refunds
    AFTER INSERT OR UPDATE OR DELETE ON hotel_folio_refunds
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_folio_deposit_applications
    AFTER INSERT OR UPDATE OR DELETE ON hotel_folio_deposit_applications
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_folio_adjustment_requests
    AFTER INSERT OR UPDATE OR DELETE ON hotel_folio_adjustment_requests
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_folio_settlements
    AFTER INSERT OR UPDATE OR DELETE ON hotel_folio_settlements
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
