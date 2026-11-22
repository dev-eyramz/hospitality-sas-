-- =====================================================================
-- 045_webhook_subscriptions.sql
-- Closes the audit's "Webhook management (configure external
-- endpoints)" gap — lets a tenant register THEIR OWN endpoint to be
-- notified of THIS platform's events (order placed, payment
-- succeeded, etc.), the opposite direction from
-- tenant_payment_gateway_configs.webhook_url (which is where Eganow/
-- Hubtel/Paystack/Stripe call INTO this platform). See
-- WebhookOutboxEventSender for the delivery mechanism — it hooks into
-- the SAME outbox_events table every other async side effect
-- (SMS notifications) already uses, rather than a parallel job
-- system.
-- =====================================================================

CREATE TABLE webhook_subscriptions (
    id            UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id     UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    url           TEXT NOT NULL,
    -- HMAC-SHA256 signing secret, shown to the tenant ONCE at creation
    -- (same posture as an API key) — see WebhookSubscriptionsController.
    -- Stored plaintext today, same flagged-not-fixed gap as
    -- tenant_payment_gateway_configs' credentials (032_tenant_payment_gateway_configs.sql)
    -- and for the identical reason: no KMS integration exists yet in
    -- this codebase to encrypt it against.
    secret        TEXT NOT NULL,
    -- Comma-separated event type names (e.g. "Order.StatusChanged,Payment.Succeeded"),
    -- or the single value '*' for "every event type". Deliberately
    -- TEXT, not a normalized join table — the event-type list is
    -- small, tenant-editable as a unit, and never queried by
    -- individual event type at the DB level (WebhookOutboxEventSender
    -- loads it once per event and matches in memory).
    event_types   TEXT NOT NULL,
    is_active     BOOLEAN NOT NULL DEFAULT TRUE,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at    TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_webhook_subscriptions_tenant_active ON webhook_subscriptions (tenant_id) WHERE is_active;

ALTER TABLE webhook_subscriptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE webhook_subscriptions FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON webhook_subscriptions
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON webhook_subscriptions
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON webhook_subscriptions
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON webhook_subscriptions
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON webhook_subscriptions TO app_user;
-- app_worker (the outbox dispatcher's role — BYPASSRLS, otherwise
-- scoped to only outbox_events per migration 014's doc comment) needs
-- read access here too: WebhookOutboxEventSender has to look up every
-- tenant's active subscriptions to decide who to notify, and it runs
-- with no per-request tenant context to filter by (see
-- OutboxDispatcherService's doc comment). This is a deliberate,
-- narrow widening of app_worker's grants — SELECT only, on this one
-- additional table, for this one specific reason.
GRANT SELECT ON webhook_subscriptions TO app_worker;

-- Delivery history — lets a tenant (or platform support) actually see
-- "did my webhook fire, and what happened" instead of it being an
-- invisible fire-and-forget. Written by app_worker (the outbox
-- dispatcher's role — see OutboxDispatcherService's doc comment),
-- read by app_user via WebhookSubscriptionsController.
CREATE TABLE webhook_delivery_attempts (
    id                       UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id                UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    webhook_subscription_id  UUID NOT NULL REFERENCES webhook_subscriptions(id) ON DELETE CASCADE,
    outbox_event_id          UUID NOT NULL,
    event_type               TEXT NOT NULL,
    success                  BOOLEAN NOT NULL,
    response_status_code     INT,
    error                    TEXT,
    attempted_at             TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_webhook_delivery_attempts_subscription ON webhook_delivery_attempts (webhook_subscription_id, attempted_at DESC);

ALTER TABLE webhook_delivery_attempts ENABLE ROW LEVEL SECURITY;
ALTER TABLE webhook_delivery_attempts FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON webhook_delivery_attempts
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON webhook_delivery_attempts
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());

GRANT SELECT ON webhook_delivery_attempts TO app_user;
GRANT SELECT, INSERT ON webhook_delivery_attempts TO app_worker;
-- No UPDATE/DELETE for either role — an attempt record is an
-- immutable historical fact, same posture as audit_logs.

-- KNOWN GAP, not built here: no automatic retry-with-backoff for a
-- failed delivery. WebhookOutboxEventSender records the failed
-- attempt and moves on rather than retrying it (see that class's doc
-- comment for why it deliberately does NOT throw back into
-- OutboxDispatcherService's retry loop) — a tenant whose endpoint was
-- briefly down has no built-in way to get that event redelivered
-- short of it happening to fire again for an unrelated reason. A real
-- retry queue (with backoff, a max-attempts cutoff, maybe a manual
-- "redeliver" button reading webhook_delivery_attempts) is future
-- work.
