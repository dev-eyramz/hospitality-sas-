# Phase 3 — Tenant-Scoped Storefront: Implementation Status

Tenant-scoped storefront customer registration/login (Individual /
Team), per the locked scope: reachable only at a tenant's own
subdomain, no directory/discovery, KYC/KYB gated by tenant-admin
approval before any credential exists. Global marketplace storefront
(the opt-in aggregated surface) is explicitly NOT built here — see the
door-left-open notes below for what would need to change to add it
later.

## Design recap

**Three-way identity split**, extending the pattern this codebase
already uses for staff (`UserAccount` = login identity, `StaffMember` =
HR profile — 022):
- `UserAccount` — tenant staff/admin login (existing, unchanged)
- `Customer` — staff-facing CRM profile, no login (existing, unchanged)
- `CustomerAccount` — storefront customer login identity (**new**,
  this phase). Links to `Customer` (nullable, populated on approval)
  and, for Team, to `ContractEntity`/`EntityMember` (also populated on
  approval).

**Entity-type fork**: `Individual` (self alone, no `ContractEntity`) vs
`Team` (`Institution` or `Group`/family-friends — on approval,
provisions a `ContractEntity` + admin `EntityMember`, reusing 055's
entire meal-booking/credit-ledger/`EntityAccessLink` machinery rather
than building parallel team-billing logic).

**Approval gate, not self-set password**: registration lands in
`PendingApproval` with `password_hash = NULL`. There is no signup
password field at all — approval is what generates a temporary
credential and emails/texts it, with `must_change_password` forcing
rotation on first login. This was a direct read of "on registration
provide KYC/KYB... after the tenant admin approves, send email/sms
notification with login credentials... prompt users to change
password after first successful login" — the whole point is the
tenant admin is the one deciding an identity is real before it can
authenticate at all.

**Two separate auth/token stacks, one JWT issuer**: `CustomerAccount`
gets its own refresh-token table (`customer_refresh_tokens`) and its
own service (`CustomerAccountService`), entirely separate from
`AuthService`/`RefreshToken` (staff). But both mint JWTs from the same
signing key/issuer/audience — a customer token just carries
`Role=Customer`, a value no staff `[Authorize(Roles=...)]` attribute
ever lists, so the two naturally can't cross into each other's
endpoints. Chose this over a second auth scheme because there's still
only one API validating its own tokens (same reasoning `AuthService`
already gives for HMAC over RSA) — a second scheme would be
duplicated plumbing for no isolation benefit beyond what disjoint role
vocabularies already give for free.

**Subdomain-scoping is structural, not a checked field**:
`/api/v1/storefront/*` is deliberately left OFF
`TenantResolutionMiddleware`'s exempt-path list (unlike
`/api/v1/auth`, which staff hit from admin URLs with no tenant
subdomain and so resolves tenant from the request body instead). A
storefront customer physically cannot register or log in without
being on their tenant's subdomain, because that's the only way
`ITenantContext.TenantId` gets populated for that request — there's no
tenant parameter anywhere in `CustomerAccountService` to get wrong.

## What's in this snapshot

### DB
- `058_storefront_customer_accounts.sql` — `customer_accounts`
  (entity-type/team-kind CHECK constraints + trigger-enforced shape,
  KYC/KYB as `jsonb`, approval workflow columns, redacted audit
  trigger), `customer_account_documents` (KYC/KYB file links via
  existing `file_uploads`), `customer_refresh_tokens` (separate token
  space from staff `refresh_tokens`)

### Domain / Infrastructure
- `Entities/StorefrontEntities.cs` — `CustomerAccount`,
  `CustomerAccountDocument`, `CustomerRefreshToken`,
  `CustomerEntityType`, `CustomerTeamKind`, `CustomerAccountStatus`
- `AppDbContext` — `DbSet`s + full mapping for all three new entities

### Application
- `Application/Storefront/CustomerAccountService.cs` —
  `RegisterIndividualAsync`/`RegisterTeamAsync` (re-application after
  rejection UPDATEs the same row rather than inserting a duplicate),
  `AttachDocumentAsync`, `ApproveAsync` (provisions
  `ContractEntity`+`EntityMember` for Team, generates + sends
  credentials, reuses `AuthService`'s explicit-transaction workaround
  for the RLS-under-multi-statement-`SaveChanges` issue), `RejectAsync`,
  `LoginAsync`/`RefreshAsync` (rotate-on-use, revoke-chain-on-reuse,
  same shape as staff refresh), `ChangePasswordAsync`

