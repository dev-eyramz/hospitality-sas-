# System overview and operating guide

## Executive summary

Hospitality SaaS is a multi-tenant hospitality ERP covering point of sale, restaurant operations, inventory, hotel PMS, finance, payroll, staff operations, meal booking, customer storefronts, communications, and platform-level tenant/subscription administration.

The backend is a layered .NET application deployed as one ASP.NET Core API process. Two separate React SPAs (management and storefront) are built into that deployment. PostgreSQL is the shared relational store; tenant context, database row-level security (RLS), EF query filters, and role/entitlement policies provide tenant boundaries. External payment, messaging, OAuth, and object-storage providers are adapters, not separate in-repository services.

```mermaid
flowchart LR
  Staff["Tenant staff / managers"] --> UI["Management SPA"]
  Customers["Storefront customers"] --> Shop["Customer storefront SPA"]
  Admins["Platform administrators"] --> UI
  UI --> API["ASP.NET Core API"]
  Shop --> API
  API --> App["Application services"]
  App --> Domain["Domain entities and rules"]
  App --> Infra["Infrastructure adapters"]
  Infra --> DB[("PostgreSQL 16")]
  Infra --> Providers["Payment, SMTP/SMS, OAuth, S3 providers"]
  API --> Static["Served SPA assets"]
```

### Use-case view — actors and goals

```mermaid
flowchart LR
  Owner["Tenant Owner / Manager"] --> Setup["Configure tenant, venues, users, plans"]
  Owner --> Finance["Manage accounting, payments, reconciliation"]
  Owner --> People["Manage staff, payroll, scheduling"]
  Staff["Server / bartender / cashier"] --> POS["Create and fulfill orders"]
  Staff --> Tables["Manage tables, reservations, waitlist"]
  Kitchen["Cook / chef / kitchen lead"] --> KitchenOps["Manage kitchen tickets and stations"]
  Housekeeping["Reception / housekeeping"] --> PMS["Manage reservations, rooms, folios, tasks"]
  Buyer["Inventory / procurement operator"] --> Stock["Count, adjust, purchase, receive stock"]
  Customer["Individual / team customer"] --> Shop["Browse, register, order, manage account"]
  MealMember["Corporate meal member"] --> MealPortal["Validate link, choose schedule, place meal order"]
  PlatformAdmin["Platform administrator"] --> PlatformOps["Provision tenants, plans, integrations, billing"]
  External["Payment / messaging / channel provider"] --> Callbacks["Send signed callbacks or receive events"]
  POS --> Finance
  KitchenOps --> POS
  PMS --> Finance
  Stock --> POS
```

## Technology and infrastructure inventory

Versions below are from project manifests and lockfiles, or the runtime version available during documentation. Frontend lockfile versions are exact resolutions; `.csproj` values are the declared package versions. The API project includes comments that several telemetry/payment package versions were not independently checked against NuGet at the time those references were added.

