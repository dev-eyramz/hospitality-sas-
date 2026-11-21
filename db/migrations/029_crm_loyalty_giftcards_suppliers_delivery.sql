-- =====================================================================
-- 029_crm_loyalty_giftcards_suppliers_delivery.sql
-- New feature modules: Customer profiles (CRM), Loyalty programs,
-- Gift cards, Supplier management with purchase orders, and
-- Delivery tracking. All tenant-scoped with RLS.
-- =====================================================================

-- =====================================================================
-- Customer profiles (CRM)
-- =====================================================================
CREATE TABLE customers (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    first_name      TEXT NOT NULL,
    last_name       TEXT NOT NULL,
    email           TEXT,
    phone           TEXT,
    tags            TEXT,                              -- comma-separated: "VIP,Regular"
    lifetime_value  NUMERIC(12,2) NOT NULL DEFAULT 0,
    visit_count     INT NOT NULL DEFAULT 0,
    notes           TEXT,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_customers_tenant ON customers (tenant_id);
CREATE INDEX idx_customers_tenant_email ON customers (tenant_id, email) WHERE email IS NOT NULL;
CREATE INDEX idx_customers_tenant_phone ON customers (tenant_id, phone) WHERE phone IS NOT NULL;

ALTER TABLE customers ENABLE ROW LEVEL SECURITY;
ALTER TABLE customers FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customers FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customers FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON customers FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customers FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_customers
    AFTER INSERT OR UPDATE OR DELETE ON customers
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

-- Customer feedback
CREATE TABLE customer_feedback (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    customer_id     UUID NOT NULL REFERENCES customers(id) ON DELETE CASCADE,
    order_id        UUID REFERENCES orders(id),
    rating          INT NOT NULL CHECK (rating BETWEEN 1 AND 5),
    comment         TEXT,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_customer_feedback_tenant ON customer_feedback (tenant_id, customer_id);

ALTER TABLE customer_feedback ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_feedback FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customer_feedback FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customer_feedback FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON customer_feedback FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customer_feedback FOR DELETE USING (tenant_id = current_tenant_id());

-- =====================================================================
-- Loyalty programs
-- =====================================================================
CREATE TABLE loyalty_programs (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name                TEXT NOT NULL,
    is_active           BOOLEAN NOT NULL DEFAULT TRUE,
    points_per_dollar   NUMERIC(10,2) NOT NULL DEFAULT 1,
    points_per_reward   INT NOT NULL DEFAULT 100,
    reward_amount       NUMERIC(10,2) NOT NULL DEFAULT 5,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_loyalty_programs_tenant_venue ON loyalty_programs (tenant_id, venue_id);

CREATE TRIGGER trg_loyalty_programs_venue_tenant_check
    BEFORE INSERT OR UPDATE ON loyalty_programs
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE loyalty_programs ENABLE ROW LEVEL SECURITY;
ALTER TABLE loyalty_programs FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON loyalty_programs FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON loyalty_programs FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON loyalty_programs FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON loyalty_programs FOR DELETE USING (tenant_id = current_tenant_id());

-- Loyalty accounts (one per customer per program)
CREATE TABLE loyalty_accounts (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    loyalty_program_id      UUID NOT NULL REFERENCES loyalty_programs(id) ON DELETE CASCADE,
    customer_id             UUID NOT NULL REFERENCES customers(id) ON DELETE CASCADE,
    points_balance          INT NOT NULL DEFAULT 0,
    lifetime_points_earned  INT NOT NULL DEFAULT 0,
    lifetime_points_redeemed INT NOT NULL DEFAULT 0,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (loyalty_program_id, customer_id)
);

CREATE INDEX idx_loyalty_accounts_tenant ON loyalty_accounts (tenant_id, customer_id);

ALTER TABLE loyalty_accounts ENABLE ROW LEVEL SECURITY;
ALTER TABLE loyalty_accounts FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON loyalty_accounts FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON loyalty_accounts FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON loyalty_accounts FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON loyalty_accounts FOR DELETE USING (tenant_id = current_tenant_id());

-- Loyalty transactions (append-only ledger)
CREATE TABLE loyalty_transactions (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    loyalty_account_id      UUID NOT NULL REFERENCES loyalty_accounts(id) ON DELETE CASCADE,
    type                    TEXT NOT NULL CHECK (type IN ('Earned', 'Redeemed', 'Adjusted', 'Expired')),
    points                  INT NOT NULL,
    reference_order_id      UUID REFERENCES orders(id),
    notes                   TEXT,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_loyalty_transactions_tenant_account ON loyalty_transactions (tenant_id, loyalty_account_id, created_at DESC);

ALTER TABLE loyalty_transactions ENABLE ROW LEVEL SECURITY;
ALTER TABLE loyalty_transactions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON loyalty_transactions FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON loyalty_transactions FOR INSERT WITH CHECK (tenant_id = current_tenant_id());

-- =====================================================================
-- Gift cards
-- =====================================================================
CREATE TABLE gift_cards (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    code                TEXT NOT NULL,
    original_amount     NUMERIC(10,2) NOT NULL CHECK (original_amount > 0),
    current_balance     NUMERIC(10,2) NOT NULL,
    status              TEXT NOT NULL DEFAULT 'Active'
                            CHECK (status IN ('Active', 'Depleted', 'Voided')),
    purchaser_name      TEXT,
    purchaser_email     TEXT,
    recipient_name      TEXT,
    recipient_email     TEXT,
    message             TEXT,
    expires_at          TIMESTAMPTZ,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, code)
);

CREATE INDEX idx_gift_cards_tenant_venue ON gift_cards (tenant_id, venue_id);
CREATE INDEX idx_gift_cards_code ON gift_cards (code);

CREATE TRIGGER trg_gift_cards_venue_tenant_check
    BEFORE INSERT OR UPDATE ON gift_cards
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE gift_cards ENABLE ROW LEVEL SECURITY;
ALTER TABLE gift_cards FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON gift_cards FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON gift_cards FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON gift_cards FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON gift_cards FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_gift_cards
    AFTER INSERT OR UPDATE OR DELETE ON gift_cards
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

-- Gift card transactions (append-only ledger)
CREATE TABLE gift_card_transactions (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    gift_card_id            UUID NOT NULL REFERENCES gift_cards(id) ON DELETE CASCADE,
    type                    TEXT NOT NULL CHECK (type IN ('Purchase', 'Redemption', 'Refund', 'Adjustment')),
    amount                  NUMERIC(10,2) NOT NULL,
    balance_after           NUMERIC(10,2) NOT NULL,
    reference_order_id      UUID REFERENCES orders(id),
    notes                   TEXT,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_gift_card_transactions_tenant_card ON gift_card_transactions (tenant_id, gift_card_id, created_at DESC);

ALTER TABLE gift_card_transactions ENABLE ROW LEVEL SECURITY;
ALTER TABLE gift_card_transactions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON gift_card_transactions FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON gift_card_transactions FOR INSERT WITH CHECK (tenant_id = current_tenant_id());

-- =====================================================================
-- Supplier management
-- =====================================================================
CREATE TABLE suppliers (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name            TEXT NOT NULL,
    contact_name    TEXT,
    email           TEXT,
    phone           TEXT,
    address         TEXT,
    notes           TEXT,
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_suppliers_tenant ON suppliers (tenant_id);

ALTER TABLE suppliers ENABLE ROW LEVEL SECURITY;
ALTER TABLE suppliers FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON suppliers FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON suppliers FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON suppliers FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON suppliers FOR DELETE USING (tenant_id = current_tenant_id());

-- Purchase orders
CREATE TABLE purchase_orders (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id                UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    supplier_id             UUID NOT NULL REFERENCES suppliers(id) ON DELETE CASCADE,
    status                  TEXT NOT NULL DEFAULT 'Draft'
                                CHECK (status IN ('Draft', 'Submitted', 'Received', 'Cancelled')),
    total_cost              NUMERIC(12,2) NOT NULL DEFAULT 0,
    notes                   TEXT,
    expected_delivery_date  TIMESTAMPTZ NOT NULL,
    received_at             TIMESTAMPTZ,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_purchase_orders_tenant_venue ON purchase_orders (tenant_id, venue_id);
CREATE INDEX idx_purchase_orders_tenant_supplier ON purchase_orders (tenant_id, supplier_id);

CREATE OR REPLACE FUNCTION assert_supplier_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM suppliers s
        WHERE s.id = NEW.supplier_id AND s.tenant_id != NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Supplier belongs to a different tenant';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE TRIGGER trg_purchase_orders_venue_tenant_check
    BEFORE INSERT OR UPDATE ON purchase_orders
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

CREATE TRIGGER trg_purchase_orders_supplier_tenant_check
    BEFORE INSERT OR UPDATE ON purchase_orders
    FOR EACH ROW EXECUTE FUNCTION assert_supplier_same_tenant();

ALTER TABLE purchase_orders ENABLE ROW LEVEL SECURITY;
ALTER TABLE purchase_orders FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON purchase_orders FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON purchase_orders FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON purchase_orders FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON purchase_orders FOR DELETE USING (tenant_id = current_tenant_id());

-- Purchase order lines
CREATE TABLE purchase_order_lines (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    purchase_order_id       UUID NOT NULL REFERENCES purchase_orders(id) ON DELETE CASCADE,
    inventory_item_id       UUID NOT NULL REFERENCES inventory_items(id),
    quantity_ordered        NUMERIC(12,4) NOT NULL CHECK (quantity_ordered > 0),
    quantity_received       NUMERIC(12,4) NOT NULL DEFAULT 0,
    unit_cost               NUMERIC(10,4) NOT NULL,
    line_total              NUMERIC(12,2) NOT NULL
);

CREATE INDEX idx_purchase_order_lines_tenant_po ON purchase_order_lines (tenant_id, purchase_order_id);

ALTER TABLE purchase_order_lines ENABLE ROW LEVEL SECURITY;
ALTER TABLE purchase_order_lines FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON purchase_order_lines FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON purchase_order_lines FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON purchase_order_lines FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON purchase_order_lines FOR DELETE USING (tenant_id = current_tenant_id());

-- =====================================================================
-- Delivery tracking
-- =====================================================================
CREATE TABLE deliveries (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_id            UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    assigned_driver_id  UUID REFERENCES staff_members(id),
    status              TEXT NOT NULL DEFAULT 'Pending'
                            CHECK (status IN ('Pending', 'Assigned', 'InTransit', 'Delivered', 'Failed')),
    delivery_address    TEXT,
    delivery_latitude   NUMERIC(10,7),
    delivery_longitude  NUMERIC(10,7),
    driver_notes        TEXT,
    assigned_at         TIMESTAMPTZ,
    departed_at         TIMESTAMPTZ,
    delivered_at        TIMESTAMPTZ,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_deliveries_tenant_venue ON deliveries (tenant_id, venue_id);
CREATE INDEX idx_deliveries_tenant_order ON deliveries (tenant_id, order_id);
CREATE INDEX idx_deliveries_tenant_driver ON deliveries (tenant_id, assigned_driver_id) WHERE assigned_driver_id IS NOT NULL;

CREATE TRIGGER trg_deliveries_venue_tenant_check
    BEFORE INSERT OR UPDATE ON deliveries
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

ALTER TABLE deliveries ENABLE ROW LEVEL SECURITY;
ALTER TABLE deliveries FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON deliveries FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON deliveries FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON deliveries FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON deliveries FOR DELETE USING (tenant_id = current_tenant_id());

-- =====================================================================
-- Trigger function for supplier tenant check (used by purchase_orders)
-- =====================================================================
CREATE OR REPLACE FUNCTION assert_supplier_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM suppliers s
        WHERE s.id = NEW.supplier_id AND s.tenant_id != NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'Supplier belongs to a different tenant';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

-- Grant SELECT on new tables to app_user
GRANT SELECT, INSERT, UPDATE, DELETE ON customers, customer_feedback,
    loyalty_programs, loyalty_accounts, loyalty_transactions,
    gift_cards, gift_card_transactions,
    suppliers, purchase_orders, purchase_order_lines,
    deliveries TO app_user;
