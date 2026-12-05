# Transaction lifecycle and reliability

## Ordering and payment lifecycle

### Order state machine

`OrderService` enforces forward transitions in application code:

```mermaid
stateDiagram-v2
  [*] --> Placed
  Placed --> Confirmed
  Placed --> Cancelled
  Confirmed --> Preparing
  Confirmed --> Cancelled
  Preparing --> Ready
  Preparing --> Cancelled
  Ready --> Completed
  Ready --> OutForDelivery
  OutForDelivery --> Completed
  Completed --> [*]
  Cancelled --> [*]
```

Cancellation from `Preparing` is conditional: prepared kitchen tickets already marked Ready/Bumped prevent cancellation because their stock cannot safely be restored. `Order.PaymentStatus` is `Unpaid`, `Paid`, or `Refunded`; payment status is distinct from fulfillment status.

### Payment record state machine

```mermaid
stateDiagram-v2
  [*] --> Pending: provider intent created
  Pending --> Succeeded: signed webhook or status poll
  Pending --> Failed: provider failure or timeout
  Succeeded --> Refunded: refund accepted
  Failed --> [*]
  Refunded --> [*]
  Succeeded --> [*]
```

The enum also contains `Cancelled`; the ordinary order-payment service path inspected here applies `Succeeded`, `Failed`, and `Refunded`. This diagram is the normal provider lifecycle, not a database-enforced transition constraint: handlers trust verified provider status, and a late status check may resolve a timed-out `Failed` record as `Succeeded`.

The provider operation and local database write are not one distributed ACID transaction. Payment initiation calls the gateway, then records the provider reference and local status. Signed webhooks and `PaymentStatusPoller` reconcile the eventual result. The poller runs every 25 seconds, processes bounded batches, and marks unresolved payment transactions failed after 10 minutes; the exact operation methods and provider-specific status mapping are in [`PaymentService`](../src/HospitalitySaaS.Application/Payments/PaymentService.cs) and [`PaymentStatusPoller`](../src/HospitalitySaaS.Api/BackgroundServices/PaymentStatusPoller.cs).

On successful order collection, Finance records the payment tender against mapped sales revenue, tax, tips, and discounts, plus inventory cost accounts when the order has recipe-backed inventory costs. Cash and bank tenders are recorded by staff with the corresponding tender mapping; provider-backed tenders use the tenant collection asset. The tenant's Finance setting chooses whether these payment journals are posted immediately or left as drafts for review. If accounting cannot be completed after a provider reports success, the collection remains successful and the accounting error is surfaced for reconciliation.

### Order placement activity

```mermaid
flowchart TD
  Start["POST /api/v1/orders"] --> Resolve["Resolve tenant and authorize"]
  Resolve --> Validate{"Lines and fulfillment valid?"}
  Validate -- no --> Reject["Return business validation error"]
  Validate -- yes --> Load["Load venue, menu items, ingredients"]
  Load --> Begin["Begin PostgreSQL transaction"]
  Begin --> Idempotency{"External order ID supplied?"}
  Idempotency -- yes --> Lock["Take transaction advisory lock and check duplicate"]
  Lock --> Existing{"Existing order?"}
  Existing -- yes --> CommitExisting["Commit and return existing order ID"]
  Existing -- no --> Stock
  Idempotency -- no --> Stock["Decrement each required ingredient atomically"]
  Stock --> StockOK{"All stock available?"}
  StockOK -- no --> Rollback["Rollback; return insufficient-stock error"]
  StockOK -- yes --> Table{"Dining table requested?"}
  Table -- yes --> Occupy["Atomically occupy available table"]
  Occupy --> TableOK{"Table update succeeded?"}
  TableOK -- no --> Rollback
  TableOK -- yes --> Persist
  Table -- no --> Persist["Allocate order number; snapshot lines/tax"]
  Persist --> Outbox["Write order and Order.Placed outbox event"]
  Outbox --> Save["SaveChanges and commit"]
  Save --> Success["Return order ID"]
```

`PlaceOrderAsync` explicitly wraps the inventory decrements, table update, order, line snapshots, stock movements, and outbox event in one database transaction. External-channel orders use an advisory transaction lock and a stable tenant/venue/channel/external-ID key before rechecking duplicates.

