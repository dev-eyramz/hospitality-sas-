-- =====================================================================
-- 021_kitchen_tickets.sql
-- An order fans out into one kitchen ticket PER STATION its line items
-- touch — a burger-and-salad order becomes a Grill ticket and a Salad
-- ticket, so each station only sees its own work, while the order as a
-- whole tracks completion across all of them (see KitchenTicketService).
-- =====================================================================

CREATE TABLE kitchen_tickets (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_id        UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    venue_id        UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    station_id      UUID REFERENCES kitchen_stations(id),  -- NULL = unrouted (menu item has no station assigned)
    -- TEXT + CHECK, not a native Postgres ENUM — see 010_shift_swap_requests.sql
    -- for why (round 6 fixed this exact mistake elsewhere; not repeating it here).
    status          TEXT NOT NULL DEFAULT 'New'
                        CHECK (status IN ('New', 'InProgress', 'Ready', 'Bumped', 'Voided')),
    fired_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    started_at      TIMESTAMPTZ,
    ready_at        TIMESTAMPTZ,
    bumped_at       TIMESTAMPTZ
);

CREATE INDEX idx_kitchen_tickets_tenant_order ON kitchen_tickets (tenant_id, order_id);
-- The query a KDS screen runs constantly: "active tickets for my station".
CREATE INDEX idx_kitchen_tickets_station_active ON kitchen_tickets (station_id, fired_at)
    WHERE status NOT IN ('Bumped', 'Voided');

CREATE TRIGGER trg_kitchen_tickets_venue_tenant_check
    BEFORE INSERT OR UPDATE ON kitchen_tickets
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

-- order_id must belong to the same tenant/venue as the ticket.
CREATE OR REPLACE FUNCTION assert_kitchen_ticket_order_same_tenant_venue()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM orders
        WHERE id = NEW.order_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'order_id % does not belong to tenant %/venue %', NEW.order_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_kitchen_tickets_order_check
    BEFORE INSERT OR UPDATE ON kitchen_tickets
    FOR EACH ROW EXECUTE FUNCTION assert_kitchen_ticket_order_same_tenant_venue();

ALTER TABLE kitchen_tickets ENABLE ROW LEVEL SECURITY;
ALTER TABLE kitchen_tickets FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON kitchen_tickets FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON kitchen_tickets FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON kitchen_tickets FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON kitchen_tickets FOR DELETE USING (tenant_id = current_tenant_id());

-- NOTE: no audit trigger here, unlike orders/shift_assignments. Ticket
-- status changes happen many times per minute during service —
-- accountability-grade audit logging (audit_logs) is for
-- financial/labor/compliance-relevant changes, and kitchen ticket
-- churn would mostly be noise in that trail. Deliberate omission, not
-- an oversight.

-- ---------------------------------------------------------------------
CREATE TABLE kitchen_ticket_line_items (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    ticket_id           UUID NOT NULL REFERENCES kitchen_tickets(id) ON DELETE CASCADE,
    order_line_item_id  UUID NOT NULL REFERENCES order_line_items(id) ON DELETE CASCADE,
    UNIQUE (ticket_id, order_line_item_id)
);

CREATE INDEX idx_kitchen_ticket_line_items_ticket ON kitchen_ticket_line_items (ticket_id);

ALTER TABLE kitchen_ticket_line_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE kitchen_ticket_line_items FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON kitchen_ticket_line_items FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON kitchen_ticket_line_items FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON kitchen_ticket_line_items FOR DELETE USING (tenant_id = current_tenant_id());
