CREATE TABLE entity_credit_top_up_payments (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id uuid NOT NULL,
    provider text NOT NULL,
    provider_payment_intent_id text,
    amount numeric(18,4) NOT NULL CHECK (amount > 0),
    currency text NOT NULL CHECK (char_length(currency) = 3),
    status text NOT NULL DEFAULT 'PENDING'
        CHECK (status IN ('PENDING', 'SUCCEEDED', 'FAILED')),
    failure_reason text,
    created_at timestamptz NOT NULL DEFAULT now(),
    succeeded_at timestamptz,
    CONSTRAINT uq_entity_credit_top_up_payments_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT fk_entity_credit_top_up_payments_entity
        FOREIGN KEY (tenant_id, contract_entity_id)
        REFERENCES contract_entities (tenant_id, id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX idx_entity_credit_top_up_payments_provider_reference
    ON entity_credit_top_up_payments (tenant_id, provider, provider_payment_intent_id)
    WHERE provider_payment_intent_id IS NOT NULL;

CREATE INDEX idx_entity_credit_top_up_payments_entity_created
    ON entity_credit_top_up_payments (tenant_id, contract_entity_id, created_at DESC);

ALTER TABLE entity_credit_top_up_payments ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_credit_top_up_payments FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_entity_credit_top_up_payments ON entity_credit_top_up_payments
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON entity_credit_top_up_payments TO app_user;