The order total is `subtotal + tax + tip - discount`. Tax is computed and rounded to two decimal places per line using the menu category's configured rate, falling back to the venue default; an unconfigured tax lookup follows `TaxService`'s documented 0%-with-logging path. Historical line price, name, tax and recipe snapshots preserve the sold item after catalog edits.

### Kitchen production and delivery handoff

```mermaid
stateDiagram-v2
  [*] --> New: order confirmed / ticket fired
  New --> InProgress: kitchen starts work
  InProgress --> Ready: dish finished
  Ready --> Bumped: handed to service or delivery
  New --> Voided: ticket or order cancelled
  InProgress --> Voided: ticket or order cancelled
  Ready --> Voided: manager correction
```

`OrdersController.UpdateStatus` creates station tickets in the same transaction that confirms an order. `KitchenController.UpdateTicketStatus` then locks the parent order and changes the ticket inside a transaction. The first started ticket advances the order to `Preparing`; the last ticket reaching `Ready` or `Bumped` advances it to `Ready`. For delivery fulfillment, that order transition creates the pending delivery record used by the delivery workflow.

Kitchen tickets display the `OrderLineItem.RecipeSnapshot` captured when the order was placed, so later menu recipe edits do not rewrite the prep plan. Inventory requirements and estimated cost are read-only planning values: the order transaction already decremented ingredient stock and wrote its `Sold` stock movements. Ticket transitions must not consume those ingredients again. Cancellation before any ticket is prepared follows the order cancellation path, which restores the recipe-snapshot quantities; cancellation after a ticket is ready/handed off is rejected to avoid restocking prepared food.

Separately, `kitchen_production_entries` stores operator-entered daily targets and actual cooked/ready/served/leftover counts, uniquely keyed by tenant, venue, date, and menu item. A database check prevents ready + served + leftover from exceeding cooked. `kitchen_manual_tickets` tracks additional prep tasks without an order link; these tasks deliberately do not advance order or delivery state and do not trigger recipe stock consumption. `kitchen_team_messages` retains attributed venue/ticket/order/manual-ticket handoff messages. These kitchen records use tenant RLS plus same-tenant/venue link checks. Kitchen inventory waste and corrections remain in `stock_movements` and update `InventoryItem.CurrentQuantity` through `InventoryService`; the kitchen endpoint wraps the adjustment and its ledger/outbox writes in one database transaction.

## Sequence diagrams

### Order placed and notification event dispatched

```mermaid
sequenceDiagram
  actor Staff
  participant API as OrdersController
  participant Svc as OrderService
  participant DB as PostgreSQL app_user
  participant Worker as OutboxDispatcherService
  participant Provider as Email/SMS/Webhook provider
  Staff->>API: POST /api/v1/orders
  API->>Svc: PlaceOrderAsync(request)
  Svc->>DB: Begin transaction; validate tenant/catalog
  Svc->>DB: Decrement stock and occupy table
  Svc->>DB: Insert order, line snapshots, outbox event
  Svc->>DB: Commit
  API-->>Staff: 200 { id }
  Worker->>DB: Poll pending outbox batch via app_worker
  Worker->>Provider: Deliver event (if configured)
  Provider-->>Worker: Delivery result
  Worker->>DB: Mark delivered or retry/dead-letter
```

### Payment initiation and settlement

```mermaid
sequenceDiagram
  actor Client
  participant API as PaymentsController
  participant Svc as PaymentService
  participant Gateway as IPaymentGateway adapter
  participant DB as PostgreSQL
  participant Poller as PaymentStatusPoller
  Client->>API: POST /payments/orders/{id}/initiate
  API->>Svc: InitiatePaymentAsync(orderId, splitId)
  Svc->>DB: Read tenant-owned order and pending payment
  Svc->>Gateway: CreatePaymentIntentAsync(amount, currency, tenant, order)
  Gateway-->>Svc: Provider intent/reference and status
  Svc->>DB: Save local Payment record
  Svc-->>API: paymentId, clientSecret/redirect, status
  API-->>Client: Payment initiation response
  Gateway->>API: Signed provider webhook
  API->>Svc: HandleWebhookAsync(payload, signature)
  Svc->>Gateway: Verify signature / normalize event
  Svc->>DB: Apply state transition and accounting effects
  Poller->>Svc: Refresh pending status every 25 seconds
  Svc->>Gateway: Fetch provider status
  Svc->>DB: Reconcile success/failure/timeout
```

### Journal reversal

