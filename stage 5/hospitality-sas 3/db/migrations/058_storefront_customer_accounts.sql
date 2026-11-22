-- =====================================================================
-- 058_storefront_customer_accounts.sql
-- Tenant-scoped storefront: self-service customer registration/login,
-- distinct from BOTH user_accounts (tenant staff/admins — 022) and
-- customers (the staff-facing CRM profile — 029). Same three-way split
-- reasoning as user_accounts vs staff_members in 022: a login identity
-- is not the same thing as the profile record it may eventually be
-- linked to. customer_accounts is the login identity a shopper on
-- mama-cordelia.hospitality-sas.com uses; customers is the CRM record
-- staff see in the Customers page. customer_id here is nullable and
-- populated on approval, mirroring user_accounts.staff_member_id.
--
-- Entity-type fork (Individual | Team), per product decision:
--   Individual  -> self-service, self alone. No ContractEntity needed;
--                  orders/bookings are attributed directly to this
--                  customer_account.
--   Team        -> Institution or Group (family/friends). On approval,
--                  provisions a ContractEntity (055) — Institution maps
--                  to ContractEntityType.Corporate, Group maps to
--                  ContractEntityType.Family — plus an EntityMember for
--                  the registrant as that entity's first/admin member.
--                  This reuses the entire existing meal-booking/credit-
--                  ledger/EntityAccessLink machinery rather than
--                  building parallel team-billing logic. The Team
--                  registrant is the ContractEntity's admin; additional
--                  team members are added the same way any EntityMember
--                  is today (EntityMembersPage / EntityAccessLink for
--                  link-based ordering, both already built).
--
-- Registration is PENDING until the tenant admin approves it (KYC/KYB
-- review). password_hash is NULL until approval — there is no
-- self-set password at signup by design (see PHASE3_STOREFRONT_NOTES.md):
-- approval generates a temporary credential, delivered by email/SMS,
-- with must_change_password forcing rotation on first login.
-- =====================================================================

CREATE TABLE customer_accounts (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id             UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    customer_id           UUID REFERENCES customers(id) ON DELETE SET NULL,
    contract_entity_id    UUID REFERENCES contract_entities(id) ON DELETE SET NULL,
    entity_member_id      UUID REFERENCES entity_members(id) ON DELETE SET NULL,

    entity_type           TEXT NOT NULL CHECK (entity_type IN ('Individual', 'Team')),
    -- Only meaningful when entity_type = 'Team'. Decides which
    -- ContractEntityType gets provisioned on approval.
    team_kind             TEXT CHECK (team_kind IN ('Institution', 'Group')),

    email                 TEXT NOT NULL,
    phone                 TEXT,
    password_hash         TEXT,   -- NULL until approved and credentials issued
    must_change_password  BOOLEAN NOT NULL DEFAULT TRUE,

    -- Individual identity fields
    first_name            TEXT,
    last_name             TEXT,
    -- Team identity fields
    team_name             TEXT,
    admin_name             TEXT,

    -- Free-form KYC (Individual) / KYB (Team) submission — ID type &
    -- number, DOB, address, business registration number, tax ID,
    -- etc. Deliberately jsonb, not fixed columns: KYC/KYB field
    -- requirements vary by tenant jurisdiction (same "let the tenant
    -- shape it, don't hardcode a single country's rules" posture as
    -- tenant_integration_configs elsewhere in this codebase) and this
    -- is a first cut, not a final compliance schema.
    kyc_kyb_data           JSONB,

    status                 TEXT NOT NULL DEFAULT 'PendingApproval'
                             CHECK (status IN ('PendingApproval', 'Approved', 'Rejected', 'Suspended')),
    rejected_reason        TEXT,
    approved_by            UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    approved_at            TIMESTAMPTZ,
    credentials_sent_at    TIMESTAMPTZ,

    terms_accepted_at      TIMESTAMPTZ NOT NULL,
    privacy_accepted_at    TIMESTAMPTZ NOT NULL,

    is_active              BOOLEAN NOT NULL DEFAULT TRUE,
    last_login_at          TIMESTAMPTZ,

    metadata                JSONB,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at              TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    -- One storefront identity per email per tenant, regardless of
    -- how many times a rejected applicant re-applies (re-registration
    -- after rejection updates this row rather than inserting a new
    -- one — see CustomerAccountService).
    UNIQUE (tenant_id, email)
);

CREATE INDEX idx_customer_accounts_tenant_email ON customer_accounts (tenant_id, email);
CREATE INDEX idx_customer_accounts_tenant_status ON customer_accounts (tenant_id, status);
CREATE INDEX idx_customer_accounts_contract_entity ON customer_accounts (contract_entity_id) WHERE contract_entity_id IS NOT NULL;

