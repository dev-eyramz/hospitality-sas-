# Phase 2 — Notifications: COMPLETE

Push (mobile, pluggable FCM/APNs), in-app (inbox + live SignalR
delivery), and DB-backed versioned Email/Push/InApp templates
(pluggable per tenant, platform-default fallback).

## Design recap
Delivery is decoupled from the business logic that triggers it via
one outbox event type, `"Notification.Send"`. Any Application-layer
service calls `db.PublishNotification(tenantId, templateKey, category,
recipientIds, data)` (`OutboxNotificationPublisher.cs`) without
knowing anything about channels, tokens, or rendering.
`UnifiedNotificationDispatcher` (an `IOutboxEventSender`, same shape
as the three that preceded it) consumes that event, and for each
recipient × channel: checks `notification_preferences`, resolves the
template (tenant override → platform default), renders with
`NotificationTemplateRenderer`, and delivers.

## What's in this snapshot (everything — this phase is done)

### DB
- `056_notifications.sql` (from the prior snapshot, unchanged)

### Domain / Infrastructure (from the prior snapshot, unchanged)
- `NotificationEntities.cs`, `AppDbContext`/`OutboxDbContext` wiring
- `IPushSender` + `FcmPushSender`/`ApnsPushSender`/`LoggingPushSender`/`IPushSenderFactory`
- `NotificationTemplateRenderer`, `BackgroundEmailSenderResolver`

### New this round
- `OutboxNotificationPublisher.cs` — the publish-side helper
- `UnifiedNotificationDispatcher.cs` — the dispatcher (the piece that
  was missing before; everything else exists to feed this class)
- `Api/Realtime/UserNotificationRealtimeSender.cs` — 5th
  `IOutboxEventSender`; delivers in-app notifications live to the
  per-user SignalR group `TenantEventsHub` already sets up
- `Application/Notifications/`:
  `NotificationTemplateService.cs` (versioned CRUD, effective-template
  resolution, preview), `InAppNotificationService.cs` (inbox,
  mark-read/mark-all-read/delete, manual announcement broadcast),
  `PushDeviceService.cs` (register/deregister, upsert-by-token),
  `NotificationPreferenceService.cs` (full category×channel matrix,
  default-on semantics)
- `Api/Controllers/NotificationsController.cs`,
  `NotificationTemplatesController.cs`
- `Program.cs`: `Push:Fcm`/`Push:Apns` conditional registration
  (falls through to `LoggingPushSender` with zero config, same
  posture as Email/SMS), `IPushSenderFactory`,
  `IBackgroundEmailSenderResolver`, `UnifiedNotificationDispatcher`
  and `UserNotificationRealtimeSender` registered as
  `IOutboxEventSender`, all four Application services registered
- `appsettings.json`: `Push:Fcm` / `Push:Apns` sections (empty by
  default — same "runs with zero external config" posture as every
  other pluggable integration in this codebase)
- Frontend: `NotificationBell.tsx` (header dropdown, polling-based —
  see its doc comment for why polling rather than a new SignalR
  client dependency), `NotificationPreferencesPage.tsx`
  (`/settings/notifications`), `notificationsApi`/
  `notificationTemplatesApi` in `services.ts`, nav entry in
  `Sidebar.tsx`

## What's still NOT done (honest gaps)
- **No call sites yet.** `ShiftAssignmentService`, `OrderService`,
  `InventoryService` etc. don't call `PublishNotification` — the
  seeded templates in `056_notifications.sql` assume these call
  sites but none exist. Wiring each one is small (a few lines per
  service, same shape as `ShiftAssignmentService`'s existing
  `PublishOutboxEvent` call) but hasn't been done — I didn't want to
  touch unrelated services' business logic without being asked.
- **No admin template-editor UI.** The backend
  (`NotificationTemplatesController`) is complete; there's no React
  page for it yet — a manager can't edit template copy through the
  UI today, only via the API directly.
- **Not compiled.** This environment has no .NET SDK and no NuGet/npm
  registry access for install-and-build, so none of this — old
  snapshot or new — has been run through `dotnet build` or
  `npm run build`. Every file was hand-verified against the actual
  DbContext mappings, entity shapes, and existing sibling
  implementations already in this codebase, but that is not a
  substitute for a real build. Run `dotnet build` and `npm run
  build`/`tsc --noEmit` before deploying.
- **Migration not run against live Postgres** (same caveat as before
  — no network access to a database here).

## Next
Phase 3: Accounting export (QuickBooks/Xero) + Printer integration —
both "pluggable config" — as pluggable providers under
`tenant_integration_configs`, same shape as Email/SMS/Push.