### Api
- `Controllers/StorefrontController.cs` — `StorefrontAuthController`
  (`/api/v1/storefront/auth/*`: register/individual, register/team,
  register/{id}/documents, login, refresh, change-password, me — all
  `[AllowAnonymous]` except change-password/me) and
  `StorefrontRegistrationsController`
  (`/api/v1/storefront/registrations`, `[Authorize(Roles =
  "Owner,Manager")]`: list/filter by status, view KYC/KYB documents,
  approve, reject)
- `Program.cs` — `CustomerAccountService` registered

### Frontend — separate `storefront/` app, deployed at `/shop/`
Deliberately a second Vite app, not new routes bolted onto `ui/`:
`ui/` is the tenant staff/admin management system (different users and
auth); `storefront/` is the customer-facing app served at
`{subdomain}.hospitality-sas.com/shop/`. The Docker image builds both
frontends, copies the customer bundle under `wwwroot/shop`, and routes
`/shop/*` browser navigations to that app's entrypoint while retaining
the staff UI at `/`. Tenant owners can open the customer experience
from Storefront Settings. Mirrors `ui/`'s conventions
(Tailwind config/tokens, TS config) while keeping its own customer
auth client and independent Vite build.
- `package.json`, `vite.config.ts` (port 5174, own `/api` proxy),
  `tailwind.config.js`/`postcss.config.js`/`tsconfig.json` (copied
  from `ui/` as-is)
- `src/lib/tenant.ts` — display-only subdomain resolution (the backend
  is what actually enforces scoping; this is just so the UI knows what
  to call itself)
- `src/lib/api.ts` — same shape as `ui/src/lib/api.ts`, but pointed at
  `/api/v1/storefront` and using `customer_auth_token`/
  `customer_refresh_token` localStorage keys (deliberately distinct
  from `ui/`'s `auth_token`/`refresh_token` — different principal,
  different keys, in case both apps ever run in the same browser
  profile)
- `src/hooks/useCustomerAuth.tsx` — session context (login/logout/`me`)
- `src/pages/auth/RegisterPage.tsx` — the Individual/Team fork, then
  Institution/Group fork beneath Team, KYC fields (Individual) or KYB
  fields (Team/Institution) or plain contact fields (Team/Group),
  terms + privacy checkboxes, lands on a "pending review" screen (no
  password field — see approval-gate design note above)
- `src/pages/auth/LoginPage.tsx` — login, with a forced
  `ForcedPasswordChange` screen when the API reports
  `mustChangePassword`
- `src/pages/BrowsePage.tsx` — public menu, customer cart, checkout,
  order placement, settings-aware ordering state, and recurring-order
  template creation
- `src/App.tsx`/`main.tsx`/`index.css` — routing (`/`, `/register`,
  `/login`) and entrypoint

## Production-readiness review — fixes applied (this round)

A production-readiness pass over the storefront code turned up 5
issues, in priority order. All 5 are now fixed:

1. **CRITICAL — `X-Tenant-ID` header bypassed URL-scoping.**
   `TenantResolutionMiddleware` resolved the tenant from an
   `X-Tenant-ID` header (meant for internal service-to-service calls)
   *before* falling back to the subdomain — and nothing restricted
   that header to trusted internal callers. Any external client could
   hit `/api/v1/storefront/*` with an arbitrary tenant GUID in that
   header and register/log in against a tenant it was never on the
   subdomain of, defeating the core "customers can only register or
   log in if they have the tenant's storefront URL" rule. **Fix:**
   `/api/v1/storefront/*` now always re-resolves from the Host header
   only (`ResolveLookupKeyFromHostOnly`), ignoring `X-Tenant-ID`
   entirely, regardless of what the header claims.
