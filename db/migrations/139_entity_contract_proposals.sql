CREATE TABLE entity_contract_proposals (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id uuid NOT NULL,
    terms_json jsonb NOT NULL CHECK (jsonb_typeof(terms_json) = 'object'),
    status text NOT NULL DEFAULT 'PENDING'
        CHECK (status IN ('PENDING', 'APPROVED', 'REJECTED')),
    review_note text CHECK (review_note IS NULL OR char_length(review_note) <= 1000),
    reviewed_by_user_id uuid,
    created_at timestamptz NOT NULL DEFAULT now(),
    reviewed_at timestamptz,
    CONSTRAINT uq_entity_contract_proposals_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT fk_entity_contract_proposals_entity
        FOREIGN KEY (tenant_id, contract_entity_id)
        REFERENCES contract_entities (tenant_id, id) ON DELETE CASCADE
);

CREATE INDEX idx_entity_contract_proposals_entity_created
    ON entity_contract_proposals (tenant_id, contract_entity_id, created_at DESC);

CREATE UNIQUE INDEX idx_entity_contract_proposals_one_pending_per_entity
    ON entity_contract_proposals (tenant_id, contract_entity_id)
    WHERE status = 'PENDING';

ALTER TABLE entity_contract_proposals ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_contract_proposals FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_entity_contract_proposals ON entity_contract_proposals
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON entity_contract_proposals TO app_user;
