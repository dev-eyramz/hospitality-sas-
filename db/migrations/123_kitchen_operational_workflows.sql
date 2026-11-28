CREATE TABLE kitchen_production_entries (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    production_date     DATE NOT NULL,
    menu_item_id        UUID NOT NULL REFERENCES menu_items(id) ON DELETE RESTRICT,
    planned_quantity   INT NOT NULL DEFAULT 0 CHECK (planned_quantity >= 0),
    cooked_quantity    INT NOT NULL DEFAULT 0 CHECK (cooked_quantity >= 0),
    ready_quantity     INT NOT NULL DEFAULT 0 CHECK (ready_quantity >= 0),
    served_quantity    INT NOT NULL DEFAULT 0 CHECK (served_quantity >= 0),
    leftover_quantity  INT NOT NULL DEFAULT 0 CHECK (leftover_quantity >= 0),
    due_at              TIMESTAMPTZ,
    notes               VARCHAR(2000),
    updated_by_user_id  UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    updated_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_kitchen_production_quantities CHECK (
        ready_quantity + served_quantity + leftover_quantity <= cooked_quantity
    ),
    CONSTRAINT uq_kitchen_production_entry UNIQUE (
        tenant_id, venue_id, production_date, menu_item_id
    )
);

CREATE TRIGGER trg_kitchen_production_venue_tenant_check
    BEFORE INSERT OR UPDATE ON kitchen_production_entries
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();

CREATE OR REPLACE FUNCTION assert_kitchen_production_menu_item_same_venue()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM menu_items
        WHERE id = NEW.menu_item_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'menu_item_id % does not belong to tenant %/venue %',
            NEW.menu_item_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_kitchen_production_menu_item_check
    BEFORE INSERT OR UPDATE ON kitchen_production_entries
    FOR EACH ROW EXECUTE FUNCTION assert_kitchen_production_menu_item_same_venue();

ALTER TABLE kitchen_production_entries ENABLE ROW LEVEL SECURITY;
ALTER TABLE kitchen_production_entries FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON kitchen_production_entries
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON kitchen_production_entries
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON kitchen_production_entries
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

CREATE TABLE kitchen_manual_tickets (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id            UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    station_id          UUID REFERENCES kitchen_stations(id) ON DELETE SET NULL,
    menu_item_id        UUID REFERENCES menu_items(id) ON DELETE SET NULL,
    title               VARCHAR(200) NOT NULL,
    quantity            INT NOT NULL DEFAULT 1 CHECK (quantity > 0),
    instructions        VARCHAR(2000),
    status              TEXT NOT NULL DEFAULT 'New'
                            CHECK (status IN ('New', 'InProgress', 'Ready', 'Bumped', 'Voided')),
    due_at              TIMESTAMPTZ,
    created_by_user_id  UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    started_at          TIMESTAMPTZ,
    ready_at            TIMESTAMPTZ,
    bumped_at           TIMESTAMPTZ,
    voided_at           TIMESTAMPTZ,
    void_reason         VARCHAR(500)
);

CREATE INDEX idx_kitchen_manual_tickets_venue_created
    ON kitchen_manual_tickets (tenant_id, venue_id, created_at DESC);
CREATE INDEX idx_kitchen_manual_tickets_station_active
    ON kitchen_manual_tickets (station_id, created_at)
    WHERE status NOT IN ('Bumped', 'Voided');

CREATE OR REPLACE FUNCTION assert_kitchen_manual_ticket_links_same_venue()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.station_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM kitchen_stations
        WHERE id = NEW.station_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'station_id % does not belong to tenant %/venue %',
            NEW.station_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    IF NEW.menu_item_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM menu_items
        WHERE id = NEW.menu_item_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'menu_item_id % does not belong to tenant %/venue %',
            NEW.menu_item_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_kitchen_manual_ticket_venue_check
    BEFORE INSERT OR UPDATE ON kitchen_manual_tickets
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();
CREATE TRIGGER trg_kitchen_manual_ticket_links_check
    BEFORE INSERT OR UPDATE ON kitchen_manual_tickets
    FOR EACH ROW EXECUTE FUNCTION assert_kitchen_manual_ticket_links_same_venue();

ALTER TABLE kitchen_manual_tickets ENABLE ROW LEVEL SECURITY;
ALTER TABLE kitchen_manual_tickets FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON kitchen_manual_tickets
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON kitchen_manual_tickets
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON kitchen_manual_tickets
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

CREATE TABLE kitchen_team_messages (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    venue_id        UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    ticket_id       UUID REFERENCES kitchen_tickets(id) ON DELETE SET NULL,
    order_id        UUID REFERENCES orders(id) ON DELETE SET NULL,
    manual_ticket_id UUID REFERENCES kitchen_manual_tickets(id) ON DELETE SET NULL,
    author_user_id  UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    author_name     VARCHAR(320) NOT NULL,
    message         VARCHAR(2000) NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_kitchen_team_messages_venue_created
    ON kitchen_team_messages (tenant_id, venue_id, created_at DESC);
CREATE INDEX idx_kitchen_team_messages_ticket_created
    ON kitchen_team_messages (tenant_id, ticket_id, created_at DESC)
    WHERE ticket_id IS NOT NULL;

CREATE OR REPLACE FUNCTION assert_kitchen_message_links_same_venue()
RETURNS TRIGGER AS $$
BEGIN
    IF (NEW.ticket_id IS NOT NULL)::INT + (NEW.order_id IS NOT NULL)::INT
        + (NEW.manual_ticket_id IS NOT NULL)::INT > 1 THEN
        RAISE EXCEPTION 'A kitchen message can link to only one context';
    END IF;
    IF NEW.ticket_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM kitchen_tickets
        WHERE id = NEW.ticket_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'ticket_id % does not belong to tenant %/venue %',
            NEW.ticket_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    IF NEW.order_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM orders
        WHERE id = NEW.order_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'order_id % does not belong to tenant %/venue %',
            NEW.order_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    IF NEW.manual_ticket_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM kitchen_manual_tickets
        WHERE id = NEW.manual_ticket_id AND tenant_id = NEW.tenant_id AND venue_id = NEW.venue_id
    ) THEN
        RAISE EXCEPTION 'manual_ticket_id % does not belong to tenant %/venue %',
            NEW.manual_ticket_id, NEW.tenant_id, NEW.venue_id;
    END IF;
    IF NEW.ticket_id IS NOT NULL AND NEW.order_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM kitchen_tickets
        WHERE id = NEW.ticket_id AND order_id = NEW.order_id
    ) THEN
        RAISE EXCEPTION 'ticket_id % does not belong to order_id %', NEW.ticket_id, NEW.order_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_kitchen_team_message_venue_check
    BEFORE INSERT OR UPDATE ON kitchen_team_messages
    FOR EACH ROW EXECUTE FUNCTION assert_venue_same_tenant();
CREATE TRIGGER trg_kitchen_team_message_links_check
    BEFORE INSERT OR UPDATE ON kitchen_team_messages
    FOR EACH ROW EXECUTE FUNCTION assert_kitchen_message_links_same_venue();

ALTER TABLE kitchen_team_messages ENABLE ROW LEVEL SECURITY;
ALTER TABLE kitchen_team_messages FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON kitchen_team_messages
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON kitchen_team_messages
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
