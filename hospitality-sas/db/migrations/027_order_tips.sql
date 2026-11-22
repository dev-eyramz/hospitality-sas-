-- =====================================================================
-- 027_order_tips.sql
-- Tips were entirely unmodeled — a real gap for a hospitality system
-- specifically. Kept deliberately narrow: captures the tip amount and
-- who served the order, NOT a full tip-pooling/distribution engine
-- (splitting pooled tips across multiple staff by hours or points is
-- real algorithmic complexity, flagged as backlog back when
-- staff_compensation was built in round 9 and still out of scope
-- here — this gives a tenant the DATA a tip-pool distribution feature
-- would need, without building the distribution logic itself).
-- =====================================================================

ALTER TABLE orders ADD COLUMN tip_amount NUMERIC(10,2) NOT NULL DEFAULT 0 CHECK (tip_amount >= 0);

-- Nullable: not every order has an identifiable server (a pure
-- pickup/online order might not), and this is deliberately NOT a hard
-- requirement for placing an order — it can be set at placement time
-- (a server rings in the order) or afterward (a tip added at payment).
ALTER TABLE orders ADD COLUMN served_by_staff_member_id UUID REFERENCES staff_members(id);

CREATE OR REPLACE FUNCTION assert_order_server_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.served_by_staff_member_id IS NULL THEN
        RETURN NEW;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM staff_members WHERE id = NEW.served_by_staff_member_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'served_by_staff_member_id % does not belong to tenant %', NEW.served_by_staff_member_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_orders_server_tenant_check
    BEFORE INSERT OR UPDATE ON orders
    FOR EACH ROW EXECUTE FUNCTION assert_order_server_same_tenant();

CREATE INDEX idx_orders_served_by ON orders (tenant_id, served_by_staff_member_id) WHERE served_by_staff_member_id IS NOT NULL;
