CREATE TABLE meal_portal_otp_challenges (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contract_entity_id uuid NOT NULL REFERENCES contract_entities(id) ON DELETE CASCADE,
    member_id uuid NOT NULL REFERENCES entity_members(id) ON DELETE CASCADE,
    access_link_id uuid NOT NULL REFERENCES entity_access_links(id) ON DELETE CASCADE,
    channel text NOT NULL CHECK (channel IN ('email', 'sms')),
    code_hash text NOT NULL,
    code_salt text NOT NULL,
    code_expires_at timestamptz NOT NULL,
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    verified_at timestamptz,
    portal_token_hash text,
    portal_token_expires_at timestamptz,
    submission_used_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX idx_meal_portal_otp_member_created
    ON meal_portal_otp_challenges (tenant_id, member_id, created_at);

CREATE UNIQUE INDEX idx_meal_portal_otp_token_hash
    ON meal_portal_otp_challenges (portal_token_hash)
    WHERE portal_token_hash IS NOT NULL;

CREATE UNIQUE INDEX idx_meal_portal_otp_link_member_submission
    ON meal_portal_otp_challenges (access_link_id, member_id)
    WHERE submission_used_at IS NOT NULL;

ALTER TABLE meal_portal_otp_challenges ENABLE ROW LEVEL SECURITY;
ALTER TABLE meal_portal_otp_challenges FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_meal_portal_otp_challenges ON meal_portal_otp_challenges
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON meal_portal_otp_challenges TO app_user;