-- Individual accounts must never carry team fields/links, and Team
-- accounts must always carry a team_kind pre-approval. Cheaper to
-- catch this at insert time than downstream in application code.
CREATE OR REPLACE FUNCTION assert_customer_account_entity_type_shape()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.entity_type = 'Individual' THEN
        IF NEW.team_kind IS NOT NULL OR NEW.contract_entity_id IS NOT NULL THEN
            RAISE EXCEPTION 'Individual customer_accounts cannot carry team_kind or contract_entity_id';
        END IF;
    ELSIF NEW.entity_type = 'Team' THEN
        IF NEW.team_kind IS NULL THEN
            RAISE EXCEPTION 'Team customer_accounts require team_kind';
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_customer_accounts_entity_type_shape
    BEFORE INSERT OR UPDATE ON customer_accounts
    FOR EACH ROW EXECUTE FUNCTION assert_customer_account_entity_type_shape();

-- Same same-tenant guard pattern as 004/022's trigger functions,
-- applied to the three optional cross-references this table carries.
CREATE OR REPLACE FUNCTION assert_customer_account_refs_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.customer_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM customers WHERE id = NEW.customer_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'customer_id % does not belong to tenant %', NEW.customer_id, NEW.tenant_id;
    END IF;
    IF NEW.contract_entity_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM contract_entities WHERE id = NEW.contract_entity_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'contract_entity_id % does not belong to tenant %', NEW.contract_entity_id, NEW.tenant_id;
    END IF;
    IF NEW.entity_member_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM entity_members WHERE id = NEW.entity_member_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'entity_member_id % does not belong to tenant %', NEW.entity_member_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_customer_accounts_refs_same_tenant
    BEFORE INSERT OR UPDATE ON customer_accounts
    FOR EACH ROW EXECUTE FUNCTION assert_customer_account_refs_same_tenant();

ALTER TABLE customer_accounts ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_accounts FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customer_accounts FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customer_accounts FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON customer_accounts FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customer_accounts FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON customer_accounts TO app_user;

-- Redacted audit trigger — same reasoning as
-- write_audit_log_user_accounts() in 022: the generic write_audit_log()
-- does to_jsonb(NEW)/to_jsonb(OLD) on the whole row, which would put
-- password_hash and raw kyc_kyb_data (ID numbers, business reg
-- numbers) into audit_logs. Redact both.
CREATE OR REPLACE FUNCTION write_audit_log_customer_accounts()
RETURNS TRIGGER AS $$
DECLARE
    v_actor_user UUID;
    v_actor_ip   INET;
    v_correlation_id UUID;
    v_request_id UUID;
    v_device TEXT;
    v_old_redacted JSONB;
    v_new_redacted JSONB;