```mermaid
sequenceDiagram
  actor Manager
  participant API as FinanceController
  participant Svc as FinanceService
  participant DB as PostgreSQL
  Manager->>API: Request journal reversal + idempotency key
  API->>Svc: ReverseJournalAsync(id, key, date, reason)
  Svc->>DB: Begin transaction; SELECT original FOR UPDATE
  Svc->>DB: Validate posted status, open period and completed bank statement
  Svc->>DB: Check key/hash and prior reversal
  Svc->>DB: Insert opposite debit/credit lines
  Svc->>DB: Post reversal and commit
  API-->>Manager: Success or conflict/validation error
```

### Accounting-period lifecycle

```mermaid
stateDiagram-v2
  [*] --> Open
  Open --> Closed: no draft journals in period
  Closed --> Locked
  Closed --> Open: authorized reopen + reason
  Locked --> Open: authorized reopen + reason
```

Periods are tenant-wide and may not overlap. Closing is rejected while draft journals remain in the date range. Reopening requires a non-empty reason of at most 500 characters; posting a journal requires an open period. See `FinanceService.CreatePeriodAsync`, `ClosePeriodAsync`, `LockPeriodAsync`, `ReopenPeriodAsync`, and `PostJournalAsync`.

## ACID and locking behavior

PostgreSQL is the transaction coordinator for local persistence. EF Core `SaveChangesAsync` provides a database transaction for its own set of changes; that does not make multiple external calls or multiple independent saves atomic unless the service explicitly opens a transaction.

Observed explicit transaction/locking patterns include:

- **Orders:** `OrderService.PlaceOrderAsync` uses `BeginTransactionAsync`; stock decrement uses guarded updates; optional table occupation is conditional; external order deduplication uses `pg_advisory_xact_lock`.
- **Finance:** journal posting and reversal lock the journal row with `SELECT ... FOR UPDATE`, validate accounting period and bank-reconciliation constraints, then commit state and lines together. Reversal checks a request hash/idempotency key and an existing reversal.
- **Inventory:** conditional quantity update prevents two concurrent sales from decrementing below available stock. See [`InventoryService`](../src/HospitalitySaaS.Application/Inventory/InventoryService.cs).
- **Hotel folios/night audit and settlement:** `HotelPmsService`, `HotelFolioService`, `HotelFolioSettlementService`, `HotelNightAuditService`, `HotelGuestProfileService`, and `HotelLedgerService` use explicit transactions and row locks in multi-record workflows.
- **Database isolation:** no repository-wide custom isolation level was identified; PostgreSQL default isolation applies unless a method specifies otherwise. Row locks/conditional updates provide workflow-specific serialization.

Do not infer that every controller action shares a request-wide transaction. A service performing one `SaveChangesAsync` often relies on EF's transaction for that call only.

### Critical application methods and invariants

| Method | Core validation and effects |
|---|---|
| `OrderService.PlaceOrderAsync(PlaceOrderRequest request, CancellationToken ct)` | Requires tenant context and non-empty lines; dine-in requires a table, delivery requires a street address, and external channel/order ID must be supplied together. Loads tenant/venue catalog, calculates line tax, decrements ingredients, occupies table, allocates order number, persists snapshots and an outbox event in one transaction. |
| `OrderService.UpdateStatusAsync(Guid orderId, OrderStatus newStatus, CancellationToken ct)` | Applies the forward transition map above; cancellation has kitchen-ticket and stock-restoration constraints. |
| `PaymentService.InitiatePaymentAsync(Guid orderId, Guid? orderSplitId, CancellationToken ct)` | Requires tenant, order and unpaid target; split must belong to order and remain unpaid; rejects an existing pending payment; obtains provider intent before saving the local payment record. |
| `PaymentService.HandleWebhookAsync(IPaymentGateway gateway, string payload, string signatureHeader, CancellationToken ct)` | Verifies provider signature before setting tenant context from webhook metadata; applies recognized payment events and emits payment outbox events. |
| `FinanceService.PostJournalAsync(Guid journalId, CancellationToken ct)` | Requires a draft journal, an open accounting period, at least two lines, equal non-zero debits/credits, active accounts in scope, and no conflicting completed bank reconciliation. Locks and posts atomically. |
| `FinanceService.ReverseJournalAsync(Guid journalId, Guid idempotencyKey, DateOnly reversalDate, string reason, CancellationToken ct)` | Requires a posted original, non-empty key, reason up to 500 characters and an open reversal period; creates opposite lines and posts the linked reversal under one transaction. |
| `PayrollService` run calculation/finalization | Captures immutable input/tax/deduction snapshots. Net pay is `GrossPay - EmployeeTaxes - EmployeeDeductions`; finalization requires its accrual prerequisites and uses optimistic version checks. `MarkPaidAsync` requires a finalized run and payment date; only a draft without a posted accrual journal may be voided. |