| Layer | Technology/package | Version | Role |
|---|---|---:|---|
| Backend runtime | .NET SDK / ASP.NET Core | Target `net10.0`; SDK observed `10.0.102` | HTTP API, middleware, hosted workers |
| Frontend runtime | Node.js / npm | Observed `25.8.1` / `11.18.0` | Dependency install, Vite builds and local frontend servers |
| Backend language | C# | .NET 10 language toolchain | Domain, application, API, infrastructure |
| Persistence | Entity Framework Core | `9.0.1` direct reference; Npgsql provider `9.0.4` | ORM and PostgreSQL access |
| Persistence | EFCore.NamingConventions | `9.0.0` | Snake-case database naming |
| Database | PostgreSQL | `16-alpine` in Compose | Tenant and platform data, RLS, outbox |
| API documentation | Swashbuckle.AspNetCore | `6.6.2` | Swagger/OpenAPI in configured environments |
| Auth/security | JWT Bearer / JWT library | `9.0.1` / `8.2.1` | Access tokens, claims and validation |
| Auth/security | BCrypt.Net-Next | `4.2.0` | Password hashing |
| Management UI | React / React DOM | Locked `19.3.1` | Tenant and platform administration SPA |
| Management UI | TypeScript / Vite | Locked `7.0.2` / `8.4.0` | Type checking and build/dev server |
| Management UI | Tailwind CSS / Recharts | Locked `4.3.5` / `3.11.1` | Styling and dashboards |
| Storefront UI | React / React DOM | Locked `19.3.1` | Public customer storefront SPA |
| Storefront UI | TypeScript / Vite | Locked `5.7.3` / `6.4.6` | Type checking and build/dev server |
| Storefront UI | Tailwind CSS | Locked `3.4.19` | Storefront styling |
| Logging/telemetry | Serilog / OpenTelemetry | `8.0.3` ASP.NET provider / `1.15.3`–`1.16.0` | Structured logs, traces, optional metrics |
| Payment integrations | Stripe.net | `47.4.0` declared | Stripe provider adapter |
| Payment integrations | Eganow, Hubtel, Paystack | In-repository adapters; no separate package | Tenant-configurable provider integrations |
| Email/SMS | SMTP / Lettr / Twilio | SMTP and Lettr API for email; Twilio `7.7.0` for SMS | Email and SMS delivery |
| Push | Firebase Cloud Messaging adapter | In-repository implementation | Push delivery |
| File storage | AWS S3 SDK | `4.1.2` | Configurable object storage |
| Tests | Microsoft.NET.Test.Sdk / xUnit / runner | `17.12.0` / `2.9.2` / `2.8.2` | Unit and database-backed integration coverage |
| Local orchestration | Docker Compose | Compose file format | PostgreSQL, one-shot migration/seed job, backend |
| Queueing/cache | PostgreSQL outbox; no Redis or external broker declared | — | Durable work dispatch and status polling |
| CI/CD | No checked-in GitHub Actions workflow found in the repository survey | — | Build/deploy automation is external or not yet committed |

`ui/package-lock.json` and `storefront/package-lock.json` are the source for exact frontend resolutions. The two SPAs intentionally do not share the same Tailwind/Vite/TypeScript major versions.

## Architecture and data movement

### DFD level 0 — context

```mermaid
flowchart LR
  Staff["Staff / tenant operators"] -->|orders, schedules, finance, setup| System["Hospitality SaaS"]
  Customers["Customers / meal members"] -->|browse, register, order, preferences| System
  Platform["Platform administrators"] -->|tenant, plan, integration management| System
  Payment["Payment providers"] <-->|payment intents, webhooks, status| System
  Messaging["Email / SMS / push providers"] <-->|notifications| System
  ObjectStore["S3-compatible object storage"] <-->|uploaded files| System
  System <-->|tenant and platform records| DB[("PostgreSQL")]
```

### DFD level 1 — request and background paths

```mermaid
flowchart LR
  Client["Browser / external client"] --> Edge["ASP.NET Core middleware"]
  Edge -->|resolve tenant, authenticate, authorize| API["Controllers"]
  API --> App["Application services"]
  App -->|tracked writes and reads| TenantDB[("PostgreSQL app_user + tenant RLS")]
  App -->|enqueue domain event| Outbox[("outbox_events")]
  Worker["OutboxDispatcherService"] -->|claim/read work| WorkerDB[("PostgreSQL app_worker")]
  Worker -->|email, SMS, push, webhook| External["External providers / webhook subscribers"]
  App -->|payment intent / refund| Gateway["Payment gateway"]
  Gateway -->|signed webhook or polled status| API
  App --> Storage["File storage adapter"]
  Storage --> S3["S3-compatible storage"]
  Platform["Platform-admin APIs"] -->|platform scope| PlatformDB[("PostgreSQL platform tables")]
```

The outbox and the payment poller are hosted in the API process. They are not separate worker deployments or a message broker. The worker context uses a distinct database role and narrowly scoped grants; it is not the normal request-scoped tenant context.

## Prerequisites and environment setup

### Prerequisites

- Docker Engine with Docker Compose plugin (recommended for local startup).
- For building outside Docker: .NET SDK 10, Node.js/npm compatible with the lockfiles, and PostgreSQL 16.
- For frontend-only work: install dependencies separately in `ui/` and `storefront/`.
- Provider credentials only when exercising the corresponding integration.

