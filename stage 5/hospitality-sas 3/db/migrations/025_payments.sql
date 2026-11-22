-- =====================================================================
-- 025_payments.sql
-- =====================================================================

CREATE TABLE payments (
    id                          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id                   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_id                    UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    provider                    TEXT NOT NULL DEFAULT 'Stripe',
    provider_payment_intent_id  TEXT,
    amount                      NUMERIC(10,2) NOT NULL CHECK (amount >= 0),
    currency                    TEXT NOT NULL DEFAULT 'usd',
    -- TEXT + CHECK, not a native Postgres ENUM — see 010_shift_swap_requests.sql.
    status                      TEXT NOT NULL DEFAULT 'Pending'
                                    CHECK (status IN ('Pending', 'Succeeded', 'Failed', 'Refunded', 'Cancelled')),
    failure_reason              TEXT,
    created_at                  TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    succeeded_at                TIMESTAMPTZ,
    refunded_at                 TIMESTAMPTZ
);

CREATE INDEX idx_payments_tenant_order ON payments (tenant_id, order_id);
CREATE UNIQUE INDEX idx_payments_provider_intent ON payments (provider, provider_payment_intent_id)
    WHERE provider_payment_intent_id IS NOT NULL;

CREATE OR REPLACE FUNCTION assert_payment_order_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM orders WHERE id = NEW.order_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'order_id % does not belong to tenant %', NEW.order_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_payments_tenant_check
    BEFORE INSERT OR UPDATE ON payments
    FOR EACH ROW EXECUTE FUNCTION assert_payment_order_same_tenant();

ALTER TABLE payments ENABLE ROW LEVEL SECURITY;
ALTER TABLE payments FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON payments FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON payments FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON payments FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_payments
    AFTER INSERT OR UPDATE OR DELETE ON payments
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
