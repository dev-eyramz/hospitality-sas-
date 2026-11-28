# API surface and code/module reference

## API conventions

- HTTP routes are versioned under `/api/v1`; controllers are in [`src/HospitalitySaaS.Api/Controllers/`](../src/HospitalitySaaS.Api/Controllers/).
- Authenticated requests use a bearer token. Tenant APIs additionally need the tenant resolved from the host or the local tenant lookup header. Platform-admin APIs use a separate token and `PlatformAdminAccess` policy.
- Most tenant routes use `AppDbContext`, tenant query filters, and PostgreSQL RLS. Public storefront/meal routes are explicitly anonymous and return narrower projections.
- API DTOs are generally declared near their controller. Core business rules belong in Application services, not UI components.
- Errors typically use HTTP 400 for invalid input, 401/403 for auth/authorization, 404 for absent resources, and 409 for conflicting business-state transitions; individual controllers may differ.
- Swagger is wired through Swashbuckle; inspect `Program.cs` for the environment in which it is enabled.

## Route catalogue

This is a route-family index, not an exhaustive action-by-action OpenAPI dump. The controller route attributes and action methods remain authoritative.

| Capability | Route family | Controller(s) |
|---|---|---|
| Tenant sign-in, user accounts, password/session management | `/api/v1/auth`, `/api/v1/auth/mfa`, `/api/v1/auth/oauth` | `AuthController`, `MfaController`, `OAuthController` |
| Platform sign-in and tenant administration | `/api/v1/platform-admin/auth`, `/api/v1/platform-admin/admins`, `/api/v1/platform-admin/tenants`, `/api/v1/platform-admin/audit-log` | `PlatformAdminAuthController`, `PlatformAdminAdminsController`, `PlatformAdminTenantsController` |
| Platform plans, subscription billing and payment configuration | `/api/v1/platform-admin/subscriptions`, `/api/v1/platform-admin/payment-accounts`, `/api/v1/platform-admin/tenants/{tenantId}/payment-gateways`, `/api/v1/platform-admin/tenants/{tenantId}/integrations` | `PlatformAdminSubscriptionsController`, `PlatformAdminPaymentAccountsController`, `PlatformAdminPaymentGatewaysController`, `PlatformAdminIntegrationsController` |
| Tenant subscription and payment setup | `/api/v1/subscription`, `/api/v1/payment-accounts` | `TenantSubscriptionController`, `TenantPaymentAccountsController` |
| Venue, catalog, orders, tables, reservations and waitlist | `/api/v1/venues`, `/api/v1/menu-items`, `/api/v1/menu-categories`, `/api/v1/orders`, `/api/v1/dining-tables*`, `/api/v1/reservations`, `/api/v1/waitlist` | `VenuesController`, `MenuItemsController`, `MenuCategoriesController`, `OrdersController`, `DiningTablesController`, `DiningSectionsController`, `ReservationsController`, `WaitlistController` |
| Kitchen, delivery, splits, gift cards, promotions and loyalty | `/api/v1/kitchen`, `/api/v1/deliveries`, `/api/v1/riders`, `/api/v1/orders/{id}/splits`, `/api/v1/gift-cards`, `/api/v1/promotions`, `/api/v1/loyalty` | `KitchenController`, `DeliveriesController`, `DeliveryRidersController`, `OrderSplitsController`, `GiftCardsController`, `PromotionsController`, `LoyaltyController` |
| Inventory and procurement | `/api/v1/inventory-items`, `/api/v1/inventory-categories`, `/api/v1/inventory-counts`, `/api/v1/suppliers` | `InventoryController`, `InventoryCategoriesController`, `InventoryCountsController`, `SuppliersController` |
| Finance and payments | `/api/v1/finance`, `/api/v1/payments`, `/api/v1/tax-rates` | `FinanceController`, `PaymentsController`, `TaxRatesController` |
| Hotel PMS | `/api/v1/hotel` | `HotelPmsController` |
| Payroll | `/api/v1/payroll` | `PayrollController` |
| Staff, scheduling, shifts and time | `/api/v1/staff-members`, `/api/v1/operational-shifts`, `/api/v1/shift-assignments`, `/api/v1/shift-swaps`, `/api/v1/time-clock`, `/api/v1/time-off`, `/api/v1/user-access/role-permissions` | `StaffMembersController`, `OperationalShiftsController`, `ShiftAssignmentsController`, `ShiftSwapsController`, `TimeClockController`, `TimeOffController`, `TenantJobRolePermissionsController` |
| Reports and audit | `/api/v1/reports`, `/api/v1/audit-logs` | `ReportingController`, `AuditLogsController` |
| Tenant communications, notifications and API access | `/api/v1/customer-communications`, `/api/v1/notification-templates`, `/api/v1/notifications`, `/api/v1/api-keys`, `/api/v1/webhooks` | `CustomerCommunicationsController`, `NotificationTemplatesController`, `NotificationsController`, `ApiKeysController`, `WebhookSubscriptionsController` |
| Corporate meal booking | `/api/v1/meal-booking/*`, `/api/v1/meal-portal` | `MealBookingControllers`, `ContractMealPlansController`, `ContractInvoicesController`, `MealPortalController` |
| Customer storefront and account | `/api/v1/storefront`, `/api/v1/storefront/auth`, `/api/v1/storefront/orders`, `/api/v1/storefront/reservations`, `/api/v1/storefront/team`, `/api/v1/storefront/registrations`, `/api/v1/storefront/account` | `StorefrontController`, `StorefrontOrdersController`, `StorefrontReservationsController`, `StorefrontTeamController`, `StorefrontTeamOrdersController`, `StorefrontRegistrationFilesController`, `StorefrontRecoveryController`, `StorefrontAdminController`, `StorefrontSettingsController`, `StorefrontChannelsController` |
| Storefront channel webhooks | `/api/v1/webhooks/storefront-channels` | `StorefrontChannelWebhooksController` |
| Files and customer directory | `/api/v1/files`, `/api/v1/customers` | `FilesController`, `CustomersController` |

