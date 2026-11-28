ALTER TABLE hotel_guests
    ADD COLUMN customer_account_id UUID REFERENCES customer_accounts(id) ON DELETE SET NULL;

CREATE UNIQUE INDEX hotel_guests_tenant_customer_account_uq
    ON hotel_guests (tenant_id, customer_account_id)
    WHERE customer_account_id IS NOT NULL;

CREATE FUNCTION assert_hotel_guest_customer_account_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.customer_account_id IS NOT NULL AND NOT EXISTS (
        SELECT 1
        FROM customer_accounts
        WHERE id = NEW.customer_account_id
          AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION
            'customer_account_id % does not belong to tenant %',
            NEW.customer_account_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_guest_customer_account_tenant_check
    BEFORE INSERT OR UPDATE OF customer_account_id, tenant_id ON hotel_guests
    FOR EACH ROW EXECUTE FUNCTION assert_hotel_guest_customer_account_same_tenant();
