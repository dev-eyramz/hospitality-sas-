# Storefront module — merge guide for the root project

Built as an add-on to the root hospitality-sas tree. Almost everything is
NEW files; only 6 root files are touched. Paths are relative to repo root.

## 1. Drop-in files (no conflicts expected)
- `storefront/`                                   (new Vite app — separate from `ui/`)
- `db/migrations/058_storefront_customer_accounts.sql`
- `db/migrations/059_storefront_orders_and_recurring.sql`
- `db/migrations/060_storefront_team_invites.sql`
- `db/migrations/061_storefront_account_recovery.sql`  (password reset + email verification)
- `db/migrations/062_storefront_registration_files.sql` (private KYC/KYB documents)
- `db/migrations/063_storefront_settings.sql` (branding, hours, min order, pause ordering)
- `src/HospitalitySaaS.Domain/Entities/StorefrontEntities.cs`
- `src/HospitalitySaaS.Infrastructure/Persistence/StorefrontModelConfiguration.cs`
- `src/HospitalitySaaS.Application/Storefront/` (CustomerAccountService, CustomerOrderService, TeamInviteService, CustomerRecoveryService, RegistrationFileService, TeamOrderService, StorefrontSettingsService)
- `src/HospitalitySaaS.Api/Controllers/StorefrontController.cs`, `StorefrontTeamController.cs`
- `ui/src/pages/storefront/StorefrontRegistrationsPage.tsx` and `StorefrontSettingsPage.tsx` (staff screens)
- `PHASE3_STOREFRONT_NOTES.md`

**Migration numbers:** if the root project has already used 058+, renumber
these three files keeping their relative order (058 -> 059 -> 060 depend on
each other: 059 needs `customer_accounts`, 060 alters it). Contents don't
reference their own numbers.

## 2. Root files touched (apply by hand or `git apply storefront-shared-files.patch`)
| File | Change | Size |
|---|---|---|
| `AppDbContext.cs` | 5 `DbSet` lines (CustomerAccounts, CustomerAccountDocuments, CustomerRefreshTokens, CustomerRecurringOrderTemplates, TeamMemberInvites) + one line in `OnModelCreating`: `modelBuilder.ApplyStorefrontModel();` | tiny |
| `Program.cs` | 7 `AddScoped` lines (the storefront services); CORS: dynamic wildcard-subdomain origin check driven by `Cors:AllowedWildcardDomains` replaces the static `WithOrigins` list | small |
| `appsettings.json` | `Cors` section | 4 lines |
| `TenantResolutionMiddleware.cs` | **Security-relevant.** Paths under `/api/v1/storefront` resolve the tenant from the Host header ONLY (X-Tenant-ID ignored). Without this, a customer could read another tenant's storefront by sending a header. | ~20 lines |
| `OrderService.cs` | `PlaceOrderRequest` gets a trailing optional `Guid? CustomerAccountId = null`; set on the new `Order` | 2 lines |
| `OrderingEntities.cs` | `Order.CustomerAccountId` property | 1 line |

The `OrderService` change is additive (trailing optional param) — existing
call sites compile unchanged; storefront orders reuse the exact same
inventory/tax/kitchen-ticket pipeline.

Staff UI (`ui/`): small additions — two routes in `ui/src/App.tsx`
(`storefront-registrations`, `storefront-settings`) and two sidebar entries in
`ui/src/components/layout/Sidebar.tsx` (Owner/Manager only).

**Migration numbers:** 058-063 depend on each other in order.

## 3. Behaviour other agents should know about
- **No global string-enum JSON setting exists** in the API (no
  `JsonStringEnumConverter`), so root controllers that return raw enums emit
  numbers. Storefront code opts in per type/property so its JSON uses names.
  If the root project later adds a global converter, those attributes are
  harmless duplicates.
- **KYC/KYB documents are NOT stored via `FileUploadService`/`LocalFileStorage`**:
  that endpoint requires login and writes under `wwwroot/uploads`, which is
  served publicly by `UseStaticFiles`. Separately worth the other agent's
  attention: `FileUploadService` trusts the client's Content-Type and keeps the
  client's file extension, so an `.html` file declared as `image/png` is stored
  as `.html` and served as HTML from your origin (stored XSS). Sniff magic bytes
  and force the extension, as `RegistrationFileService` does.
- Customer JWTs carry `Role=Customer`; no staff endpoint lists that role, so they 403 there.
- Storefront endpoints require `[Authorize(Roles="Customer")]` or are `[AllowAnonymous]` (browse, register, login, team join).
- Team invites are in their own table (`team_member_invites`), NOT `entity_access_links`: those links gate anonymous meal ordering and carry order-specific fields + a use counter with different meaning.
- Existing `entity_access_links` has no RLS policy in 055 (pre-existing; worth a follow-up in the root project, not changed here).
- "Recurring" orders are saved templates the customer re-triggers. (An earlier draft of this guide wrongly said no background-job infrastructure exists; `OutboxDispatcherService` and `PaymentStatusPoller` are BackgroundServices.) An unattended scheduler is deferred, see PHASE3_STOREFRONT_NOTES.md.
- `PaymentStatusPoller` reads `Payment` rows through `AppDbContext` with no tenant context. With FORCE RLS on, that may return zero rows (so pending payments would never be expired). Unverified — worth a look by the owner of that code.

## 4. NOT verified in this environment
No `dotnet build` (nuget unreachable) and no `npm run build` was run. After
merging, run both and the migrations against a scratch DB first.

## 5. Root-project observations from this work (not changed by us)
- `MealOrderService.PlaceOrderAsync` hard-codes `unitPrice = 0` ("Could look up from schedule"), so team meal orders are currently free and never draw down prepaid credit. `CancelOrderAsync`/`UpdateStatusAsync` do no ownership checks (storefront wraps them with its own).
- Credit balance updates there are read-modify-write without a row lock; concurrent orders can lose an update.
- Customer SMS on order status exists (`NotificationOutboxEventSender`, keyed on `CustomerPhone`); there is no email path, and phone is optional at storefront registration.