### Environment variables

`.env.example` contains the Compose-required inputs. Create a private `.env` from it and populate secrets locally; do not commit `.env` or paste secret values into tickets or documentation.

| Variable | Required? | Format / purpose |
|---|---|---|
| `POSTGRES_BOOTSTRAP_USER` | Yes for Compose | PostgreSQL bootstrap role name; example file uses `hospitality_bootstrap` |
| `POSTGRES_BOOTSTRAP_PASSWORD` | Yes | Secret used by the bootstrap role |
| `POSTGRES_HOST_PORT` | No | Host port mapped to PostgreSQL; defaults to `5432` |
| `APP_USER_PASSWORD` | Yes | Password for tenant-scoped API database role `app_user` |
| `APP_WORKER_PASSWORD` | Yes | Password for outbox/worker role `app_worker` |
| `APP_MIGRATOR_PASSWORD` | Yes | Password for migration role |
| `MIGRATION_BASELINE_VERSION` | Normally unset | Existing-schema baseline only after separately auditing a database without `schema_migrations`; remove after initializing migration history |
| `JWT_SIGNING_KEY` | Yes for API | High-entropy secret; generate at least 32 random bytes, e.g. `openssl rand -hex 32` |
| `PASSWORD_RESET_URL_BASE` | Recommended | HTTPS frontend base URL used for invitation/password-reset links |
| `PLATFORM_ADMIN_BOOTSTRAP_TOKEN` | First platform-admin bootstrap only | Random secret of at least 32 characters; unset after initial setup |

Compose also sets `ConnectionStrings__DefaultConnection`, `ConnectionStrings__OutboxWorkerConnection`, `Jwt__Issuer`, `Jwt__Audience`, `PlatformAdmin__BootstrapToken`, `Auth__PasswordResetUrlBase`, `Cors__AllowedOrigins__0`, and `Cors__AllowedOrigins__1` in the backend container. Additional provider and telemetry settings are read through standard ASP.NET Core configuration (`Section__Key` environment-variable form) and tenant integration records; inspect `Program.cs` and each adapter before configuring a production deployment.

### Install, migrate, run, test, build

From the repository root:

```sh
cp .env.example .env
# Fill the blank secret values in .env with locally generated values.
docker compose up --build
```

Compose starts PostgreSQL, waits for its health check, runs `db-init` (migrations and seed data), then starts the backend. The backend serves the compiled SPAs. Check readiness with:

```sh
curl -i http://localhost/health
docker compose logs --tail=100 backend
```

Useful development/verification commands:

```sh
dotnet restore HospitalitySaaS.sln
dotnet build HospitalitySaaS.sln
dotnet test tests/HospitalitySaaS.Tests/HospitalitySaaS.Tests.csproj

cd ui && npm ci && npm run build
cd ../storefront && npm ci && npm run build
```

Run `npm run dev` in either SPA directory for its Vite development server. To apply migrations without rebuilding the backend, use the Compose `db-init` service as documented in `docker-compose.yml`; do not run the migrator against production until the target database, credentials, backup, and baseline state have been reviewed. The migration runner records applied versions in `schema_migrations`; rollback support exists only for a latest migration with a corresponding `.down.sql`.

The container exposes API/UI on host port `80` and `5001`, and PostgreSQL on `127.0.0.1:${POSTGRES_HOST_PORT:-5432}`. Avoid `docker compose down -v` unless you deliberately intend to delete the local database volume.

## How users work with the system

1. A platform administrator authenticates through the platform-admin auth endpoints and provisions a tenant, initial venue, and owner.
2. Tenant owners invite users. Tenant users sign in with their tenant subdomain; MFA may require a second verification step.
3. Middleware resolves the tenant before tenant-scoped APIs execute. Role/action permissions and plan/module entitlements then control access.
4. Operators work in the management SPA: configure venues and catalogs, schedule staff, take orders, process payments, manage inventory, and review finance/PMS/payroll.
5. Customers browse the public storefront, place authenticated pickup/delivery orders, request table reservations, and view their own reservation and order progress. The meal portal remains token-based. Public browse projections intentionally expose fewer fields than staff APIs.
6. External payment providers call signed webhooks; background pollers reconcile pending transactions. Notification events are dispatched from the PostgreSQL outbox.

