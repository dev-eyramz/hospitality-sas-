-- Group meal ordering: per-member budget/count allocations and approval
-- requests that do not become tenant-visible meal orders until approved.

ALTER TABLE entity_members
    ADD COLUMN personal_meal_count_limit INTEGER
        CHECK (personal_meal_count_limit IS NULL OR personal_meal_count_limit > 0);

CREATE TABLE team_meal_order_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id UUID NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    member_id UUID NOT NULL REFERENCES entity_members(id) ON DELETE CASCADE,
    requested_by_account_id UUID NOT NULL REFERENCES customer_accounts(id) ON DELETE CASCADE,
    meal_date DATE NOT NULL,
    meal_type TEXT NOT NULL,
    menu_item_id UUID,
    menu_item_name TEXT NOT NULL,
    quantity INTEGER NOT NULL CHECK (quantity BETWEEN 1 AND 20),
    unit_price NUMERIC(10,2) NOT NULL CHECK (unit_price >= 0),
    total_price NUMERIC(10,2) NOT NULL CHECK (total_price >= 0),
    status TEXT NOT NULL DEFAULT 'AWAITING_APPROVAL'
        CHECK (status IN ('AWAITING_APPROVAL', 'APPROVED', 'DECLINED', 'CANCELLED')),
    reviewed_by_account_id UUID REFERENCES customer_accounts(id) ON DELETE SET NULL,
    reviewed_at TIMESTAMPTZ,
    rejection_reason TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_team_meal_order_request_identity UNIQUE (tenant_id, id)
);

CREATE INDEX idx_team_meal_order_requests_member_period
    ON team_meal_order_requests (tenant_id, member_id, meal_date, status);
CREATE INDEX idx_team_meal_order_requests_admin_queue
    ON team_meal_order_requests (tenant_id, contract_entity_id, status, created_at);

ALTER TABLE meal_orders
    ADD COLUMN team_order_request_id UUID;
ALTER TABLE meal_orders
    ADD CONSTRAINT fk_meal_orders_team_request_tenant
    FOREIGN KEY (tenant_id, team_order_request_id)
    REFERENCES team_meal_order_requests(tenant_id, id)
    ON DELETE SET NULL (team_order_request_id);
CREATE UNIQUE INDEX uq_meal_orders_team_order_request
    ON meal_orders (team_order_request_id)
    WHERE team_order_request_id IS NOT NULL;

CREATE OR REPLACE FUNCTION assert_team_meal_order_request_refs_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM contract_entities
        WHERE id = NEW.contract_entity_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'contract_entity_id % does not belong to tenant %', NEW.contract_entity_id, NEW.tenant_id;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM entity_members
        WHERE id = NEW.member_id
          AND contract_entity_id = NEW.contract_entity_id
          AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'member_id % does not belong to contract entity %', NEW.member_id, NEW.contract_entity_id;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM customer_accounts
        WHERE id = NEW.requested_by_account_id
          AND contract_entity_id = NEW.contract_entity_id
          AND entity_member_id = NEW.member_id
          AND tenant_id = NEW.tenant_id
          AND team_role = 'Member'
    ) THEN
        RAISE EXCEPTION 'requesting account does not belong to member %', NEW.member_id;
    END IF;
    IF NEW.reviewed_by_account_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM customer_accounts
        WHERE id = NEW.reviewed_by_account_id
          AND contract_entity_id = NEW.contract_entity_id
          AND tenant_id = NEW.tenant_id
          AND team_role = 'Admin'
    ) THEN
        RAISE EXCEPTION 'reviewing account does not administer contract entity %', NEW.contract_entity_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_team_meal_order_requests_refs_same_tenant
    BEFORE INSERT OR UPDATE ON team_meal_order_requests
    FOR EACH ROW EXECUTE FUNCTION assert_team_meal_order_request_refs_same_tenant();

CREATE OR REPLACE FUNCTION assert_team_meal_order_order_request_match()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.team_order_request_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM team_meal_order_requests
        WHERE id = NEW.team_order_request_id
          AND tenant_id = NEW.tenant_id
          AND contract_entity_id = NEW.contract_entity_id
          AND member_id = NEW.member_id
    ) THEN
        RAISE EXCEPTION 'team_order_request_id % does not match the meal order tenant, contract, and member', NEW.team_order_request_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_meal_orders_team_request_match
    BEFORE INSERT OR UPDATE OF team_order_request_id, tenant_id, contract_entity_id, member_id ON meal_orders
    FOR EACH ROW EXECUTE FUNCTION assert_team_meal_order_order_request_match();

ALTER TABLE team_meal_order_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE team_meal_order_requests FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON team_meal_order_requests FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON team_meal_order_requests FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON team_meal_order_requests FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON team_meal_order_requests FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON team_meal_order_requests TO app_user;