BEGIN
    BEGIN v_actor_user := NULLIF(current_setting('app.current_user_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN v_actor_user := NULL; END;
    BEGIN v_actor_ip := NULLIF(current_setting('app.current_ip', TRUE), '')::INET;
    EXCEPTION WHEN OTHERS THEN v_actor_ip := NULL; END;
    BEGIN v_correlation_id := NULLIF(current_setting('app.correlation_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN v_correlation_id := NULL; END;
    BEGIN v_request_id := NULLIF(current_setting('app.request_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN v_request_id := NULL; END;
    BEGIN v_device := NULLIF(current_setting('app.device_info', TRUE), '');
    EXCEPTION WHEN OTHERS THEN v_device := NULL; END;

    IF TG_OP = 'DELETE' THEN
        v_old_redacted := to_jsonb(OLD) - 'password_hash' - 'kyc_kyb_data';
        INSERT INTO audit_logs (tenant_id, table_name, record_id, action, actor_user_id, actor_ip, correlation_id, request_id, device_info, old_data, new_data)
        VALUES (OLD.tenant_id, 'customer_accounts', OLD.id, 'DELETE', v_actor_user, v_actor_ip, v_correlation_id, v_request_id, v_device, v_old_redacted, NULL);
        RETURN OLD;
    ELSIF TG_OP = 'UPDATE' THEN
        v_old_redacted := to_jsonb(OLD) - 'password_hash' - 'kyc_kyb_data';
        v_new_redacted := to_jsonb(NEW) - 'password_hash' - 'kyc_kyb_data';
        INSERT INTO audit_logs (tenant_id, table_name, record_id, action, actor_user_id, actor_ip, correlation_id, request_id, device_info, old_data, new_data)
        VALUES (NEW.tenant_id, 'customer_accounts', NEW.id, 'UPDATE', v_actor_user, v_actor_ip, v_correlation_id, v_request_id, v_device, v_old_redacted, v_new_redacted);
        RETURN NEW;
    ELSE
        v_new_redacted := to_jsonb(NEW) - 'password_hash' - 'kyc_kyb_data';
        INSERT INTO audit_logs (tenant_id, table_name, record_id, action, actor_user_id, actor_ip, correlation_id, request_id, device_info, old_data, new_data)
        VALUES (NEW.tenant_id, 'customer_accounts', NEW.id, 'INSERT', v_actor_user, v_actor_ip, v_correlation_id, v_request_id, v_device, NULL, v_new_redacted);
        RETURN NEW;
    END IF;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_customer_accounts_audit
    AFTER INSERT OR UPDATE OR DELETE ON customer_accounts
    FOR EACH ROW EXECUTE FUNCTION write_audit_log_customer_accounts();

-- ---------------------------------------------------------------------
-- KYC/KYB supporting documents — links a customer_account to one or
-- more file_uploads (043). Kept as a join table rather than a single
-- jsonb array of URLs on customer_accounts so each document has its
-- own reviewable identity (document_type, uploaded_at) independent of
-- the free-form kyc_kyb_data blob.
-- ---------------------------------------------------------------------
CREATE TABLE customer_account_documents (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id             UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    customer_account_id   UUID NOT NULL REFERENCES customer_accounts(id) ON DELETE CASCADE,
    file_upload_id        UUID NOT NULL REFERENCES file_uploads(id) ON DELETE CASCADE,
    -- ID_FRONT, ID_BACK, PROOF_OF_ADDRESS, BUSINESS_REGISTRATION,
    -- TAX_CERTIFICATE, AUTHORIZATION_LETTER, OTHER — TEXT + CHECK
    -- deliberately left open-ended (OTHER) since KYC/KYB requirements
    -- are tenant/jurisdiction-specific, unlike e.g. kitchen ticket
    -- statuses which are a fixed internal enum.
    document_type         TEXT NOT NULL,
    created_at             TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_customer_account_documents_account ON customer_account_documents (customer_account_id);

-- Defense-in-depth alongside the application-layer check in
-- CustomerAccountService.AttachDocumentAsync: even if a future code
-- path forgets the tenant/ownership check, the DB refuses to link a
-- document to a file_upload from a different tenant, or to a
-- customer_account that isn't the one already holding that file.
CREATE OR REPLACE FUNCTION assert_customer_account_document_refs()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM customer_accounts WHERE id = NEW.customer_account_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'customer_account_id % does not belong to tenant %', NEW.customer_account_id, NEW.tenant_id;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM file_uploads WHERE id = NEW.file_upload_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'file_upload_id % does not belong to tenant %', NEW.file_upload_id, NEW.tenant_id;
    END IF;
    IF EXISTS (
        SELECT 1 FROM customer_account_documents
        WHERE file_upload_id = NEW.file_upload_id AND customer_account_id != NEW.customer_account_id
    ) THEN
        RAISE EXCEPTION 'file_upload_id % is already attached to a different customer_account', NEW.file_upload_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_customer_account_documents_refs
    BEFORE INSERT OR UPDATE ON customer_account_documents
    FOR EACH ROW EXECUTE FUNCTION assert_customer_account_document_refs();

ALTER TABLE customer_account_documents ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_account_documents FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customer_account_documents FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customer_account_documents FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customer_account_documents FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, DELETE ON customer_account_documents TO app_user;

-- ---------------------------------------------------------------------
-- Refresh tokens for customer_accounts. Deliberately a SEPARATE table
-- from refresh_tokens (042) rather than a nullable second FK bolted
-- onto it — refresh_tokens.user_id is NOT NULL and references
-- user_accounts (staff/admin principals); customer principals are a
-- different subject type entirely (see PHASE3_STOREFRONT_NOTES.md on
-- why staff auth and customer auth are kept as two separate token
-- issuers rather than unified). Same hash-only-at-rest, rotate-on-use,
-- revoke-full-chain-on-reuse design as 042.
-- ---------------------------------------------------------------------
CREATE TABLE customer_refresh_tokens (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id             UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    customer_account_id   UUID NOT NULL REFERENCES customer_accounts(id) ON DELETE CASCADE,
    token_hash            TEXT NOT NULL,
    device_info           TEXT,
    created_ip            TEXT,
    expires_at            TIMESTAMPTZ NOT NULL,
    revoked_at            TIMESTAMPTZ,
    replaced_by_token_id  UUID REFERENCES customer_refresh_tokens(id) ON DELETE SET NULL,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_customer_refresh_tokens_hash ON customer_refresh_tokens (token_hash);
CREATE INDEX idx_customer_refresh_tokens_account ON customer_refresh_tokens (tenant_id, customer_account_id) WHERE revoked_at IS NULL;

ALTER TABLE customer_refresh_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE customer_refresh_tokens FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON customer_refresh_tokens FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON customer_refresh_tokens FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON customer_refresh_tokens FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON customer_refresh_tokens FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON customer_refresh_tokens TO app_user;

-- Not audited (same reasoning as refresh_tokens in 042 — a token hash
-- audit trail is pointless noise on every storefront login).