### Example key actions

| Workflow | Example route/action | Source |
|---|---|---|
| Login and rotating refresh | `POST /api/v1/auth/login`, `POST /api/v1/auth/refresh` | [`AuthController`](../src/HospitalitySaaS.Api/Controllers/AuthController.cs) |
| Place/list/read order, update status | `POST/GET /api/v1/orders` | [`OrdersController`](../src/HospitalitySaaS.Api/Controllers/OrdersController.cs) |
| Initiate payment and receive provider callback | `POST /api/v1/payments/orders/{orderId}/initiate`, `POST /api/v1/payments/webhook` | [`PaymentsController`](../src/HospitalitySaaS.Api/Controllers/PaymentsController.cs) |
| Provision tenant | `POST /api/v1/platform-admin/tenants/onboard` | [`PlatformAdminTenantsController`](../src/HospitalitySaaS.Api/Controllers/PlatformAdminTenantsController.cs) |
| Validate meal-portal access link and place meal order | `GET /api/v1/meal-portal/validate`, `POST /api/v1/meal-portal/order` | [`MealPortalController`](../src/HospitalitySaaS.Api/Controllers/MealPortalController.cs) |
| Browse storefront tenant/menu | `GET /api/v1/storefront/tenant` and browse actions | [`StorefrontController`](../src/HospitalitySaaS.Api/Controllers/StorefrontController.cs) |
| Request/list/cancel a customer reservation | `POST/GET /api/v1/storefront/reservations`, `POST /api/v1/storefront/reservations/{id}/cancel` | [`StorefrontReservationsController`](../src/HospitalitySaaS.Api/Controllers/StorefrontReservationsController.cs) |
| Track customer order and delivery status | `GET /api/v1/storefront/orders` | [`StorefrontOrdersController`](../src/HospitalitySaaS.Api/Controllers/StorefrontOrdersController.cs) |

Storefront reservation actions require a `Customer` bearer token and the `tables_reservations` entitlement. Ownership is derived from the authenticated account, and list/cancel queries are scoped to that account and tenant. Customer order summaries include `deliveryStatus` when a delivery record exists (`Pending`, `Assigned`, `InTransit`, `Delivered`, or `Failed`); the storefront refreshes active orders every 10 seconds.

## Layer/module map

### Backend layers

| Layer | Responsibility | Main source paths |
|---|---|---|
| API | HTTP contracts, auth policies, middleware order, hosted service registration, static SPA delivery | [`src/HospitalitySaaS.Api/`](../src/HospitalitySaaS.Api/) |
| Application | Orchestration, validation, business workflows, provider-independent contracts | [`src/HospitalitySaaS.Application/`](../src/HospitalitySaaS.Application/) |
| Domain | Entities, enums, tenant marker interface, state vocabulary | [`src/HospitalitySaaS.Domain/`](../src/HospitalitySaaS.Domain/) |
| Infrastructure | EF Core, RLS connection/session behavior, gateways, storage, notifications, outbox | [`src/HospitalitySaaS.Infrastructure/`](../src/HospitalitySaaS.Infrastructure/) |
| Database | Forward and optional down migrations, seed scripts, role/bootstrap and migration runner | [`db/`](../db/) |

### Application service areas

There are 77 Application C# source files across these business areas. The service names below are direct paths; public method signatures and validation rules should be read at the linked class before changing behavior.

