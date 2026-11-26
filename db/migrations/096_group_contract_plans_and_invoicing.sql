-- Tenant-owned group/institution contract plan templates and postpaid invoicing.

CREATE TABLE contract_meal_plans (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name text NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 100),
    description text,
    entity_type text NOT NULL CHECK (upper(entity_type) IN ('CORPORATE', 'FAMILY', 'OTHER')),
    billing_mode text NOT NULL CHECK (upper(billing_mode) IN ('PREPAID', 'POSTPAID')),
    credit_limit numeric(14,2) NOT NULL DEFAULT 0 CHECK (credit_limit >= 0),
    currency varchar(3) NOT NULL DEFAULT 'GHS' CHECK (currency ~ '^[A-Z]{3}$'),
    allowance_amount numeric(10,2) NOT NULL DEFAULT 0 CHECK (allowance_amount >= 0),
    allowance_period text CHECK (allowance_period IS NULL OR upper(allowance_period) IN ('DAILY', 'WEEKLY', 'MONTHLY')),
    allow_excess_copay boolean NOT NULL DEFAULT false,
    cutoff_hours_before integer NOT NULL DEFAULT 14 CHECK (cutoff_hours_before BETWEEN 0 AND 168),
    meal_times_per_week integer CHECK (meal_times_per_week IS NULL OR meal_times_per_week > 0),
    meal_times_per_month integer CHECK (meal_times_per_month IS NULL OR meal_times_per_month > 0),
    active_days text NOT NULL DEFAULT 'MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY',
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_contract_meal_plans_tenant_id UNIQUE (tenant_id, id)
);

CREATE UNIQUE INDEX uq_contract_meal_plans_tenant_name
    ON contract_meal_plans (tenant_id, lower(name));
CREATE INDEX idx_contract_meal_plans_tenant_active
    ON contract_meal_plans (tenant_id, is_active, entity_type);

ALTER TABLE contract_meal_plans ENABLE ROW LEVEL SECURITY;
ALTER TABLE contract_meal_plans FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_contract_meal_plans ON contract_meal_plans
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON contract_meal_plans TO app_user;

ALTER TABLE contract_entities
    ADD COLUMN contract_meal_plan_id uuid;
ALTER TABLE contract_entities
    ADD CONSTRAINT fk_contract_entities_meal_plan_tenant
    FOREIGN KEY (tenant_id, contract_meal_plan_id)
    REFERENCES contract_meal_plans (tenant_id, id)
    ON DELETE SET NULL (contract_meal_plan_id);
CREATE INDEX idx_contract_entities_meal_plan
    ON contract_entities (tenant_id, contract_meal_plan_id)
    WHERE contract_meal_plan_id IS NOT NULL;

ALTER TABLE entity_invoices
    ADD CONSTRAINT uq_entity_invoices_tenant_id UNIQUE (tenant_id, id);
ALTER TABLE meal_orders
    ADD CONSTRAINT uq_meal_orders_tenant_id UNIQUE (tenant_id, id);

CREATE TABLE entity_invoice_meal_orders (
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    invoice_id uuid NOT NULL,
    meal_order_id uuid NOT NULL,
    PRIMARY KEY (tenant_id, invoice_id, meal_order_id),
    CONSTRAINT uq_entity_invoice_meal_order UNIQUE (tenant_id, meal_order_id),
    CONSTRAINT fk_entity_invoice_meal_orders_invoice
        FOREIGN KEY (tenant_id, invoice_id)
        REFERENCES entity_invoices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_entity_invoice_meal_orders_order
        FOREIGN KEY (tenant_id, meal_order_id)
        REFERENCES meal_orders (tenant_id, id) ON DELETE CASCADE
);
CREATE INDEX idx_entity_invoice_meal_orders_invoice
    ON entity_invoice_meal_orders (tenant_id, invoice_id);

ALTER TABLE entity_invoice_meal_orders ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_invoice_meal_orders FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_entity_invoice_meal_orders ON entity_invoice_meal_orders
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON entity_invoice_meal_orders TO app_user;

ALTER TABLE entity_invoices ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_invoices FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_entity_invoices ON entity_invoices
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

CREATE TRIGGER trg_audit_contract_meal_plans
    AFTER INSERT OR UPDATE OR DELETE ON contract_meal_plans
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
CREATE TRIGGER trg_audit_entity_invoices
    AFTER INSERT OR UPDATE OR DELETE ON entity_invoices
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
