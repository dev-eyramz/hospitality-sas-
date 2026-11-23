BEGIN;

CREATE TABLE hotel_folio_windows (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    folio_id UUID NOT NULL REFERENCES guest_folios(id) ON DELETE CASCADE,
    window_number INTEGER NOT NULL CHECK (window_number > 0),
    name TEXT NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 120),
    status TEXT NOT NULL DEFAULT 'Open' CHECK (status IN ('Open','Closed')),
    UNIQUE (tenant_id, folio_id, window_number),
    UNIQUE (tenant_id, folio_id, id),
    UNIQUE (tenant_id, id)
);

INSERT INTO hotel_folio_windows (tenant_id, folio_id, window_number, name)
SELECT tenant_id, id, 1, 'Primary'
FROM guest_folios;

ALTER TABLE folio_charges
    ADD COLUMN folio_window_id UUID,
    ADD COLUMN charge_code_id UUID REFERENCES hotel_charge_codes(id) ON DELETE RESTRICT,
    ADD COLUMN journal_entry_id UUID REFERENCES journal_entries(id) ON DELETE RESTRICT,
    ADD COLUMN idempotency_key UUID,
    ADD COLUMN business_date DATE,
    ADD COLUMN adjustment_reason TEXT,
    ADD COLUMN approved_by_user_id UUID,
    ADD COLUMN voided_at TIMESTAMPTZ,
    ADD COLUMN void_reason TEXT;

UPDATE folio_charges charge
SET folio_window_id = win.id
FROM hotel_folio_windows win
WHERE win.folio_id = charge.folio_id
  AND win.window_number = 1;

ALTER TABLE folio_charges
    ALTER COLUMN folio_window_id SET NOT NULL,
    ADD CONSTRAINT folio_charges_window_folio_fk
        FOREIGN KEY (tenant_id, folio_id, folio_window_id)
        REFERENCES hotel_folio_windows (tenant_id, folio_id, id) ON DELETE RESTRICT,
    ADD CONSTRAINT folio_charges_idempotency_pair_check
        CHECK (idempotency_key IS NULL OR business_date IS NOT NULL),
    ADD CONSTRAINT folio_charges_void_pair_check
        CHECK ((voided_at IS NULL) = (void_reason IS NULL));

CREATE UNIQUE INDEX folio_charges_tenant_idempotency_uq
    ON folio_charges (tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;
CREATE INDEX folio_charges_business_date_idx
    ON folio_charges (tenant_id, business_date, charge_type)
    WHERE voided_at IS NULL;

ALTER TABLE folio_payments
    ADD COLUMN folio_window_id UUID,
    ADD COLUMN is_deposit BOOLEAN NOT NULL DEFAULT FALSE;

UPDATE folio_payments payment
SET folio_window_id = win.id
FROM hotel_folio_windows win
WHERE win.folio_id = payment.folio_id
  AND win.window_number = 1;

ALTER TABLE folio_payments
    ALTER COLUMN folio_window_id SET NOT NULL,
    ADD CONSTRAINT folio_payments_window_folio_fk
        FOREIGN KEY (tenant_id, folio_id, folio_window_id)
        REFERENCES hotel_folio_windows (tenant_id, folio_id, id) ON DELETE RESTRICT;

CREATE TABLE hotel_folio_transfers (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    folio_id UUID NOT NULL REFERENCES guest_folios(id) ON DELETE CASCADE,
    charge_id UUID NOT NULL REFERENCES folio_charges(id) ON DELETE RESTRICT,
    from_window_id UUID NOT NULL REFERENCES hotel_folio_windows(id) ON DELETE RESTRICT,
    to_window_id UUID NOT NULL REFERENCES hotel_folio_windows(id) ON DELETE RESTRICT,
    reason TEXT NOT NULL CHECK (length(trim(reason)) BETWEEN 1 AND 500),
    idempotency_key UUID NOT NULL,
    request_hash TEXT NOT NULL,
    transferred_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, idempotency_key),
    CHECK (from_window_id <> to_window_id)
);

DO $$
DECLARE table_name TEXT;
BEGIN
    FOREACH table_name IN ARRAY ARRAY['hotel_folio_windows','hotel_folio_transfers']
    LOOP
        EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', table_name);
        EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_select ON %I FOR SELECT USING (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_insert ON %I FOR INSERT WITH CHECK (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_update ON %I FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())', table_name);
        EXECUTE format('CREATE POLICY tenant_isolation_delete ON %I FOR DELETE USING (tenant_id = current_tenant_id())', table_name);
    END LOOP;
END $$;

CREATE FUNCTION assert_hotel_folio_window_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM guest_folios folio
         WHERE folio.id = NEW.folio_id AND folio.tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Folio window must belong to the same tenant as its folio.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_folio_windows_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_folio_windows
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_folio_window_tenant();

CREATE FUNCTION assert_hotel_folio_transfer_refs()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM hotel_folio_windows source
        JOIN hotel_folio_windows target ON target.id = NEW.to_window_id
         WHERE source.id = NEW.from_window_id
           AND source.folio_id = NEW.folio_id
           AND target.folio_id = NEW.folio_id
           AND source.tenant_id = NEW.tenant_id
           AND target.tenant_id = NEW.tenant_id
    ) OR NOT EXISTS (
        SELECT 1 FROM folio_charges charge
         WHERE charge.id = NEW.charge_id
           AND charge.folio_id = NEW.folio_id
           AND charge.tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Folio transfer references must belong to the same folio and tenant.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_folio_transfers_tenant_refs
    BEFORE INSERT OR UPDATE ON hotel_folio_transfers
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_folio_transfer_refs();

GRANT SELECT, INSERT, UPDATE, DELETE ON hotel_folio_windows, hotel_folio_transfers TO app_user;

CREATE TRIGGER trg_audit_hotel_folio_windows
    AFTER INSERT OR UPDATE OR DELETE ON hotel_folio_windows
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_hotel_folio_transfers
    AFTER INSERT OR UPDATE OR DELETE ON hotel_folio_transfers
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

COMMIT;
