CREATE UNIQUE INDEX idx_contract_entities_tenant_entity
    ON contract_entities (tenant_id, id);

CREATE TABLE entity_admin_access_links (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id uuid NOT NULL,
    token_hash text NOT NULL UNIQUE,
    expires_at timestamptz NOT NULL,
    revoked_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_entity_admin_access_links_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT fk_entity_admin_access_links_entity
        FOREIGN KEY (tenant_id, contract_entity_id)
        REFERENCES contract_entities (tenant_id, id) ON DELETE CASCADE
);

CREATE INDEX idx_entity_admin_access_links_entity
    ON entity_admin_access_links (tenant_id, contract_entity_id, created_at DESC);

CREATE TABLE entity_admin_otp_challenges (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id uuid NOT NULL,
    access_link_id uuid NOT NULL,
    channel text NOT NULL CHECK (channel IN ('email', 'sms')),
    code_hash text NOT NULL,
    code_salt text NOT NULL,
    code_expires_at timestamptz NOT NULL,
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    verified_at timestamptz,
    session_token_hash text UNIQUE,
    session_token_expires_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_entity_admin_otp_challenges_entity
        FOREIGN KEY (tenant_id, contract_entity_id)
        REFERENCES contract_entities (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_entity_admin_otp_challenges_link
        FOREIGN KEY (tenant_id, access_link_id)
        REFERENCES entity_admin_access_links (tenant_id, id) ON DELETE CASCADE
);

CREATE INDEX idx_entity_admin_otp_challenges_link_created
    ON entity_admin_otp_challenges (tenant_id, access_link_id, created_at DESC);

ALTER TABLE entity_admin_access_links ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_admin_access_links FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_entity_admin_access_links ON entity_admin_access_links
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

ALTER TABLE entity_admin_otp_challenges ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_admin_otp_challenges FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_entity_admin_otp_challenges ON entity_admin_otp_challenges
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON entity_admin_access_links TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON entity_admin_otp_challenges TO app_user;