| Area | Source files / responsibility |
|---|---|
| Authentication | [`AuthService`](../src/HospitalitySaaS.Application/Auth/AuthService.cs), `MfaService`, `OAuthLoginService` — staff credential, MFA and OAuth lifecycle |
| Finance | [`FinanceService`](../src/HospitalitySaaS.Application/Finance/FinanceService.cs), `FinanceSettlementService` — periods, journals, AR/AP, bank workflows and settlements |
| Hotel PMS | [`Hotel/`](../src/HospitalitySaaS.Application/Hotel/) — `HotelPmsService`, `HotelFolioService`, `HotelFolioSettlementService`, `HotelNightAuditService`, `HotelGuestProfileService`, `HotelReservationGroupService`, `HotelPropertySetupService`, `HotelLedgerService`, `HotelPmsReportService` |
| Inventory and ordering | [`Ordering/`](../src/HospitalitySaaS.Application/Ordering/) — `OrderService`, `OrderSplitService`, `TaxService`; plus [`InventoryService`](../src/HospitalitySaaS.Application/Inventory/InventoryService.cs), `KitchenTicketService` |
| Payment | [`Payments/`](../src/HospitalitySaaS.Application/Payments/) — `PaymentService`, `PaymentAccountingService`, `TenantPaymentAccountsService` |
| Payroll | [`Payroll/`](../src/HospitalitySaaS.Application/Payroll/) — `PayrollService`, `PayrollSalaryPaymentService` |
| Staff operations | [`Staff/`](../src/HospitalitySaaS.Application/Staff/) — `StaffManagementService`, `TimeClockService`, `TimeOffService`; [`Shifts/`](../src/HospitalitySaaS.Application/Shifts/) — assignment/swap services and transition policies |
| Meal booking | [`MealBooking/`](../src/HospitalitySaaS.Application/MealBooking/) — entities, plans, members, schedules, orders, invoices, access links and ledger |
| Customer storefront | [`Storefront/`](../src/HospitalitySaaS.Application/Storefront/) — accounts, orders, recovery, registration files, team invites/orders, settings |
| Customer communications | [`Customers/`](../src/HospitalitySaaS.Application/Customers/) — customer directory and campaign delivery |
| Platform admin | [`PlatformAdmin/`](../src/HospitalitySaaS.Application/PlatformAdmin/) — admin auth, tenant provisioning, plans, module billing and provider configuration |
| Other operations | `Delivery/`, `Reservations/`, `Suppliers/`, `Reporting/`, `Marketing/`, `GiftCards/`, `Loyalty/`, `Files/`, `Notifications/` under `src/HospitalitySaaS.Application/` |

### Frontend areas

- [`ui/`](../ui/) is the management SPA. Its page areas include finance, hotel/PMS, payroll, staff/time, inventory, catalog, POS/orders, platform administration, customer communications, storefront administration, and role-specific operational dashboards.
- [`storefront/`](../storefront/) is the public customer application for tenant-branded browsing, registration, account recovery, individual/team orders, and customer preferences.
- The API serves the compiled SPA files. The frontend is not an authorization boundary; the API repeats tenant, role, and entitlement checks.

## Core class model

The following diagram shows the main collaboration shape rather than every service/entity type. See the entity catalogue in [data model](data-model.md) for domain types and the Application directories above for implementation classes.

```mermaid
classDiagram
  class Controller {
    +bind request DTO
    +authorize request
    +map result to HTTP response
  }
  class ApplicationService {
    +validate business state
    +coordinate persistence and integrations
  }
  class AppDbContext {
    +tenant-scoped DbSets
    +query filters
    +outbox event helper
  }
  class TenantContext {
    +TenantId
    +Subdomain
    +ActorId
  }
  class IMustHaveTenant {
    <<interface>>
    +TenantId
  }
  class OrderService {
    +PlaceOrderAsync(request, ct)
    +UpdateStatusAsync(orderId, status, ct)
  }
  class PaymentService {
    +InitiatePaymentAsync(orderId, splitId, ct)
    +HandleWebhookAsync(gateway, payload, signature, ct)
  }
  class FinanceService {
    +PostJournalAsync(journalId, ct)
    +ReverseJournalAsync(journalId, key, date, reason, ct)
  }
  class Order {
    +Id
    +TenantId
    +VenueId
    +Status
    +PaymentStatus
    +Total
  }
  class Payment {
    +Id
    +TenantId
    +OrderId
    +Status
    +Amount
    +ProviderPaymentIntentId
  }
  class JournalEntry {
    +Id
    +TenantId
    +Status
    +IdempotencyKey
    +ReversalOfId
  }
  Controller --> ApplicationService
  ApplicationService --> AppDbContext
  AppDbContext --> TenantContext
  OrderService ..> Order
  PaymentService ..> Payment
  PaymentService ..> Order
  FinanceService ..> JournalEntry
  Order ..|> IMustHaveTenant
  Payment ..|> IMustHaveTenant
  JournalEntry ..|> IMustHaveTenant
```

## Security boundaries

- Tenant roles are `Owner`, `Manager`, `Staff`; the application also supports tenant job-role permissions and module-entitlement attributes.
- Platform admins use separate auth and the `PlatformAdminAccess` policy; a tenant Owner token is not a platform-admin token.
- Anonymous endpoints are limited to explicitly public flows (storefront browse/auth, meal portal, signed provider/webhook callbacks, health).
- API-key auth is handled by a custom authentication handler; scopes/claims must still pass downstream authorization.
- Tenant-owned entities implement `IMustHaveTenant` except documented platform/global records. EF query filters and PostgreSQL RLS are both used; do not add a tenant-owned entity without following the existing model/migration/RLS patterns.
- Payment webhooks are anonymous at the HTTP-auth layer by design; provider signature validation is their authentication.