## Other state machines worth preserving

| Aggregate | States / transitions |
|---|---|
| Payroll run | `Draft -> Finalized -> Paid`; only a draft without a posted accrual journal can be voided (`Draft -> Voided`). |
| Payroll filing batch | `Draft -> Ready -> Submitted -> Accepted/Rejected`; exact permitted transitions are enforced by `PayrollService`. |
| Purchase order | A submitted order can be received once; any not-yet-received order can be cancelled. Receiving requires lines with positive ordered quantity and no prior receipt, locks the PO and inventory rows, updates stock movements, and can create a draft AP invoice under `AutoDraftAp`. |
| Reservation | `Requested -> Confirmed -> Seated -> Completed`; `Requested/Confirmed -> Cancelled`, `Confirmed -> NoShow`. |
| Delivery | `Pending -> Assigned/Failed`, `Assigned -> InTransit/Failed`, `InTransit -> Delivered/Failed`, `Failed -> Pending` (retry). |
| Gift card | `Active -> Depleted` or `Voided`; redemption/void operations are recorded as transactions. |
| Platform/tenant subscription | Status and renewal fields are managed separately from the purchased plan; check `PlatformSubscriptionService` before changing lifecycle or billing semantics. |

Enum definitions are in the relevant files under [`src/HospitalitySaaS.Domain/Entities/`](../src/HospitalitySaaS.Domain/Entities/); service methods define the actual allowed transition graph.

## Failure handling, retries and idempotency

### Outbox

- `AppDbContext` writes outbox records in the same commit as the triggering domain change, preventing the classic “business write committed, event lost” gap.
- `OutboxDispatcherService` polls batches of up to 50 pending PostgreSQL rows every 5 seconds and dispatches email, SMS, push, and webhook work through configured sender adapters.
- Delivery is **at least once**, not exactly once. A crash after provider acceptance but before marking the record delivered can cause a repeat; handlers/providers should use event identifiers or idempotent operations where supported.
- Failures are retried and eventually marked dead-lettered with delivery/error metadata. The outbox is a database table, not a separately operated dead-letter queue or broker.

### Payments

- Webhooks must be signature-verified. Stripe's platform-wide webhook is intentionally anonymous to ASP.NET bearer auth because the provider cannot hold a tenant JWT; provider signature and metadata identify the payment/tenant.
- Pending local records are reconciled via provider status APIs; unresolved transactions time out after 10 minutes and can be manually reconciled.
- Gateway/network success and local database persistence can diverge temporarily. Use the provider reference, payment record, webhook history/logs and poller outcome when diagnosing.

### Idempotency

- External orders: tenant/venue/channel/external order identity is rechecked under a transaction advisory lock.
- Journal reversal: a required non-empty idempotency key is stored with a hash of the request; reusing the key with a different request conflicts. A unique constraint and row lock protect concurrent requests.
- Payment initiation rejects an existing pending payment for the same order/split.
- Storefront channel inbound order mapping and database uniqueness constraints provide deduplication at the ingestion boundary; inspect the relevant migration before changing key semantics.

### Operations and scaling cautions

- `PaymentStatusPoller` keeps fairness offsets in process memory. No distributed leader lease or durable cursor is shown; running multiple API replicas should be tested for duplicate provider polling and concurrent renewal behavior.
- Outbox workers also run inside the API deployment. The inspected batch query does not claim rows with `FOR UPDATE SKIP LOCKED` or a durable lease; concurrent API replicas could select the same pending event. Confirm deployment concurrency and provider idempotency before horizontally scaling; do not treat in-process scheduling as a globally coordinated queue.
- Database backups, restore drills, migration approval, worker monitoring, alerting on dead-lettered events, and reconciliation procedures are deployment/operations requirements not supplied by Compose.
- The code uses retry/error logging at provider and hosted-worker boundaries. Verify the exact adapter's retry policy before assuming network retries, exponential backoff, or guaranteed delivery.