There are three built-in tenant roles (`Owner`, `Manager`, `Staff`), tenant-defined job roles/permissions, and a distinct platform-admin identity/policy. Role dashboards and visible navigation do not replace server-side authorization.

## Sample API usage

For production tenant endpoints, the tenant subdomain is normally part of the host. For local API access, the client uses the tenant lookup header expected by `TenantResolutionMiddleware`; current code resolves that value as a tenant **subdomain**. Do not assume it accepts a UUID or arbitrary custom domain.

Login:

```sh
curl -X POST "$BASE_URL/api/v1/auth/login" \
  -H 'Content-Type: application/json' \
  -d '{"email":"owner@example.test","password":"<password>","subdomain":"demo"}'
```

On success the response contains an access `token`, `expiresAt`, and rotating `refreshToken`. If MFA is enabled, login instead returns `mfaRequired` and a short-lived `mfaChallengeToken`; verify that challenge before treating the session as authenticated.

Place an order as an authorized tenant user:

```sh
curl -X POST "$BASE_URL/api/v1/orders" \
  -H 'Authorization: Bearer <access-token>' \
  -H 'X-Tenant-ID: demo' \
  -H 'Content-Type: application/json' \
  -d '{
    "venueId":"<venue-guid>",
    "fulfillmentType":"Pickup",
    "channel":"InPerson",
    "lines":[{"menuItemId":"<menu-item-guid>","quantity":1,"notes":null}],
    "diningTableId":null,
    "customerName":"Example Guest",
    "customerPhone":null,
    "deliveryAddress":null
  }'
```

Success returns `{ "id": "<order-guid>" }`. Order creation is also gated by the `pos_orders` module entitlement and validates tenant, venue, menu item, inventory, table, and fulfillment constraints in the service path.

Public storefront and meal-portal endpoints use narrower anonymous surfaces. For example:

```sh
curl "$TENANT_HOST/api/v1/storefront/tenant"
curl "$BASE_URL/api/v1/meal-portal/validate?token=<access-link-token>"
```

The storefront reservation request requires a customer account token and returns a pending request for restaurant confirmation:

```sh
curl -X POST "$TENANT_HOST/api/v1/storefront/reservations" \
  -H 'Authorization: Bearer <customer-access-token>' \
  -H 'Content-Type: application/json' \
  -d '{"venueId":"<venue-guid>","partySize":2,"reservationTime":"2026-12-01T19:00:00Z","notes":null}'
```

Customers can list/cancel their own reservation requests and poll their order list for kitchen and delivery status. The meal portal validates the access-link token on each operation; the token is not a tenant-wide API credential. Consult [API and module reference](api-and-modules.md) for route groups and [transaction notes](transactions-and-reliability.md) for payment/order states.

## Operational notes and known constraints

- `TenantResolutionMiddleware` currently selects tenants by subdomain; its comments describe potential custom-domain or GUID resolution, but those lookup paths are not implemented in the inspected query.
- `PlatformAdminTenantsController.Onboard` accepts the owner credential in the onboarding request. The source comments explicitly note that a production invitation/forced-reset flow would be preferable to exposing a password to the platform operator.
- `ModuleAccessOverrides:TemporaryFullAccessEmails` is a temporary configuration override in application configuration. Review and remove/replace it before production use.
- Metrics scraping is anonymous when enabled; restrict it at ingress/network policy. `/health` is intentionally anonymous.
- The Compose file uses `ASPNETCORE_ENVIRONMENT=Development`; production settings, TLS termination, secrets management, domain routing, backups, and monitoring are deployment responsibilities.
- The app uses database-backed RLS for tenant rows, but platform tables and worker contexts have separate access rules. See [data model and tenancy](data-model.md).

## Related workflow notes

- [Finance, hotel PMS, payroll, and storefront implementation notes](../HOSPITALITY_MODULE_WORKFLOWS.md)

