-- =====================================================================
-- 056_notifications.sql
-- Phase 2: Notifications — push (mobile, pluggable FCM/APNS), in-app
-- (existing SignalR hub + a real inbox table), and DB-backed,
-- versioned email/push/in-app templates (pluggable per tenant).
--
-- DESIGN: notification delivery is decoupled from the business logic
-- that triggers it via a single new outbox event type,
-- "Notification.Send" (see OutboxNotificationPublisher.cs). Any
-- Application-layer service publishes that event with a template key
-- + recipient(s) + data bag; UnifiedNotificationDispatcher (a new
-- IOutboxEventSender, same shape as NotificationOutboxEventSender and
-- WebhookOutboxEventSender before it) picks it up, renders the
-- tenant's active template for each enabled channel, and delivers.
-- This keeps e.g. ShiftAssignmentService from needing to know
-- anything about push tokens, FCM, or template rendering.
-- =====================================================================

-- ---------------------------------------------------------------------
-- Push device tokens (mobile app registers one per install; a user can
-- have several — phone + tablet, or a reinstall leaving a stale one
-- behind, which is why deactivation-on-send-failure matters — see
-- UnifiedNotificationDispatcher).
-- ---------------------------------------------------------------------
CREATE TABLE push_device_tokens (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id         UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_account_id   UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    platform          TEXT NOT NULL CHECK (platform IN ('Ios', 'Android', 'Web')),
    provider          TEXT NOT NULL DEFAULT 'Fcm' CHECK (provider IN ('Fcm', 'Apns')),
    token             TEXT NOT NULL,
    device_label      TEXT,               -- optional, e.g. "Sarah's iPhone"
    is_active         BOOLEAN NOT NULL DEFAULT TRUE,
    created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    last_seen_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- A given raw token string is unique per tenant regardless of which
-- user re-registers it (reinstall onto a different account on the
-- same device should retire the old owner's row, not create a dupe
-- that both users' fan-out would hit) — enforced in
-- PushDeviceService.RegisterAsync via upsert-by-token, backed by this
-- index.
CREATE UNIQUE INDEX idx_push_device_tokens_tenant_token ON push_device_tokens (tenant_id, token);
CREATE INDEX idx_push_device_tokens_user_active ON push_device_tokens (tenant_id, user_account_id) WHERE is_active;

ALTER TABLE push_device_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE push_device_tokens FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON push_device_tokens FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON push_device_tokens FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON push_device_tokens FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON push_device_tokens FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON push_device_tokens TO app_user;
-- app_worker (UnifiedNotificationDispatcher, running with no
-- per-request tenant — see OutboxDispatcherService's doc comment)
-- needs to read every tenant's tokens to fan out a push, and to flip
-- is_active=false on a token FCM/APNS reports as unregistered/invalid
-- so the next send doesn't keep retrying a dead token.
GRANT SELECT, UPDATE ON push_device_tokens TO app_worker;

-- ---------------------------------------------------------------------
-- Notification templates — DB-backed, versioned, per (tenant,
-- template_key, channel, locale). Editing a template INSERTS a new
-- version rather than mutating the row in place (audit trail of what
-- copy was live when), and flips is_current on the new row while
-- clearing it on the prior one — see NotificationTemplateService.
-- A tenant with no template for a given key falls back to the
-- platform-seeded default rows below (tenant_id IS NULL = platform
-- default, same "pluggable with a sane default" shape as
-- tenant_integration_configs falling back to appsettings.json).
-- ---------------------------------------------------------------------
CREATE TABLE notification_templates (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id         UUID REFERENCES tenants(id) ON DELETE CASCADE,  -- NULL = platform default
    template_key      TEXT NOT NULL,       -- e.g. 'shift.assigned', 'order.ready', 'low_stock.alert'
    channel           TEXT NOT NULL CHECK (channel IN ('Email', 'Push', 'InApp')),
    locale            TEXT NOT NULL DEFAULT 'en',
    version           INT NOT NULL DEFAULT 1,
    is_current        BOOLEAN NOT NULL DEFAULT TRUE,
    subject_template  TEXT,                -- Email only; NULL for Push/InApp
    body_template      TEXT NOT NULL,       -- {{token}} placeholders — see NotificationTemplateRenderer
    category          TEXT NOT NULL DEFAULT 'General',  -- groups templates for user notification_preferences
    created_by_user_account_id UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at        TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Only one CURRENT version per (tenant-or-null, key, channel, locale).
-- Partial unique index (rather than a plain unique constraint) because
-- old, superseded versions of the same template deliberately share
-- the same key/channel/locale and would otherwise collide.
CREATE UNIQUE INDEX idx_notification_templates_current
    ON notification_templates (COALESCE(tenant_id, '00000000-0000-0000-0000-000000000000'), template_key, channel, locale)
    WHERE is_current;

CREATE INDEX idx_notification_templates_tenant_key ON notification_templates (tenant_id, template_key);

-- RLS: platform-default rows (tenant_id IS NULL) must be readable by
-- every tenant but not owned by any of them — current_tenant_id()
-- never equals NULL for a resolved request, so a plain tenant_id =
-- current_tenant_id() policy would hide the defaults. USING clause
-- explicitly allows tenant_id IS NULL for SELECT; mutation policies
-- stay tenant-scoped only (a tenant can never edit/delete a platform
-- default row, only add their own override with the same key).
ALTER TABLE notification_templates ENABLE ROW LEVEL SECURITY;
ALTER TABLE notification_templates FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON notification_templates
    FOR SELECT USING (tenant_id = current_tenant_id() OR tenant_id IS NULL);
CREATE POLICY tenant_isolation_insert ON notification_templates
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON notification_templates
    FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON notification_templates
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON notification_templates TO app_user;
GRANT SELECT ON notification_templates TO app_worker;

-- ---------------------------------------------------------------------
-- Per-user notification preferences — opt out of a category on a
-- channel (e.g. "no push for Marketing, but keep Email"). Absence of
-- a row for (user, category, channel) means "enabled" (default-on) —
-- see NotificationPreferenceService/UnifiedNotificationDispatcher;
-- rows only need to exist to record an explicit opt-out or a
-- re-opt-in override.
-- ---------------------------------------------------------------------
CREATE TABLE notification_preferences (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id         UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_account_id   UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    category          TEXT NOT NULL,
    channel           TEXT NOT NULL CHECK (channel IN ('Email', 'Push', 'InApp')),
    is_enabled        BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at        TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX idx_notification_preferences_unique
    ON notification_preferences (tenant_id, user_account_id, category, channel);

ALTER TABLE notification_preferences ENABLE ROW LEVEL SECURITY;
ALTER TABLE notification_preferences FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON notification_preferences FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON notification_preferences FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON notification_preferences FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON notification_preferences FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON notification_preferences TO app_user;
GRANT SELECT ON notification_preferences TO app_worker;

-- ---------------------------------------------------------------------
-- In-app notification inbox. Written by UnifiedNotificationDispatcher
-- (app_worker) for outbox-driven notifications, and directly by
-- AppDbContext (app_user) for the one synchronous path — a manager
-- posting a manual announcement via InAppNotificationService — since
-- that doesn't need outbox durability/retry, just an immediate write.
-- Delivered live via the existing TenantEventsHub SignalR group when
-- the recipient is connected; always readable afterward via
-- NotificationsController regardless of connection state, which is
-- the actual point of a real inbox table over a fire-and-forget push.
-- ---------------------------------------------------------------------
CREATE TABLE in_app_notifications (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id         UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_account_id   UUID NOT NULL REFERENCES user_accounts(id) ON DELETE CASCADE,
    category          TEXT NOT NULL DEFAULT 'General',
    title             TEXT NOT NULL,
    body              TEXT NOT NULL,
    data_json         JSONB NOT NULL DEFAULT '{}',   -- deep-link data, e.g. {"orderId": "..."}
    is_read           BOOLEAN NOT NULL DEFAULT FALSE,
    read_at           TIMESTAMPTZ,
    created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_in_app_notifications_user_unread
    ON in_app_notifications (tenant_id, user_account_id, created_at DESC) WHERE NOT is_read;
CREATE INDEX idx_in_app_notifications_user_all
    ON in_app_notifications (tenant_id, user_account_id, created_at DESC);

ALTER TABLE in_app_notifications ENABLE ROW LEVEL SECURITY;
ALTER TABLE in_app_notifications FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON in_app_notifications FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON in_app_notifications FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON in_app_notifications FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON in_app_notifications FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON in_app_notifications TO app_user;
GRANT SELECT, INSERT ON in_app_notifications TO app_worker;

-- ---------------------------------------------------------------------
-- Push delivery attempts — observability for push, same shape/reason
-- as webhook_delivery_attempts (045): otherwise a failed push is
-- invisible. Immutable historical record — no UPDATE/DELETE grants.
-- ---------------------------------------------------------------------
CREATE TABLE push_delivery_attempts (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id             UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    push_device_token_id  UUID NOT NULL REFERENCES push_device_tokens(id) ON DELETE CASCADE,
    outbox_event_id       UUID REFERENCES outbox_events(id) ON DELETE SET NULL,
    success               BOOLEAN NOT NULL,
    error                 TEXT,
    attempted_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_push_delivery_attempts_token ON push_delivery_attempts (push_device_token_id, attempted_at DESC);

ALTER TABLE push_delivery_attempts ENABLE ROW LEVEL SECURITY;
ALTER TABLE push_delivery_attempts FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON push_delivery_attempts FOR SELECT USING (tenant_id = current_tenant_id());

GRANT SELECT ON push_delivery_attempts TO app_user;
GRANT SELECT, INSERT ON push_delivery_attempts TO app_worker;

-- UnifiedNotificationDispatcher (app_worker) needs read access to the
-- existing tenant_integration_configs table to resolve each tenant's
-- Email/Push provider config — same narrow-widening precedent as
-- migration 045's `GRANT SELECT ON webhook_subscriptions TO app_worker`.
-- tenant_integration_configs has no RLS (see 052's doc comment), so
-- this grant is the only gate on app_worker's access to it; kept to
-- SELECT only, same as every other app_worker grant in this file.
GRANT SELECT ON tenant_integration_configs TO app_worker;

-- UnifiedNotificationDispatcher also needs a recipient's email address
-- (Email channel) — narrow, SELECT-only, same posture as every other
-- app_worker grant above. app_worker still cannot INSERT/UPDATE/DELETE
-- user_accounts, and RLS on it (unaffected by this GRANT — app_worker
-- is BYPASSRLS at the role level per migration 014) was never the
-- thing gating cross-tenant reads for this role to begin with.
GRANT SELECT ON user_accounts TO app_worker;

-- =====================================================================
-- Platform-default template seed data (tenant_id NULL). Every event
-- type OutboxNotificationPublisher's call sites use (see
-- ShiftAssignmentService, OrderService, InventoryService in this
-- phase) has a default here so a tenant that never touches
-- NotificationTemplatesController still gets working notifications —
-- same "pluggable with a working default" posture as everything else
-- in this codebase.
-- =====================================================================
INSERT INTO notification_templates (tenant_id, template_key, channel, locale, subject_template, body_template, category) VALUES
(NULL, 'shift.assigned',      'Push',  'en', NULL, 'You''re scheduled for {{shiftDate}} ({{shiftStart}}–{{shiftEnd}}) at {{venueName}}.', 'Scheduling'),
(NULL, 'shift.assigned',      'InApp', 'en', NULL, 'New shift: {{shiftDate}}, {{shiftStart}}–{{shiftEnd}} at {{venueName}}.', 'Scheduling'),
(NULL, 'shift.assigned',      'Email', 'en', 'You have a new shift', 'Hi {{staffFirstName}},

You''ve been scheduled to work at {{venueName}} on {{shiftDate}} from {{shiftStart}} to {{shiftEnd}}.

If you have a conflict, please request a swap through the app as soon as possible.', 'Scheduling'),

(NULL, 'shift.swap_requested','Push',  'en', NULL, '{{initiatorName}} wants to swap their {{shiftDate}} shift with you.', 'Scheduling'),
(NULL, 'shift.swap_requested','InApp', 'en', NULL, '{{initiatorName}} requested a shift swap for {{shiftDate}}.', 'Scheduling'),

(NULL, 'shift.swap_approved', 'Push',  'en', NULL, 'Your shift swap for {{shiftDate}} was approved.', 'Scheduling'),
(NULL, 'shift.swap_approved', 'InApp', 'en', NULL, 'Your shift swap for {{shiftDate}} was approved by {{managerName}}.', 'Scheduling'),

(NULL, 'order.ready',         'Push',  'en', NULL, 'Order #{{orderNumber}} is ready!', 'Orders'),
(NULL, 'order.ready',         'InApp', 'en', NULL, 'Order #{{orderNumber}} is ready for pickup/delivery.', 'Orders'),

(NULL, 'inventory.low_stock', 'Push',  'en', NULL, 'Low stock: {{itemName}} ({{quantityRemaining}} {{unit}} left).', 'Inventory'),
(NULL, 'inventory.low_stock', 'InApp', 'en', NULL, '{{itemName}} is running low — {{quantityRemaining}} {{unit}} remaining, reorder threshold is {{reorderThreshold}} {{unit}}.', 'Inventory'),
(NULL, 'inventory.low_stock', 'Email', 'en', 'Low stock alert: {{itemName}}', 'Hi {{staffFirstName}},

{{itemName}} at {{venueName}} is down to {{quantityRemaining}} {{unit}}, at or below the reorder threshold of {{reorderThreshold}} {{unit}}.

Consider raising a purchase order.', 'Inventory'),

(NULL, 'timeoff.decided',     'Push',  'en', NULL, 'Your time-off request for {{requestDate}} was {{decision}}.', 'Scheduling'),
(NULL, 'timeoff.decided',     'InApp', 'en', NULL, 'Your time-off request for {{requestDate}} was {{decision}} by {{managerName}}.', 'Scheduling'),

(NULL, 'announcement.general','Push',  'en', NULL, '{{announcementBody}}', 'General'),
(NULL, 'announcement.general','InApp', 'en', NULL, '{{announcementBody}}', 'General');