2. **CRITICAL — CORS used a static origin allowlist.** Every tenant
   gets its own subdomain; a fixed `WithOrigins(list)` can't enumerate
   them and would CORS-block every tenant storefront except whichever
   happened to be hardcoded. **Fix:** `Program.cs` now uses
   `SetIsOriginAllowed` with a configured wildcard-domain suffix match
   (`Cors:AllowedWildcardDomains`) alongside the existing fixed list
   (which still covers the staff `ui/` app's own origin).
3. **HIGH — IDOR on KYC/KYB document attachment.**
   `AttachDocumentAsync` linked any `fileUploadId` to a pending
   registration with no check that the file belonged to the same
   tenant. **Fix:** the service now loads the `FileUpload` and rejects
   the attach when `fileUpload.TenantId != TenantId`, backed by a new
   same-tenant DB trigger on `customer_account_documents` (matching
   the pattern already used for every other cross-reference in this
   schema) as defense-in-depth.
4. **HIGH — TOCTOU race on registration approval.** `ApproveAsync`
   read `Status`, checked it was `PendingApproval`, then did
   provisioning work before saving — two concurrent approvals on the
   same registration could both pass the check and each provision a
   separate `ContractEntity` for the same Team application. **Fix:**
   the transaction now opens at the top of `ApproveAsync`/`RejectAsync`
   and the first read takes a row lock (`SELECT ... FOR UPDATE`, via
   raw SQL so the tenant GUC still gets prepended correctly); a second
   concurrent caller blocks until the first commits, then sees the
   already-updated status and exits cleanly instead of double-
   provisioning. This is a new pattern in this codebase (no prior
   `FOR UPDATE` usage elsewhere) — flagged so a reviewer knows to
   verify it against a real Npgsql/EF Core run, not just by inspection.
5. **MEDIUM — no input validation on public DTOs.** The storefront
   controllers are the first genuinely anonymous, internet-facing
   surface in this app (staff endpoints assume a trusted org user).
   **Fix:** added `[Required]`/`[EmailAddress]`/`[StringLength]`
   DataAnnotations to every storefront DTO; `[ApiController]`'s
   automatic model validation now rejects malformed payloads with a
   400 before any handler code runs.

## Historical review notes (before Stage 5–7 integration)

- **No `dotnet restore`/build was run.** This container's network
  allowlist doesn't include nuget.org (only npm/pip/crates/github
  registries are reachable), so the C# additions in this and the prior
  round are unverified by a real compile — reviewed by hand against
  the existing codebase's exact field names/signatures, but treat them
  as needing a first `dotnet build` pass before deploying, same as any
  hand-written diff.
- **`storefront/` npm install was not run** for the same reason
  (registry.npmjs.org IS reachable, but doing a full install/build
  here wasn't attempted this round to conserve time/tool budget —
  next session should run `npm install && npm run build` in
  `storefront/` as a first sanity check).
