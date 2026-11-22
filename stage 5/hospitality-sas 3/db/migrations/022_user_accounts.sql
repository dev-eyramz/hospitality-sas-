-- =====================================================================
-- 022_user_accounts.sql
-- Login identity, distinct from staff_members. Not every staff member
-- needs app access (a dishwasher might never log in); not every user
-- account needs a staff record (an owner managing the account might
-- not be scheduled for shifts). staff_member_id is nullable and links
-- them when both exist for the same person.
-- =====================================================================

CREATE TABLE user_accounts (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    staff_member_id     UUID REFERENCES staff_members(id) ON DELETE SET NULL,
    email               TEXT NOT NULL,
    password_hash       TEXT NOT NULL,
    -- TEXT + CHECK, not a native Postgres ENUM — see 010_shift_swap_requests.sql
    -- for why (round 6 fixed this mistake elsewhere; not repeating it).
    role                TEXT NOT NULL CHECK (role IN ('Owner', 'Manager', 'Staff')),
    is_active           BOOLEAN NOT NULL DEFAULT TRUE,
    last_login_at       TIMESTAMPTZ,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, email)
);

CREATE INDEX idx_user_accounts_tenant_email ON user_accounts (tenant_id, email) WHERE is_active;

-- staff_member_id, when set, must belong to the same tenant — distinct
-- from (and not to be confused with) assert_staff_role_same_tenant()
-- in 004_staff_members.sql, which checks a completely different
-- relationship (a staff member's role, not a user's linked staff
-- record). Named precisely to avoid that mixup happening again.
CREATE OR REPLACE FUNCTION assert_user_staff_member_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.staff_member_id IS NULL THEN
        RETURN NEW;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM staff_members
        WHERE id = NEW.staff_member_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'staff_member_id % does not belong to tenant %', NEW.staff_member_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_user_accounts_staff_member_tenant_check
    BEFORE INSERT OR UPDATE ON user_accounts
    FOR EACH ROW EXECUTE FUNCTION assert_user_staff_member_same_tenant();

ALTER TABLE user_accounts ENABLE ROW LEVEL SECURITY;
ALTER TABLE user_accounts FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON user_accounts FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON user_accounts FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON user_accounts FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON user_accounts FOR DELETE USING (tenant_id = current_tenant_id());

-- NOT using the generic write_audit_log() trigger here — it does
-- to_jsonb(NEW) on the whole row, which would put password_hash into
-- audit_logs. Even hashed (not plaintext), that's unnecessary exposure
-- of credential material into a second table with its own access
-- surface. This variant redacts it before logging.
CREATE OR REPLACE FUNCTION write_audit_log_user_accounts()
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
        v_old_redacted := to_jsonb(OLD) - 'password_hash';
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip,
                                 correlation_id, request_id, device_info, old_data)
        VALUES (OLD.tenant_id, TG_TABLE_NAME, OLD.id, 'DELETE', v_actor_user, v_actor_ip,
                v_correlation_id, v_request_id, v_device, v_old_redacted);
        RETURN OLD;
    ELSIF TG_OP = 'UPDATE' THEN
        v_old_redacted := to_jsonb(OLD) - 'password_hash';
        v_new_redacted := to_jsonb(NEW) - 'password_hash';
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip,
                                 correlation_id, request_id, device_info, old_data, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, 'UPDATE', v_actor_user, v_actor_ip,
                v_correlation_id, v_request_id, v_device, v_old_redacted, v_new_redacted);
        RETURN NEW;
    ELSE
        v_new_redacted := to_jsonb(NEW) - 'password_hash';
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip,
                                 correlation_id, request_id, device_info, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, 'INSERT', v_actor_user, v_actor_ip,
                v_correlation_id, v_request_id, v_device, v_new_redacted);
        RETURN NEW;
    END IF;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE TRIGGER trg_audit_user_accounts
    AFTER INSERT OR UPDATE OR DELETE ON user_accounts
    FOR EACH ROW EXECUTE FUNCTION write_audit_log_user_accounts();
