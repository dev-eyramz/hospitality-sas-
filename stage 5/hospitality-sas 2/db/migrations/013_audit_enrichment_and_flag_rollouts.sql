-- =====================================================================
-- 013_audit_enrichment_and_flag_rollouts.sql
-- =====================================================================

-- ---------------------------------------------------------------------
-- Audit trail enrichment: correlation/request tracing, device info.
-- actor_user_id / actor_ip already existed but were never actually set
-- (see 009's comment) — this migration also updates write_audit_log()
-- to read the two new GUCs, now that CorrelationMiddleware in the API
-- layer actually sets them.
-- ---------------------------------------------------------------------
ALTER TABLE audit_logs ADD COLUMN correlation_id UUID;
ALTER TABLE audit_logs ADD COLUMN request_id UUID;
ALTER TABLE audit_logs ADD COLUMN device_info TEXT;

CREATE INDEX idx_audit_logs_correlation ON audit_logs (correlation_id) WHERE correlation_id IS NOT NULL;

CREATE OR REPLACE FUNCTION write_audit_log()
RETURNS TRIGGER AS $$
DECLARE
    v_actor_user UUID;
    v_actor_ip   INET;
    v_correlation_id UUID;
    v_request_id UUID;
    v_device TEXT;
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
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip,
                                 correlation_id, request_id, device_info, old_data)
        VALUES (OLD.tenant_id, TG_TABLE_NAME, OLD.id, 'DELETE', v_actor_user, v_actor_ip,
                v_correlation_id, v_request_id, v_device, to_jsonb(OLD));
        RETURN OLD;
    ELSIF TG_OP = 'UPDATE' THEN
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip,
                                 correlation_id, request_id, device_info, old_data, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, 'UPDATE', v_actor_user, v_actor_ip,
                v_correlation_id, v_request_id, v_device, to_jsonb(OLD), to_jsonb(NEW));
        RETURN NEW;
    ELSE
        INSERT INTO audit_logs (tenant_id, table_name, row_id, operation, actor_user_id, actor_ip,
                                 correlation_id, request_id, device_info, new_data)
        VALUES (NEW.tenant_id, TG_TABLE_NAME, NEW.id, 'INSERT', v_actor_user, v_actor_ip,
                v_correlation_id, v_request_id, v_device, to_jsonb(NEW));
        RETURN NEW;
    END IF;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

-- ---------------------------------------------------------------------
-- Feature flag rollout schema (structure only). Bucketing/eligibility
-- LOGIC for percentage rollout, country rollout, etc. is deliberately
-- NOT implemented this round — it's real product logic (consistent
-- hashing for percentage buckets, a tenant-country field that doesn't
-- exist yet, subscription-tier integration) that deserves its own pass
-- rather than being bolted on as a side effect of an audit migration.
-- This just makes room for it so the flag table doesn't need another
-- breaking migration later.
-- ---------------------------------------------------------------------
ALTER TABLE tenant_feature_flags ADD COLUMN rollout_type TEXT NOT NULL DEFAULT 'boolean'
    CHECK (rollout_type IN ('boolean', 'percentage', 'beta_tenants', 'internal_only', 'country', 'date_range'));
ALTER TABLE tenant_feature_flags ADD COLUMN rollout_config JSONB;
