-- =====================================================================
-- 019_orders.sql
-- =====================================================================

-- TEXT + CHECK for all status/type columns below, not native Postgres
-- ENUM types — see the note in 010_shift_swap_requests.sql for why.

-- ---------------------------------------------------------------------
-- Per-venue, per-day order numbering. An earlier draft of this
-- migration used one global sequence formatted with a venue prefix —
-- unique, but not what a real POS receipt printer expects ("Order #14"
-- resetting each morning). This version uses a proper counter table
-- with an atomic upsert, race-safe under concurrent order placement.
--
-- SCOPE LIMITATION, STATED PLAINLY: "day" here is the UTC calendar
-- day, not the venue's local calendar day. A venue in a timezone where
-- local midnight doesn't align with UTC midnight will see its counter
-- roll over at the wrong local time (e.g. mid-afternoon or mid-service
-- for some timezones). Fixing this properly needs an IANA timezone
-- field on `venues` (doesn't exist yet) and using that offset instead
-- of CURRENT_DATE. Flagging rather than silently shipping the
-- UTC-day assumption as if it were venue-local.
-- ---------------------------------------------------------------------
CREATE TABLE order_number_counters (
    venue_id        UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    order_date      DATE NOT NULL,
    last_number     INT NOT NULL DEFAULT 0,
    PRIMARY KEY (venue_id, order_date)
);

CREATE OR REPLACE FUNCTION next_order_number(p_venue_id UUID, p_order_date DATE)
RETURNS INT AS $$
DECLARE
    v_number INT;
BEGIN
    -- Atomic upsert: INSERT ... ON CONFLICT DO UPDATE is a single
    -- statement Postgres executes under a row-level lock, so two
    -- concurrent orders for the same venue on the same day can never
    -- both get the same number — same atomicity principle as the
    -- inventory decrement and the shift-overlap exclusion constraint
    -- elsewhere in this codebase.
    INSERT INTO order_number_counters (venue_id, order_date, last_number)
    VALUES (p_venue_id, p_order_date, 1)
    ON CONFLICT (venue_id, order_date)
    DO UPDATE SET last_number = order_number_counters.last_number + 1
    RETURNING last_number INTO v_number;
    RETURN v_number;
END;
$$ LANGUAGE plpgsql;

CREATE TABLE orders (
    id                      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id               UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id                UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    order_date              DATE NOT NULL,      -- the day bucket next_order_number() was called with; stored explicitly so the unique index below is stable even if placed_at's time-of-day is near a UTC day boundary
    order_number            INT NOT NULL,        -- per (venue_id, order_date), NOT globally unique — see order_number_counters above

    fulfillment_type        TEXT NOT NULL CHECK (fulfillment_type IN ('DineIn', 'Pickup', 'Delivery')),
    channel                 TEXT NOT NULL CHECK (channel IN ('InPerson', 'Online')),
    status                  TEXT NOT NULL DEFAULT 'Placed'
                                CHECK (status IN ('Placed', 'Confirmed', 'Preparing', 'Ready', 'OutForDelivery', 'Completed', 'Cancelled')),

    dining_table_id         UUID REFERENCES dining_tables(id),
    customer_name           TEXT,
    customer_phone          TEXT,

    -- Structured delivery address, not a single free-text blob — lets
    -- a future delivery-dispatch integration (backlog) route without
    -- re-parsing a string. Latitude/longitude are nullable and NOT
    -- populated by this backend — geocoding a street address is an
    -- external API integration (backlog), not something to fake here;
    -- these columns exist to RECEIVE that signal once it's wired up,
    -- same pattern as time_clock_entries.device_attestation.
    delivery_street         TEXT,
    delivery_city           TEXT,
    delivery_region         TEXT,   -- state / province
    delivery_postal_code    TEXT,
    delivery_country        TEXT,
    delivery_notes          TEXT,   -- buzzer code, gate instructions, etc — distinct from order-level notes
    delivery_latitude       NUMERIC(9,6),
    delivery_longitude      NUMERIC(9,6),

    subtotal                NUMERIC(10,2) NOT NULL DEFAULT 0 CHECK (subtotal >= 0),
    tax                     NUMERIC(10,2) NOT NULL DEFAULT 0 CHECK (tax >= 0),
    total                   NUMERIC(10,2) NOT NULL DEFAULT 0 CHECK (total >= 0),
    payment_status          TEXT NOT NULL DEFAULT 'Unpaid' CHECK (payment_status IN ('Unpaid', 'Paid', 'Refunded')),

    placed_at               TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ready_at                TIMESTAMPTZ,
    completed_at            TIMESTAMPTZ,
    cancelled_at            TIMESTAMPTZ,
    cancellation_reason     TEXT,

    -- Fulfillment-type-specific fields are required/forbidden by type,
    -- caught here rather than trusted to application code alone.
    CHECK (fulfillment_type != 'DineIn' OR dining_table_id IS NOT NULL),
    CHECK (fulfillment_type = 'DineIn' OR dining_table_id IS NULL),
    CHECK (fulfillment_type != 'Delivery' OR delivery_street IS NOT NULL)
);

CREATE UNIQUE INDEX idx_orders_tenant_venue_date_number ON orders (tenant_id, venue_id, order_date, order_number);
CREATE INDEX idx_orders_tenant_venue_status ON orders (tenant_id, venue_id, status, placed_at DESC);

CREATE TRIGGER trg_orders_venue_tenant_check
    BEFORE INSERT OR UPDATE ON orders
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

-- dining_table_id must belong to the same tenant AND venue as the order.
CREATE OR REPLACE FUNCTION assert_dining_table_same_tenant_venue()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.dining_table_id IS NULL THEN
        RETURN NEW;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM dining_tables
        WHERE id = NEW.dining_table_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'dining_table_id % does not belong to tenant %/venue %', NEW.dining_table_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_orders_dining_table_check
    BEFORE INSERT OR UPDATE ON orders
    FOR EACH ROW EXECUTE FUNCTION assert_dining_table_same_tenant_venue();

ALTER TABLE orders ENABLE ROW LEVEL SECURITY;
ALTER TABLE orders FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON orders FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON orders FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON orders FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON orders FOR DELETE USING (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_orders
    AFTER INSERT OR UPDATE OR DELETE ON orders
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

-- order_number_counters is NOT tenant-scoped by RLS deliberately — it
-- has no tenant_id column at all (venue_id is enough, and every venue
-- already belongs to exactly one tenant via its own RLS). It's only
-- ever touched through next_order_number(), never queried directly by
-- application code, so this is a low-risk simplification rather than
-- a gap — but noting it explicitly rather than leaving it implicit.

-- ---------------------------------------------------------------------
CREATE TABLE order_line_items (
    id                          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id                   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_id                    UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    menu_item_id                UUID NOT NULL REFERENCES menu_items(id),
    menu_item_name_snapshot     TEXT NOT NULL,
    quantity                    INT NOT NULL CHECK (quantity > 0),
    unit_price                  NUMERIC(10,2) NOT NULL CHECK (unit_price >= 0),
    line_total                  NUMERIC(10,2) NOT NULL CHECK (line_total >= 0),
    notes                       TEXT
);

CREATE INDEX idx_order_line_items_order ON order_line_items (order_id);

ALTER TABLE order_line_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE order_line_items FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON order_line_items FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON order_line_items FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON order_line_items FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON order_line_items FOR DELETE USING (tenant_id = current_tenant_id());

-- Back-fill the FK on stock_movements now that orders exists (016 left
-- reference_order_id as a bare UUID column for exactly this reason).
ALTER TABLE stock_movements
    ADD CONSTRAINT fk_stock_movements_order FOREIGN KEY (reference_order_id) REFERENCES orders(id) ON DELETE SET NULL;
