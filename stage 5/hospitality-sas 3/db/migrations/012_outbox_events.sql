-- =====================================================================
-- 012_outbox_events.sql
-- =====================================================================

CREATE TABLE outbox_events (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id           UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    event_type          TEXT NOT NULL,
    payload             JSONB NOT NULL,
    retry_count         INT NOT NULL DEFAULT 0,
    processed_at        TIMESTAMPTZ,
    dead_lettered_at    TIMESTAMPTZ,
    last_error          TEXT,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Partial index: the worker only ever scans unprocessed, non-dead-lettered
-- rows, so this index stays small regardless of table growth.
CREATE INDEX idx_outbox_unprocessed ON outbox_events (created_at)
    WHERE processed_at IS NULL AND dead_lettered_at IS NULL;

ALTER TABLE outbox_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE outbox_events FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON outbox_events
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON outbox_events
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON outbox_events
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());

-- NOTE: the background dispatcher (OutboxDispatcherService) processes
-- events across ALL tenants in one polling loop — it runs outside any
-- single request's tenant context, so it needs BYPASSRLS-equivalent
-- access rather than pretending to be "no tenant". See
-- OutboxDispatcherService.cs for how its connection is configured.
