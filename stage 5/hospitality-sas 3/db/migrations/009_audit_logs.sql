-- =====================================================================
-- 009_audit_logs.sql
-- Append-only audit trail. Every write to a tenant-scoped table is
-- recorded with the acting user, IP, tenant, and a before/after diff.
-- =====================================================================

CREATE TABLE audit_logs (
    id          BIGSERIAL PRIMARY KEY,
    tenant_id   UUID,                    -- nullable: some actions (tenant creation) precede tenant scoping
    table_name  TEXT NOT NULL,
    row_id      UUID,
    operation   TEXT NOT NULL CHECK (operation IN ('INSERT','UPDATE','DELETE')),
    actor_user_id UUID,                  -- from JWT claims, set via app.current_user_id GUC (see below)
    actor_ip    INET,
    old_data    JSONB,
    new_data    JSONB,
    occurred_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_audit_logs_tenant_time ON audit_logs (tenant_id, occurred_at DESC);
CREATE INDEX idx_audit_logs_row ON audit_logs (table_name, row_id);

-- Append-only enforcement: revoke UPDATE/DELETE from app_user entirely.
-- No row in this table can ever be altered or removed by the running
-- application, only by a separate, heavily audited admin process.
REVOKE UPDATE, DELETE ON audit_logs FROM app_user;
GRANT INSERT, SELECT ON audit_logs TO app_user;

-- Generic trigger function, attached per-table below. Reads the acting
-- user and IP from session GUCs set by the app alongside
-- app.current_tenant_id (see AuditContextInterceptor in the API layer).
CREATE OR REPLACE FUNCTION write_audit_log()
RETURNS TRIGGER AS $$
DECLARE
    v_actor_user UUID;
    v_actor_ip   INET;
BEGIN
    BEGIN
        v_actor_user := NULLIF(current_setting('app.current_user_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN v_actor_user := NULL;
    END;
    BEGIN
        v_actor_ip := NULLIF(current_setting('app.current_ip', TRUE), '')::INET;
    EXCEPTION WHEN OTHERS THEN v_actor_ip := NULL;
    END;

    IF TG_OP = 'DELETE' THEN
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, old_data)
        VALUES (OLD.tenant_id, TG_TABLE_NAME, OLD.id, 'DELETE', v_actor_user, v_actor_ip, to_jsonb(OLD));
        RETURN OLD;
    ELSIF TG_OP = 'UPDATE' THEN
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, old_data, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, 'UPDATE', v_actor_user, v_actor_ip, to_jsonb(OLD), to_jsonb(NEW));
        RETURN NEW;
    ELSE
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, 'INSERT', v_actor_user, v_actor_ip, to_jsonb(NEW));
        RETURN NEW;
    END IF;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

-- Attach to every tenant-scoped table that needs a compliance trail.
-- Start with the ones that matter for labor/scheduling disputes;
-- extend to others (venues, staff_roles) as compliance needs grow.
CREATE TRIGGER trg_audit_staff_members
    AFTER INSERT OR UPDATE OR DELETE ON staff_members
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE TRIGGER trg_audit_operational_shifts
    AFTER INSERT OR UPDATE OR DELETE ON operational_shifts
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

CREATE TRIGGER trg_audit_shift_assignments
    AFTER INSERT OR UPDATE OR DELETE ON shift_assignments
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
