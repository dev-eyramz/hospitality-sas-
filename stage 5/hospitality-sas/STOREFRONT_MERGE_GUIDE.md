# Storefront module — merge guide for the root project

Built as an add-on to the root hospitality-sas tree. Almost everything is
NEW files; only 6 root files are touched. Paths are relative to repo root.

## 1. Drop-in files (no conflicts expected)
- `storefront/`                                   (new Vite app — separate from `ui/`)
- `db/migrations/058_storefront_customer_accounts.sql`
- `db/migrations/059_storefront_orders_and_recurring.sql`
- `db/migrations/060_storefront_team_invites.sql`
- `src/HospitalitySaaS.Domain/Entities/StorefrontEntities.cs`
- `src/HospitalitySaaS.Infrastructure/Persistence/StorefrontModelConfiguration.cs`
- `src/HospitalitySaaS.Application/Storefront/` (CustomerAccountService, CustomerOrderService, TeamInviteService)
- `src/HospitalitySaaS.Api/Controllers/StorefrontController.cs`, `StorefrontTeamController.cs`
- `PHASE3_STOREFRONT_NOTES.md`

**Migration numbers:** if the root project has already used 058+, renumber
these three files keeping their relative order (058 -> 059 -> 060 depend on
each other: 059 needs `customer_accounts`, 060 alters it). Contents don't
reference their own numbers.

## 2. Root files touched (apply by hand or `git apply storefront-shared-files.patch`)
| File | Change | Size |
|---|---|---|
| `AppDbContext.cs` | 5 `DbSet` lines (CustomerAccounts, CustomerAccountDocuments, CustomerRefreshTokens, CustomerRecurringOrderTemplates, TeamMemberInvites) + one line in `OnModelCreating`: `modelBuilder.ApplyStorefrontModel();` | tiny |
| `Program.cs` | 3 `AddScoped` lines (CustomerAccountService, CustomerOrderService, TeamInviteService); CORS: dynamic wildcard-subdomain origin check driven by `Cors:AllowedWildcardDomains` replaces the static `WithOrigins` list | small |
| `appsettings.json` | `Cors` section | 4 lines |
| `TenantResolutionMiddleware.cs` | **Security-relevant.** Paths under `/api/v1/storefront` resolve the tenant from the Host header ONLY (X-Tenant-ID ignored). Without this, a customer could read another tenant's storefront by sending a header. | ~20 lines |
| `OrderService.cs` | `PlaceOrderRequest` gets a trailing optional `Guid? CustomerAccountId = null`; set on the new `Order` | 2 lines |
| `OrderingEntities.cs` | `Order.CustomerAccountId` property | 1 line |

The `OrderService` change is additive (trailing optional param) — existing
call sites compile unchanged; storefront orders reuse the exact same
inventory/tax/kitchen-ticket pipeline.

## 3. Behaviour other agents should know about
- Customer JWTs carry `Role=Customer`; no staff endpoint lists that role, so they 403 there.
- Storefront endpoints require `[Authorize(Roles="Customer")]` or are `[AllowAnonymous]` (browse, register, login, team join).
- Team invites are in their own table (`team_member_invites`), NOT `entity_access_links`: those links gate anonymous meal ordering and carry order-specific fields + a use counter with different meaning.
- Existing `entity_access_links` has no RLS policy in 055 (pre-existing; worth a follow-up in the root project, not changed here).
- No background-job infrastructure exists, so "recurring" orders are saved templates the customer re-triggers; a future scheduler can call `CustomerOrderService.PlaceFromTemplateAsync`.

## 4. NOT verified in this environment
No `dotnet build` (nuget unreachable) and no `npm run build` was run. After
merging, run both and the migrations against a scratch DB first.
