# Hospitality module workflows

This file consolidates the previous finance, hotel PMS, payroll, and tenant-scoped storefront notes. Their original implementation and validation notes are retained; dates and statements inside those sections describe the state recorded when each note was written.

## Contents

- [Finance Phase 2](#finance-phase-2)
- [Hotel PMS workflows](#hotel-pms-workflows)
- [Payroll Phase 3](#payroll-phase-3)
- [Phase 3 — Tenant-Scoped Storefront](#phase-3-storefront)

## Finance Phase 2

Finance Phase 2 adds AR/AP invoice posting and settlement, transaction-level
foreign-currency detail, and bank statement reconciliation.

### AR/AP invoices and settlements

Create invoices and settle them through:

- `POST /api/v1/finance/ar/invoices`
- `POST /api/v1/finance/ar/invoices/{id}/receipts`
- `POST /api/v1/finance/ap/invoices`
- `POST /api/v1/finance/ap/invoices/{id}/payments`

Invoice creation requires an approved exchange rate effective on the invoice
date. Accrual invoices post AR/AP and revenue/expense/tax lines immediately.
Cash-basis invoices recognize revenue/expense and tax proportionally as
settlements are received or paid. Each invoice records its accounting basis so
later settings changes do not change its accounting treatment.

An AP invoice may be linked to one fully received purchase order. The supplier,
venue, base currency, and subtotal must match the order, and the linked invoice
debits the configured inventory asset account. Partial PO receipts are not
supported.

A settlement supplies both the amount applied in invoice currency and the
amount received or paid in bank-account currency. The approved rates for the
transaction date must convert both amounts to the same base-currency amount.
Realized exchange gains or losses are posted against the configured FX
accounts. Fees and discounts are not implicitly included; record them
separately. Invoice and settlement requests require idempotency keys.

### Bank reconciliation

Create a bank account mapped to an active debit-balance asset account, then
create a statement and import its signed transactions:

- `POST /api/v1/finance/bank-accounts`
- `POST /api/v1/finance/bank-reconciliations`
- `POST /api/v1/finance/bank-reconciliations/{id}/transactions`
- `GET /api/v1/finance/bank-transactions/{id}/match-options`
- `POST /api/v1/finance/bank-transactions/{id}/match`
- `POST /api/v1/finance/bank-reconciliations/{id}/complete`

Statements for each bank account must be consecutive and reconciled in
chronological order. The first opening balance must equal the configured bank
account opening balance; later openings must equal the prior completed
statement's closing balance. Completion requires every imported statement
transaction and every posted GL movement for the mapped account during the
statement period to be matched, with opening balance plus net movement equal
to closing balance. Matched transactions and completed reconciliations are
immutable. New settlements, journal postings, and reversals that would change a
bank account's ledger balance inside a completed statement period are rejected.

### Transaction currency and limitations

Posted journal lines retain their base-currency debit/credit amounts and may
also retain a signed transaction-currency amount and currency code. This
preserves the source-currency detail without changing base-currency balancing.

Settlement does not silently convert legacy invoices that lack the new
carrying-value and rate data; those invoices need an explicit migration or
re-entry path. Fees/discounts and automatic bank-feed integrations are outside
this workflow. This phase does not complete the broader PMS or payroll work.

## Hotel PMS workflows

Migration 073 adds the first working hotel operations slice on top of the
existing room, guest, reservation, folio, and housekeeping tables.

Migration 076 adds the H1 property-setup slice:

- Room-type amenities and room features.
- Effective-dated rate plans and seasonal rates, including minimum-stay
  requirements. Availability quotes require complete nightly coverage, and
  reservations retain the selected rate plan and per-night price snapshot.
- Charge codes mapped to venue-compatible GL accounts and effective-dated
  tax/service-charge rule configuration.

Migration 077 adds guest-profile preferences, corporate accounts, and an
audited duplicate-merge workflow that transfers reservations to the surviving
guest profile.

Migration 078 adds tenant/property-scoped reservation groups and links
individual reservations to a group with idempotent group creation.

Migration 079 adds versioned, effective-dated rate-plan snapshots for
reservation deposits and cancellation/no-show policies. Reservation creation
calculates the required deposit and due date from the quoted stay; cancellation
and no-show transitions evaluate the saved policy in the venue time zone.
Migration 080 adds folio windows, transfer records, and Finance metadata for
folio charges and payments. Night-audit close and PMS report APIs use the
existing `night_audits` report snapshot fields. Migration 081 prevents updates
to a closed night-audit record at the database layer. Migration 082 adds deposit
application/refund ledgers, adjustment/void approvals, city-ledger settlement
records, and corporate-account links to Finance customers.

### Delivered

- Owner/Manager APIs and staff UI for room types, rooms, guest profiles,
  room availability, reservations, and housekeeping tasks.
- Venue configuration includes hotel check-in/check-out times and bounded
  early-arrival/late-departure allowances. Check-in is venue-timezone-aware and
  rejects arrivals before the configured window or before the stay date;
  check-out enforces the configured checkout deadline and allowance.
- Reservation requests snapshot the room type's nightly rate and tenant base
  currency. Availability uses half-open stay dates (`check-in <= date <
  check-out`) and only Reserved/CheckedIn reservations consume a room.
- Room locks serialize bookings and state transitions; PostgreSQL overlap and
  unique constraints provide a final concurrency guard. Reservation and guest
  creation use idempotency keys.
- Reserved stays can be modified with a fresh capacity, overlap, and rate
  coverage check. Active reservations can move between rooms of the same room
  type; in-house moves require a clean destination and automatically open a
  housekeeping task for the vacated room.
- Guest search excludes merged profiles by default. Guest preferences are
  tenant-scoped JSON objects and are omitted from guest audit snapshots;
  corporate links must remain within the tenant. Merging preserves target data,
  refuses conflicting corporate/preference values, and repoints reservations
  without deleting the source profile.
- Reservation groups have venue-scoped codes and may have an active guest
  organizer. Reservations can be attached to a group without changing their
  per-room overlap or rate-quote behavior.
- Rate plans can configure fixed or stay-percentage deposits due at booking,
  a number of days before arrival, or check-in. Reservations snapshot the
  selected policy, required amount, and due date.
- Check-in requires a vacant-clean room and an open folio. When a deposit is
  due, it must be collected first. Collection is idempotent and posts cash
  against a configured deposit-liability account; the liability is not treated
  as earned revenue.
- Cancellation/no-show rules support free-cancellation days and fixed,
  first-night, full-stay, or percentage fees. Assessed fees require the
  configured fee code, `HOTEL-AR`, and an open Finance period, then create a
  balanced posted journal and folio charge atomically.
- Folio workflows support multiple windows, mapped charges, direct payments,
  transfers, partial deposit applications and refunds, payment refunds, and
  independently approved adjustments/voids. Deposit applications release the
  liability against `HOTEL-AR`; deposit refunds debit the liability rather than
  revenue. All monetary movements post balanced journals and use idempotency
  keys.
- City-ledger settlement requires an active corporate account mapped to a
  tenant Finance customer. It creates an AR invoice through `FinanceService`
  and closes the folio without posting revenue a second time; revenue was
  already recognized by the original folio charges. AR receipts continue
  through the Finance settlement workflow.
- Check-out requires a zero folio balance and no outstanding deposit or
  unresolved approval; it closes the folio/windows, releases the room, and
  creates the room-turn housekeeping task in one transaction. A city-ledger
  invoice can settle a positive balance before check-out.
- Night audit blocks unresolved arrivals, posts the in-house nightly room,
  tax, and service-charge amounts from saved reservation rate snapshots,
  updates folio balances, posts one summarized balanced Finance journal, and
  closes the business date with an immutable report snapshot. Reclosing a
  closed date is rejected. The snapshot includes occupancy, ADR, RevPAR,
  revenue by department, and payment totals by method.
- PMS report APIs expose occupancy/ADR/RevPAR, arrivals and departures,
  in-house guests, revenue by charge code, cancellation/no-show events,
  housekeeping productivity, and a manager's flash report. Dedicated folio,
  night-audit, and report screens are available in the PMS UI.
- Tenant/property foreign references are checked in the database. Guest audit
  records omit direct personal details; the underlying guest data remains
  tenant-scoped by RLS.

### Remaining work

Front-desk/housekeeping-specific roles and late-checkout fee schedules remain.
Global payroll expansion and other non-PMS ERP gaps are tracked separately.

## Payroll Phase 3

### Current workflow

Payroll runs require an approved, effective-dated jurisdiction and an effective-dated staff tax profile for every included employee. Draft calculations snapshot:

- Gross, basic, and overtime pay.
- Tax jurisdiction and tax-rule JSON.
- Employee tax residency and worker category.
- Jurisdiction-defined standard deductions, assigned employee deductions, and employer contributions.
- Taxable gross, employee tax, deductions, contributions, and net pay.

Each run uses one payroll currency; employees in other currencies are processed in separate runs for the same period. Finalizing a run verifies that its source inputs and approved period-end exchange rate have not changed, rejects open or unapproved time entries, converts the accrual to Finance base currency, posts a balanced journal, and issues immutable stored payslips with downloadable PDFs. Marking a run paid requires a payment date, uses the approved rate effective on that date, clears the accrued base-currency liability, and posts any realized FX difference to the configured gain/loss account. PAYE filing batches are reports built from finalized or paid payslips. They are not submitted to a tax authority; after filing externally, an owner can record the submission reference.

Jurisdiction rules must be reviewed and approved by a tenant owner. Approved tax rules cannot be edited; create a new rules version for changes. Effective-dated profiles and deductions cannot overlap for the same employee/type. The calculation engine supports annualized progressive rates, non-resident rates, casual-worker rates, configured pre-tax deductions, and jurisdiction-defined overtime rates.

Payroll endpoints use tenant job-role authorization: users assigned Payroll/HR can perform payroll workflows, while actions explicitly restricted to owners remain owner-only.

### Ghana 2026 preset

The GRA's [PAYE guidance](https://gra.gov.gh/domestic-tax/tax-types/paye/) lists these 2026 resident annual chargeable-income bands:

| Annual chargeable income band | Rate |
| --- | ---: |
| First GHS 7,056 | 0% |
| Next GHS 960 | 5% |
| Next GHS 1,200 | 10% |
| Next GHS 34,800 | 17.5% |
| Next GHS 192,000 | 25% |
| Next GHS 363,984 | 30% |
| Exceeding GHS 600,000 | 35% |

The preset also models the GRA-published 25% non-resident rate, 5% casual-worker tax, and applicable monthly special overtime rates (resident qualifying junior staff: 5% up to 50% of monthly basic salary and 10% on the excess; non-resident overtime: 20%). Special overtime calculations fail closed unless the run covers a complete calendar month. The 2026 rates took effect on 1 September 2026; the preset does not cover earlier periods.

The preset automatically calculates employee SSNIT at 5.5% of basic salary as a pre-tax deduction for Employee tax profiles, following the GRA PAYE guidance. Casual profiles do not receive this deduction. Owners must still confirm worker eligibility and current SSNIT limits before approving the rules. Employer contribution rates, ceilings, and filing requirements must likewise be verified and configured before use.

### Known scope limits

- The Ghana preset does not model bonus treatment, allowances and benefits in kind, other income, annual PAYE reconciliation, or external filing formats/submission. These amounts must not be omitted from a real statutory calculation.
- Payroll journals require active tenant-wide chart-of-account mappings for wage expense, employer contributions, employee tax, employee deductions, net wages payable, and payment cash/bank. Finalization and payment fail clearly until these mappings and an open accounting period are configured.
- Foreign-currency runs require approved tenant exchange rates effective on the period end and payment date. A non-zero realized FX difference also requires the tenant's realized FX gain/loss account mapping.
- A run cannot mix payroll currencies. Create one run per currency and period; each run snapshots its payroll currency, Finance base currency, and exchange rates so later rate changes cannot rewrite posted amounts.
- Ghana rules before 1 September 2026 and built-in presets for other jurisdictions/years are not supplied. Owners can configure a jurisdiction with `PayrollTaxRules` JSON and a source URL, then approve it; this is configuration support, not a verified country preset. A run without an active approved ruleset covering the full period is rejected.
- The requested rollout after Ghana is Kenya, Nigeria, Togo, Burkina Faso, Cameroon, China, France, England/UK, and the UAE. These jurisdictions are not yet shipped as verified presets. Local/regional rules, nationality/residency distinctions, cumulative tax calculations, and mandatory contribution ceilings need explicit modeling and official-source validation before a preset can be approved.
- Employee deductions and employer contributions can currently be configured and assigned as effective-dated fixed amounts or percentages. Statutory contribution schedules, caps, country eligibility, and cumulative year-to-date limits are not automatically evaluated by the payroll calculator.
- Payroll is not a substitute for jurisdiction-specific professional review. Owner approval records tenant configuration; it is not legal certification.

<a id="phase-3-storefront"></a>
## Phase 3 — Tenant-Scoped Storefront: Implementation Status

Tenant-scoped storefront customer registration/login (Individual /
Team) remains reachable on each tenant's own subdomain, with
KYC/KYB gated by tenant-admin approval before credentials are issued.
The public marketplace is a separate directory of active storefront
subscriptions; it sends shoppers to each tenant's own storefront so
catalogs, customer accounts, and orders remain tenant-scoped.

### Design recap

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

**Customer account scoping is structural, not a checked field**:
`/api/v1/storefront/*` is deliberately left OFF
`TenantResolutionMiddleware`'s exempt-path list (unlike
`/api/v1/auth`, which staff hit from admin URLs with no tenant
subdomain and so resolves tenant from the request body instead). A
storefront customer physically cannot register or log in without
being on their tenant's subdomain, because that's the only way
`ITenantContext.TenantId` gets populated for that request — there's no
tenant parameter anywhere in `CustomerAccountService` to get wrong.
The cross-tenant marketplace directory is separately exposed at
`GET /api/v1/marketplace/storefronts`; that route ignores tenant headers
and returns only active tenants with an active storefront module
entitlement. It exposes public tenant directory fields only, then links
to the tenant subdomain for catalog browsing, registration, and orders.

### What's in this snapshot

#### DB
- `058_storefront_customer_accounts.sql` — `customer_accounts`
  (entity-type/team-kind CHECK constraints + trigger-enforced shape,
  KYC/KYB as `jsonb`, approval workflow columns, redacted audit
  trigger), `customer_account_documents` (KYC/KYB file links via
  existing `file_uploads`), `customer_refresh_tokens` (separate token
  space from staff `refresh_tokens`)

#### Domain / Infrastructure
- `Entities/StorefrontEntities.cs` — `CustomerAccount`,
  `CustomerAccountDocument`, `CustomerRefreshToken`,
  `CustomerEntityType`, `CustomerTeamKind`, `CustomerAccountStatus`
- `AppDbContext` — `DbSet`s + full mapping for all three new entities

#### Application
- `Application/Storefront/CustomerAccountService.cs` —
  `RegisterIndividualAsync`/`RegisterTeamAsync` (re-application after
  rejection UPDATEs the same row rather than inserting a duplicate),
  `AttachDocumentAsync`, `ApproveAsync` (provisions
  `ContractEntity`+`EntityMember` for Team, generates + sends
  credentials, reuses `AuthService`'s explicit-transaction workaround
  for the RLS-under-multi-statement-`SaveChanges` issue), `RejectAsync`,
  `LoginAsync`/`RefreshAsync` (rotate-on-use, revoke-chain-on-reuse,
  same shape as staff refresh), `ChangePasswordAsync`

#### Api
- `Controllers/StorefrontController.cs` — `StorefrontAuthController`
  (`/api/v1/storefront/auth/*`: register/individual, register/team,
  register/{id}/documents, login, refresh, change-password, me — all
  `[AllowAnonymous]` except change-password/me) and
  `StorefrontRegistrationsController`
  (`/api/v1/storefront/registrations`, `[Authorize(Roles =
  "Owner,Manager")]`: list/filter by status, view KYC/KYB documents,
  approve, reject)
- `Program.cs` — `CustomerAccountService` registered

#### Frontend — separate `storefront/` app, deployed at `/shop/`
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

### Production-readiness review — fixes applied (this round)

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

### Historical review notes (before Stage 5–7 integration)

- **No `dotnet restore`/build was run.** This container's network
  allowlist doesn't include nuget.org (only npm/pip/crates/github
  registries are reachable), so the C# additions in this and the prior
  round are unverified by a real compile — reviewed by hand against the
  existing codebase's exact field names/signatures, but treat them as
  needing a first `dotnet build` pass before deploying, same as any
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

### Current validation

- The API builds locally with .NET 10; the staff UI and customer
  storefront both pass their production TypeScript/Vite builds.
- Migrations 001–071 were applied to disposable local PostgreSQL 16.
  Storefront migrations 067–071 were rolled back in reverse order and
  reapplied successfully.
- Backend tests and focused EF model-mapping tests run through the
  test project, which now explicitly enables test execution.

### Open items (partially addressed this round — see checked items)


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
    (active, unexpired, under max_uses, email match); a successful
    one-use redemption also deactivates the link immediately. Failed
    registration rolls back the claim so the invited member can retry.
    The `EntityMember` and already-Approved `CustomerAccount` are created
    in the same transaction.
  - Redeem fails closed if the issuing admin or the ContractEntity is
    no longer active; all invalid cases return one generic message.
  - Invites are bound to one email, expire within 30 days, and allow one
    successful redemption. The admin invite list distinguishes used
    links from revoked ones.
  - Frontend: `/team` (admin: create/revoke invites, list members) and
    `/join?token=` (anonymous registration).
  - Not built: removing/suspending a member from the storefront,
    per-member allowances (staff set those via `EntityMembersController`),
    and Team ordering UI (Team orders still go through the meal-booking
    path, not `POST /storefront/orders`).
- **Global marketplace storefront (implemented).** The apex/`www`
  storefront app displays a public directory of tenants with an active
  `storefront_online_ordering` plan entitlement or active add-on.
  It requests each tenant's public menu from that tenant's own subdomain
  and combines the safe product/meal projections into a searchable feed;
  no cross-tenant catalog query or tenant RLS bypass is used. Directory
  entries use public tenant name, subdomain, venue type, country, and
  currency. Product and storefront links open the tenant subdomain, where
  anonymous browse and checkout continue. Checkout offers account request
  or sign-in and carries the cart through those routes; customer accounts
  and order placement remain tenant-bound.


### Round 6 additions (password reset → branding)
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

### Still open
- Autonomous recurring orders; templates are manually retriggered.
- Delivery fees/zones and delivery checkout (the storefront checkout
  currently offers pickup).
- Payment capture at storefront checkout and customer order-status
  email notifications.
- PayAsYouEat settlement still needs a payment integration. Postpaid and
  Prepaid group orders are supported after admin approval.
- Registration-file retention/deletion policy.

### Group-managed ordering update — migration 124

- Group admins allocate each active member a spending cap, meal-count
  cap, and daily/weekly/monthly reset period. The sum of active member
  spending allocations must exactly equal the tenant-configured group
  `CreditLimit`; tenant admins remain responsible for contract terms and
  the group-wide budget.
- Member meal requests reserve their allowance and are not written to
  `meal_orders` until the group admin approves them. Approval rechecks
  published menu availability, cutoff, the member's current allocation,
  group billing limits, and prepaid credit. A menu item name or price
  changed after the request requires the member to submit it again.
- Declined/cancelled requests release their reserved allowance. Suspending
  a member cancels their pending requests and revokes refresh tokens.
- Member enrollment links are bound to one email and can be redeemed
  once. Members verify their email, then sign in with a short-lived,
  single-use email code. Group admins continue to use their existing
  approved Team customer account and password login.
- The group admin portal exposes allowance allocation and the approval
  queue at `/team`; members submit requests and track their status at
  `/team/order`.

PayAsYouEat settlement, contract start/end and renewal controls, direct
operator-issued group-admin onboarding links, and automatic invite-email
delivery are not included in migration 124.