- **The new `FOR UPDATE` row-locking pattern in `ApproveAsync`/
  `RejectAsync` (fix #4 above) is unverified by a real run** — same
  "no nuget.org in this sandbox" constraint. It's a standard Postgres/
  Npgsql pattern, composed the same way the rest of this file already
  does raw SQL through the same `DbContext` connection so the tenant
  GUC interceptor still applies, but it's new to this codebase and
  should be the first thing exercised under `TenantIsolationConcurrencyTests`-style
  concurrent-request testing before this ships.
- **Order placement / recurring templates (this round's additions)
  are also unverified by a real build**, same constraint. Two spots
  worth a reviewer's extra attention specifically: (1)
  `CustomerRecurringOrderTemplate.LineItems`'s jsonb `HasConversion`
  in `AppDbContext` has no `ValueComparer` registered — consistent
  with how `CustomerAccount.KycKybData` is already handled elsewhere
  in this file (no precedent for one either), but means EF's change
  tracking only sees a new list if the whole property is reassigned
  (which is what `CustomerOrderService` already does — it builds a
  fresh `List<>` rather than mutating one in place — so this is a
  theoretical sharp edge, not a known bug, but flagging it since it's
  an easy thing for a future edit to get wrong silently); (2)
  `OrderService.PlaceOrderRequest` gained a new optional
  `CustomerAccountId` parameter at the end of its positional-record
  parameter list. Checked (not just assumed): the only other call
  site constructing this exact type, `OrdersController.Place`, passes
  its positional args only up through `DeliveryAddress` and relies on
  defaults for the rest, so the new trailing optional parameter didn't
  shift anything. (`MealOrderService.BulkPlaceOrdersAsync` also calls
  something named `new PlaceOrderRequest(...)`, but that's an unrelated
  same-named record local to the `MealBooking` namespace — not this
  type — so it's unaffected by construction, not by luck.)
- The open-item list below predates the Stage 5–7 integration. See the
  current validation and remaining limitations below.

## Current validation

- The API builds locally with .NET 10; the staff UI and customer
  storefront both pass their production TypeScript/Vite builds.
- Migrations 001–071 were applied to disposable local PostgreSQL 16.
  Storefront migrations 067–071 were rolled back in reverse order and
  reapplied successfully.
- Backend tests and focused EF model-mapping tests run through the
  test project, which now explicitly enables test execution.

## Open items (partially addressed this round — see checked items)


- **Anonymous menu/venue browse endpoint.** ~~Open item~~ — **done**:
  `StorefrontBrowseController` (`GET /api/v1/storefront/tenant`,
  `/venues`, `/menu?venueId=`), all `[AllowAnonymous]`, tenant-scoped
  via `ITenantContext` (RLS does the rest — no explicit `tenant_id`
  filter needed, same posture as every other RLS-backed query in this
  codebase). Projects only storefront-safe fields (no cost/margin/
  recipe/ingredient data) and filters `IsAvailable` so nothing 86'd
  shows up. `BrowsePage.tsx` now calls all three and renders a
  responsive (`grid-cols-1 sm:grid-cols-2 lg:grid-cols-3`),
  category-grouped menu with a venue switcher when a tenant has more
  than one venue.

- **Placing an order as a `CustomerAccount`.** ~~Open item~~ — **done**
  (`059_storefront_orders_and_recurring.sql`):
  `Order.CustomerAccountId` (nullable, alongside the existing
  `CustomerId`) for the Individual path, exactly as this note guessed
  — backed by a same-tenant trigger (`trg_orders_customer_account_tenant_check`)
  matching every other cross-reference in this schema. `OrderService.
  PlaceOrderRequest` grew an optional `CustomerAccountId` parameter
  (defaults to null for every existing staff/POS call site, so nothing
  else changes behavior). New
  `Application/Storefront/CustomerOrderService.cs` is a thin wrapper:
  it verifies the calling `CustomerAccount` is `Approved`/active/
  `Individual` (Team accounts are rejected here — they stay on
  `MealOrderService`/`ContractEntity`), then calls the SAME
  `OrderService.PlaceOrderAsync` a dine-in order uses, so a storefront
  order gets identical inventory-decrement/tax/kitchen-ticket handling,
  not a parallel pipeline. Exposed via new
  `StorefrontOrdersController` (`POST /api/v1/storefront/orders`,
  `GET /api/v1/storefront/orders` for order history), `[Authorize(Roles
  = "Customer")]`. `storefront/` frontend: `BrowsePage.tsx` now has a
  real cart (quantity steppers, a sticky checkout bar) and a new
  `OrdersPage.tsx` (`/orders`, auth-gated client-side by
  `RequireCustomerAuth` — server-side enforcement is the actual
  guarantee) showing order history.
- **Recurring bookings.** ~~Open item~~ — **done**, for the Individual
  path (`059_storefront_orders_and_recurring.sql`,
  `customer_recurring_order_templates`): a saved, re-triggerable order
  shape (venue + line items + delivery info + a comma-separated
  `active_days` string, same representation `MealPlanSchedule.
  ActiveDays` already uses for Team, for consistency across the two
  "recurring" concepts in this schema). **Not an autonomous
  scheduler yet.** (CORRECTION: an earlier version of this note said the
  codebase has no background-job infrastructure. It does:
  `OutboxDispatcherService` and `PaymentStatusPoller` are
  `BackgroundService`s.) Unattended firing is deferred, not impossible;
  it needs two decisions first — (1) a reliable cross-tenant way to find
  due templates under FORCE RLS (the outbox uses a separate
  `app_worker` BYPASSRLS role limited to `outbox_events`; widening that,
  or a narrow SECURITY DEFINER lookup, is a security-boundary choice for
  the platform owner, and `PaymentStatusPoller`'s own tenant-less query
  should be checked for the same RLS issue), and (2) what pays for an
  order nobody is present to confirm. `CustomerOrderService.PlaceFromTemplateAsync` is
  an explicit, caller-triggered re-run of a template into a real order
  — a customer tapping "order this again" today; the hook a scheduler
  would call is the exact same method. `active_days` is carried as information for
  whichever trigger eventually calls this; it is NOT enforced inside
  `PlaceFromTemplateAsync` itself, since silently no-op'ing an
  explicit customer tap on an "inactive" day would surprise them.
  Team recurring bookings continue to use the existing
  `MealPlanSchedule` (055) — untouched by this change. Exposed via
  `POST /api/v1/storefront/orders/templates` (create),
  `GET .../templates` (list), `POST .../templates/{id}/place`
  (re-trigger), `DELETE .../templates/{id}` (deactivate). `storefront/`
  frontend: a "save this as a recurring order" checkbox at checkout in
  `BrowsePage.tsx`, and an "Order again" / "Remove" list in
  `OrdersPage.tsx`.
- [x] **Team member self-registration (done).** An approved Team admin
  (`customer_accounts.team_role = 'Admin'`) creates invite links
  (`team_member_invites`, 060); people with the link register into the
  same `ContractEntity` with no separate KYB. Design decisions:
  - **New table, not `entity_access_links`.** Those links gate anonymous
    meal ORDERING (target_shift, allowed_meal_types, a use counter with
    order semantics). Reusing them would conflate two meanings of
    `current_uses` and force edits to a root-project table/service that
    another agent owns. Keeping it separate also keeps this module a
    pure add-on (see `STOREFRONT_MERGE_GUIDE.md`).
  - Only the SHA-256 of the token is stored; the raw link is shown once.
  - Redeem is atomic: a single guarded `UPDATE ... WHERE` claims a use
    (active, unexpired, under max_uses, email match), then the
    `EntityMember` + already-Approved `CustomerAccount` are inserted in
    the same transaction, so any failure rolls the use back too.
  - Redeem fails closed if the issuing admin or the ContractEntity is
    no longer active; all invalid cases return one generic message.
  - Optional email-locked invites; max 30 days expiry, max 500 uses.
  - Frontend: `/team` (admin: create/revoke invites, list members) and
    `/join?token=` (anonymous registration).
  - Not built: removing/suspending a member from the storefront,
    per-member allowances (staff set those via `EntityMembersController`),
    and Team ordering UI (Team orders still go through the meal-booking
    path, not `POST /storefront/orders`).
- **Global marketplace storefront** (explicitly out of scope, per
  product decision) — nothing here hard-codes an assumption that would
  block it later: `CustomerAccount` is tenant-scoped by FK the same
  way everything else in this schema is, so a future
  `Tenant.IsListedInMarketplace` aggregation layer sits on top without
  needing `customer_accounts` to change shape.


## Round 6 additions (password reset → branding)
- **Account recovery (061).** Forgot/reset password and email
  verification for customers; single-use hashed tokens, same response
  for known/unknown emails, reset revokes all refresh tokens. Invite-
  joined members must verify their email before login; admin-approved
  accounts count as verified once they change the emailed temp password.
- **KYC/KYB documents (062).** Private, DB-stored (not under the public
  `wwwroot/uploads` path), magic-byte sniffed (JPEG/PNG/WebP/PDF), 5 MB,
  6 per registration, only while PendingApproval; staff-only download
  with nosniff/no-store/attachment. The register form now uploads them.
  Retention/deletion policy for these files is not implemented.
- **Staff screens.** `Storefront Signups` (review KYC/KYB data and
  documents, approve/reject) and `Storefront Settings` (branding etc).
- **Team ordering/admin.** Members order meals from published schedules
  (member forced to the caller, cut-off enforced, ownership checked on
  cancel); admins see credit/members/upcoming orders/ledger/invoices and
  can suspend/reactivate members. Staff already see members in the
  existing meal-booking screens, since joined members are `EntityMember`s.
- **Order tracking.** `/orders` shows a status tracker and refreshes every
  10 s while an order is in progress. SMS on status changes already
  exists in the root project (needs a phone on the account); email is not
  implemented (would need `CustomerAccountId` added to the
  `Order.StatusChanged` outbox payload and a storefront sender).
- **Branding (063).** Tagline, about, logo (https only), brand colour
  (whole palette derived from one hex), contact, hours, minimum order and
  a pause-ordering switch (enforced server-side). Delivery fees/zones are
  NOT built: a fee needs a change to the root order totals.
- **Found and fixed:** no global string-enum JSON setting exists, which
  would have made registration (`teamKind`) and checkout
  (`fulfillmentType`) fail with names; storefront DTOs now opt in.

## Still open
- Autonomous recurring orders; templates are manually retriggered.
- Delivery fees/zones and delivery checkout (the storefront checkout
  currently offers pickup).
- Payment capture at storefront checkout and customer order-status
  email notifications.
- Team ordering supports schedule prices for Prepaid entities only;
  Postpaid and PayAsYouEat settlement flows still need integration.
- Registration-file retention/deletion policy.
