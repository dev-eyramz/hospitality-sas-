ALTER TABLE tenant_payroll_settings
    ADD COLUMN week_start_day INTEGER NOT NULL DEFAULT 0
        CHECK (week_start_day BETWEEN 0 AND 6);

ALTER TABLE payroll_runs
    ADD COLUMN input_snapshot_hash TEXT,
    ADD COLUMN version BIGINT NOT NULL DEFAULT 1 CHECK (version > 0);

CREATE FUNCTION audit_tenant_payroll_settings_change()
RETURNS TRIGGER AS $$
DECLARE
    actor_id UUID;
    actor_address INET;
BEGIN
    BEGIN
        actor_id := NULLIF(current_setting('app.current_user_id', TRUE), '')::UUID;
    EXCEPTION WHEN OTHERS THEN
        actor_id := NULL;
    END;
    BEGIN
        actor_address := NULLIF(current_setting('app.current_ip', TRUE), '')::INET;
    EXCEPTION WHEN OTHERS THEN
        actor_address := NULL;
    END;

    IF TG_OP = 'DELETE' THEN
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, old_data)
        VALUES (OLD.tenant_id, TG_TABLE_NAME, OLD.tenant_id, TG_OP, actor_id, actor_address, to_jsonb(OLD));
        RETURN OLD;
    ELSIF TG_OP = 'UPDATE' THEN
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, old_data, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.tenant_id, TG_OP, actor_id, actor_address, to_jsonb(OLD), to_jsonb(NEW));
        RETURN NEW;
    ELSE
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.tenant_id, TG_OP, actor_id, actor_address, to_jsonb(NEW));
        RETURN NEW;
    END IF;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE TRIGGER trg_audit_tenant_payroll_settings
    AFTER INSERT OR UPDATE OR DELETE ON tenant_payroll_settings
    FOR EACH ROW EXECUTE FUNCTION audit_tenant_payroll_settings_change();

CREATE TRIGGER trg_audit_payroll_line_items
    AFTER INSERT OR UPDATE OR DELETE ON payroll_line_items
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
