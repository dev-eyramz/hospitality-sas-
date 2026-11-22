-- =====================================================================
-- 059_storefront_orders_and_recurring.sql
-- Closes two of the open items from PHASE3_STOREFRONT_NOTES.md:
--
-- 1. Individual CustomerAccounts had no way to actually place an
--    order — this ties the existing orders table (019) to
--    customer_accounts (058), the same additive way 027_order_tips.sql
--    tied served_by_staff_member_id onto orders after the fact.
--    Deliberately NOT a new order table: Individual storefront orders
--    ARE ordinary orders (same kitchen tickets, same payment flow,
--    same inventory draw via OrderService) — the only thing that was
--    missing was knowing WHICH customer_account placed one.
-- 2. "Recurring or one-time" bookings for Individual customers.
--    One-time already maps onto a plain order once (1) exists. This
--    adds customer_recurring_order_templates: a saved
--    venue+line-items+active-days template a customer can re-trigger
--    into a real order (PlaceFromTemplateAsync in CustomerOrderService
--    calls the same OrderService.PlaceOrderAsync as a normal checkout).
--    This mirrors meal_plan_schedules (055) in spirit — a schedule
--    definition, not an autonomous order generator — because nothing
--    in this codebase runs a background job that would generate
--    orders unattended; see CustomerOrderService's doc comment.
-- =====================================================================

ALTER TABLE orders ADD COLUMN customer_account_id UUID REFERENCES customer_accounts(id) ON DELETE SET NULL;

-- Nullable, like served_by_staff_member_id in 027: not every order
-- comes from a storefront CustomerAccount (dine-in/POS orders rung in
-- by staff have none), and Team-entity orders deliberately stay on
-- the existing MealOrder/ContractEntity/EntityMember path (055) rather
-- than this column — this is the Individual-customer path only.
CREATE OR REPLACE FUNCTION assert_order_customer_account_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.customer_account_id IS NULL THEN
        RETURN NEW;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM customer_accounts WHERE id = NEW.customer_account_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'customer_account_id % does not belong to tenant %', NEW.customer_account_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_orders_customer_account_tenant_check
    BEFORE INSERT OR UPDATE ON orders
    FOR EACH ROW EXECUTE FUNCTION assert_order_customer_account_same_tenant();

CREATE INDEX idx_orders_customer_account ON orders (tenant_id, customer_account_id) WHERE customer_account_id IS NOT NULL;

-- ---------------------------------------------------------------------
-- Recurring order templates — Individual CustomerAccounts only (Team
-- recurring bookings already have meal_plan_schedules + MealOrder, see
-- 055). A template is a saved shape ("my usual Tuesday/Thursday
-- order from the downtown venue") a customer re-triggers into a real
-- order; it does not place orders by itself.
-- ---------------------------------------------------------------------
CREATE TABLE customer_recurring_order_templates (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id             UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    customer_account_id   UUID NOT NULL REFERENCES customer_accounts(id) ON DELETE CASCADE,
    venue_id              UUID NOT NULL REFERENCES venues(id) ON DELETE CASCADE,
    name                  TEXT NOT NULL,
    fulfillment_type      TEXT NOT NULL CHECK (fulfillment_type IN ('DineIn', 'Pickup', 'Delivery')),
    -- [{menuItemId, quantity, notes}] — same shape as OrderLineRequest
    -- in OrderService, kept as jsonb for the same "line items are a
    -- compact nested shape, not worth a child table for a draft
    -- template" reasoning meal_plan_schedules already uses for its
    -- menu_items column.
    line_items            JSONB NOT NULL,
    -- Comma-separated weekday names, same representation and same set
    -- of values as meal_plan_schedules.active_days (055) for
    -- consistency across the two "recurring" concepts in this schema.
    active_days           TEXT NOT NULL DEFAULT 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY',
    delivery_street       TEXT,
    delivery_city         TEXT,
    delivery_region       TEXT,
    delivery_postal_code  TEXT,
    delivery_country      TEXT,
    delivery_notes        TEXT,
    is_active             BOOLEAN NOT NULL DEFAULT TRUE,
    last_placed_at        TIMESTAMPTZ,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at            TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_customer_recurring_templates_account ON customer_recurring_order_templates (tenant_id, customer_account_id);

CREATE OR REPLACE FUNCTION assert_recurring_template_refs_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM customer_accounts WHERE id = NEW.customer_account_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'customer_account_id % does not belong to tenant %', NEW.customer_account_id, NEW.tenant_id;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM venues WHERE id = NEW.venue_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'venue_id % does not belong to tenant %', NEW.venue_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_recurring_templates_refs_same_tenant
    BEFORE INSERT OR UPDATE ON customer_recurring_order_templates
    FOR EACH ROW EXECUTE FUNCTION assert_recurring_template_refs_same_tenant();

ALTER TABLE customer_recurring_order_templates ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_recurring_order_templates FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customer_recurring_order_templates FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customer_recurring_order_templates FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON customer_recurring_order_templates FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customer_recurring_order_templates FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON customer_recurring_order_templates TO app_user;
