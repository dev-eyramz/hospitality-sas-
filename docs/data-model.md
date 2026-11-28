# Data model and tenant isolation

## Persistence overview

PostgreSQL 16 is the only declared primary database. The API uses EF Core/Npgsql with snake-case naming and PostgreSQL-specific SQL where atomic behavior requires it. Schema is maintained by 120 forward migration files in [`db/migrations/`](../db/migrations/) and applied by [`db/migrate.sh`](../db/migrate.sh). Seed data is in [`db/seed/`](../db/seed/). The migration log is `schema_migrations`.

There is no declared Redis, document database, or external broker. The database stores both business records and the durable outbox. Uploaded binaries are handled by `IFileStorage` (S3 adapter in Infrastructure); local/test behavior depends on configuration.

## Tenant isolation and database access

1. `TenantResolutionMiddleware` resolves an active tenant from the request host/subdomain or the local lookup header.
2. `AuthContextMiddleware` validates the token tenant claim against the resolved tenant and attributes the actor.
3. `TenantSessionCommandInterceptor` applies transaction-local tenant/audit session settings on database commands.
4. `AppDbContext` uses tenant-aware query filters and the `app_user` database role; RLS policies are a second enforcement layer.
5. A separate `OutboxDbContext` uses the `app_worker` role for cross-tenant outbox delivery, with narrower explicit grants and a separate code path.
6. Platform-admin records use platform scope and separate authorization; they are not made tenant records merely to reuse tenant RLS.

`IMustHaveTenant` is the model marker. Some global/identity records deliberately do not implement it (for example platform admins, global notification templates, and audit records whose attribution model is separate). Before introducing a table, check both entity registration and the corresponding migration's RLS policy/role grants.

## ERD — tenant hospitality, ordering, finance and hotel

The diagram displays principal keys and relationships. Database field types are representative of the mapped PostgreSQL types (`uuid`, `text`, `numeric`, `date`, `timestamptz`, `jsonb`, `boolean`); consult the migration DDL for exact nullability, indexes, check constraints, and additional columns.

```mermaid
erDiagram
  TENANTS {
    uuid id PK
    text name
    text subdomain
    text status
  }
  VENUES {
    uuid id PK
    uuid tenant_id FK
    text name
    text currency_code
  }
  STAFF_MEMBERS {
    uuid id PK
    uuid tenant_id FK
    uuid venue_id FK
    text employment_status
  }
  MENU_ITEMS {
    uuid id PK
    uuid tenant_id FK
    uuid venue_id FK
    numeric price
  }
  INVENTORY_ITEMS {
    uuid id PK
    uuid tenant_id FK
    uuid venue_id FK
    numeric quantity_on_hand
  }
  MENU_ITEM_INGREDIENTS {
    uuid id PK
    uuid menu_item_id FK
    uuid inventory_item_id FK
    numeric quantity_required
  }
  ORDERS {
    uuid id PK
    uuid tenant_id FK
    uuid venue_id FK
    text status
    numeric total
  }
  ORDER_LINE_ITEMS {
    uuid id PK
    uuid order_id FK
    uuid menu_item_id FK
    numeric line_total
    jsonb recipe_snapshot
  }
  PAYMENTS {
    uuid id PK
    uuid tenant_id FK
    uuid order_id FK
    text status
    numeric amount
  }
  ACCOUNTING_PERIODS {
    uuid id PK
    uuid tenant_id FK
    date period_start
    date period_end
    text status
  }
  CHART_OF_ACCOUNTS {
    uuid id PK
    uuid tenant_id FK
    uuid venue_id
    text account_code
  }
  JOURNAL_ENTRIES {
    uuid id PK
    uuid tenant_id FK
    uuid venue_id FK
    text status
    date journal_date
  }
  JOURNAL_LINES {
    uuid id PK
    uuid journal_entry_id FK
    uuid account_id FK
    numeric debit
    numeric credit
  }
  ROOMS {
    uuid id PK
    uuid tenant_id FK
    uuid room_type_id FK
    text status
  }
  HOTEL_GUESTS {
    uuid id PK
    uuid tenant_id FK
    text name
  }
  HOTEL_RESERVATIONS {
    uuid id PK
    uuid tenant_id FK
    uuid room_id FK
    uuid guest_id FK
    text status
    date check_in
    date check_out
  }
  GUEST_FOLIOS {
    uuid id PK
    uuid tenant_id FK
    uuid reservation_id FK
    text status
  }
  FOLIO_CHARGES {
    uuid id PK
    uuid folio_id FK
    numeric amount
  }
  FOLIO_PAYMENTS {
    uuid id PK
    uuid folio_id FK
    numeric amount
  }
  TENANTS ||--o{ VENUES : owns
  TENANTS ||--o{ STAFF_MEMBERS : employs
  VENUES ||--o{ STAFF_MEMBERS : assigns
  VENUES ||--o{ MENU_ITEMS : offers
  VENUES ||--o{ INVENTORY_ITEMS : stocks
  MENU_ITEMS ||--o{ MENU_ITEM_INGREDIENTS : recipe
  INVENTORY_ITEMS ||--o{ MENU_ITEM_INGREDIENTS : consumed_by
  VENUES ||--o{ ORDERS : receives
  ORDERS ||--|{ ORDER_LINE_ITEMS : contains
  MENU_ITEMS ||--o{ ORDER_LINE_ITEMS : referenced_by
  ORDERS ||--o{ PAYMENTS : paid_by
  TENANTS ||--o{ ACCOUNTING_PERIODS : configures
  TENANTS ||--o{ CHART_OF_ACCOUNTS : defines
  JOURNAL_ENTRIES ||--|{ JOURNAL_LINES : contains
  CHART_OF_ACCOUNTS ||--o{ JOURNAL_LINES : posts_to
  TENANTS ||--o{ ROOMS : operates
  ROOMS ||--o{ HOTEL_RESERVATIONS : booked_for
  HOTEL_GUESTS ||--o{ HOTEL_RESERVATIONS : books
  HOTEL_RESERVATIONS ||--o{ GUEST_FOLIOS : opens
  GUEST_FOLIOS ||--o{ FOLIO_CHARGES : accrues
  GUEST_FOLIOS ||--o{ FOLIO_PAYMENTS : settles
```

## ERD — platform, storefront, payroll and meal booking

```mermaid
erDiagram
  TENANTS {
    uuid id PK
    text name
    text subdomain
  }
  USER_ACCOUNTS {
    uuid id PK
    uuid tenant_id FK
    text email
    text role
  }
  CUSTOMER_ACCOUNTS {
    uuid id PK
    uuid tenant_id FK
    text email
    text status
  }
  RESERVATIONS {
    uuid id PK
    uuid tenant_id FK
    uuid venue_id FK
    uuid customer_account_id FK "nullable storefront owner"
    int party_size
    timestamptz reservation_time
    text status
  }
  CUSTOMER_RECURRING_ORDER_TEMPLATES {
    uuid id PK
    uuid tenant_id FK
    uuid customer_account_id FK
    jsonb lines
  }
  PLATFORM_SUBSCRIPTION_PLANS {
    uuid id PK
    text name
    text status
  }
  TENANT_SUBSCRIPTIONS {
    uuid id PK
    uuid tenant_id FK
    uuid plan_id FK
    text status
  }
  PAYROLL_RUNS {
    uuid id PK
    uuid tenant_id FK
    text status
    date period_start
    date period_end
  }
  PAYROLL_LINE_ITEMS {
    uuid id PK
    uuid payroll_run_id FK
    uuid staff_member_id FK
    numeric gross_pay
    numeric net_pay
  }
  PAYROLL_PAYSLIPS {
    uuid id PK
    uuid tenant_id FK
    uuid payroll_run_id FK
    uuid staff_member_id FK
  }
  CONTRACT_ENTITIES {
    uuid id PK
    uuid tenant_id FK
    text name
    text billing_mode
  }
  ENTITY_MEMBERS {
    uuid id PK
    uuid tenant_id FK
    uuid contract_entity_id FK
    text external_id
  }
  MEAL_PLAN_SCHEDULES {
    uuid id PK
    uuid tenant_id FK
    uuid contract_entity_id FK
    date service_date
  }
  MEAL_ORDERS {
    uuid id PK
    uuid tenant_id FK
    uuid contract_entity_id FK
    uuid member_id FK
    text status
    date meal_date
  }
  TENANTS ||--o{ USER_ACCOUNTS : has
  TENANTS ||--o{ CUSTOMER_ACCOUNTS : serves
  CUSTOMER_ACCOUNTS o|--o{ RESERVATIONS : requests
  CUSTOMER_ACCOUNTS ||--o{ CUSTOMER_RECURRING_ORDER_TEMPLATES : saves
  PLATFORM_SUBSCRIPTION_PLANS ||--o{ TENANT_SUBSCRIPTIONS : selected_by
  TENANTS ||--o{ TENANT_SUBSCRIPTIONS : billed_as
  PAYROLL_RUNS ||--|{ PAYROLL_LINE_ITEMS : calculates
  PAYROLL_RUNS ||--o{ PAYROLL_PAYSLIPS : publishes
  TENANTS ||--o{ CONTRACT_ENTITIES : contracts
  CONTRACT_ENTITIES ||--o{ ENTITY_MEMBERS : enrolls
  CONTRACT_ENTITIES ||--o{ MEAL_PLAN_SCHEDULES : offers
  CONTRACT_ENTITIES ||--o{ MEAL_ORDERS : receives
  ENTITY_MEMBERS ||--o{ MEAL_ORDERS : places
```

## Table inventory

The following table names are extracted from `CREATE TABLE` statements in the checked-in migration scripts. Subsequent `ALTER TABLE` statements may add fields and constraints; use the full ordered migration chain for the final shape.

| Domain | Tables |
|---|---|
| Tenant and identity | `tenants`, `venues`, `user_accounts`, `user_account_job_roles`, `tenant_custom_job_roles`, `tenant_job_role_permissions`, `refresh_tokens`, `password_reset_tokens`, `email_verification_tokens`, `api_keys`, `user_mfa_credentials`, `user_mfa_backup_codes`, `mfa_login_challenges`, `oauth_accounts`, `oauth_login_states`, `audit_logs` |
| Catalog and POS | `menu_categories`, `menu_items`, `menu_item_ingredients`, `orders`, `order_line_items`, `order_number_counters`, `order_splits`, `order_split_line_allocations`, `dining_tables`, `dining_sections`, `table_combinations`, `table_combination_members`, `server_section_assignments`, `reservations`, `waitlist_entries`, `kitchen_stations`, `kitchen_tickets`, `kitchen_ticket_line_items`, `tax_rates`, `promotions`, `promotion_redemptions`, `payments` |
| Inventory and suppliers | `inventory_categories`, `inventory_items`, `inventory_counts`, `inventory_count_lines`, `stock_movements`, `suppliers`, `purchase_orders`, `purchase_order_lines` |
| Delivery and customer relations | `deliveries`, `delivery_rider_accounts`, `delivery_rider_tenant_links`, `delivery_rider_notifications`, `customers`, `customer_feedback`, `loyalty_programs`, `loyalty_accounts`, `loyalty_transactions`, `gift_cards`, `gift_card_transactions`, `saved_reports` |
| Finance and currency | `iso_currencies`, `country_currency_reference`, `tenant_finance_settings`, `tenant_exchange_rates`, `accounting_periods`, `chart_of_accounts`, `journal_entries`, `journal_lines`, `ar_invoices`, `ar_receipts`, `ap_invoices`, `ap_payments`, `bank_accounts`, `bank_transactions`, `bank_reconciliations`, `tenant_payment_accounts`, `tenant_payment_beneficiaries`, `tenant_payment_account_mappings`, `tenant_payment_gateway_configs`, `tenant_payment_settlements`, `tenant_payment_payouts`, `tenant_account_transfers` |
| Hotel/PMS | `room_types`, `rooms`, `hotel_guests`, `hotel_corporate_accounts`, `hotel_reservation_groups`, `hotel_reservations`, `guest_folios`, `hotel_folio_windows`, `hotel_folio_transfers`, `hotel_folio_refunds`, `hotel_folio_deposit_applications`, `hotel_folio_adjustment_requests`, `hotel_folio_settlements`, `folio_charges`, `folio_payments`, `night_audits`, `hotel_rate_plans`, `hotel_seasonal_rates`, `hotel_charge_codes`, `hotel_charge_rules`, `housekeeping_tasks` |
| Payroll and HR | `staff_roles`, `staff_members`, `staff_compensation`, `operational_shifts`, `shift_assignments`, `shift_swap_requests`, `time_clock_entries`, `time_off_requests`, `tenant_pay_period_config`, `tenant_payroll_settings`, `payroll_jurisdictions`, `staff_payroll_profiles`, `payroll_deduction_types`, `staff_deduction_assignments`, `payroll_runs`, `payroll_line_items`, `payroll_payslips`, `payroll_filing_batches`, `payroll_account_mappings` |
| Meal booking | `contract_entities`, `contract_meal_plans`, `entity_members`, `member_preferences`, `meal_plan_schedules`, `meal_orders`, `credit_ledger`, `entity_access_links`, `entity_invoices`, `entity_invoice_meal_orders`, `invoice_line_items` |
| Storefront | `customer_accounts`, `customer_account_documents`, `customer_refresh_tokens`, `customer_auth_tokens`, `customer_recurring_order_templates`, `team_member_invites`, `customer_registration_files`, `storefront_settings`, `storefront_channel_connections`, `storefront_channel_change_reviews`, `storefront_channel_item_mappings`, `storefront_channel_inbound_orders` |
| Platform billing and configuration | `platform_admins`, `platform_admin_refresh_tokens`, `tenant_feature_flags`, `tenant_integration_configs`, `platform_subscription_plans`, `tenant_subscriptions`, `platform_subscription_invoices`, `platform_subscription_invoice_lines`, `platform_billing_config`, `platform_settlement_config`, `platform_payment_payouts`, `platform_account_transfers`, `platform_modules`, `platform_bundles`, `platform_plan_bundles`, `platform_bundle_modules`, `platform_plan_module_entitlements`, `tenant_module_subscriptions`, `tenant_module_addon_requests`, `platform_usage_meter_definitions`, `tenant_usage_records`, `tenant_usage_period_aggregates` |
| Messaging, files and integrations | `outbox_events`, `notification_templates`, `notification_preferences`, `in_app_notifications`, `push_device_tokens`, `push_delivery_attempts`, `customer_message_campaigns`, `customer_message_deliveries`, `webhook_subscriptions`, `webhook_delivery_attempts`, `file_uploads` |

Some migration-created utility tables and future schema additions may not map one-to-one to a Domain entity. Search the migrations and `AppDbContext` before assuming all tables are EF entities.
Migration `122_storefront_reservations.sql` adds the nullable `reservations.customer_account_id` ownership link for customer-created storefront requests.

## Domain type catalogue

These are the primary entity, enum, record, and interface definitions in `HospitalitySaaS.Domain/Entities`. Property types/defaults and navigation properties are documented in the linked source; the diagrams above intentionally show only the most useful cross-module fields.

| Source file | Types defined |
|---|---|
| [`Entities.cs`](../src/HospitalitySaaS.Domain/Entities/Entities.cs) | `IMustHaveTenant`, `Tenant`, `VenueType`, `Venue`, `FunctionalGroup`, `StaffRole`, `EmploymentStatus`, `EmploymentType`, `StaffMember`, `OperationalShift`, `AssignmentStatus`, `ShiftAssignment`, `SwapRequestStatus`, `ShiftSwapRequest`, `TimeClockEntry`, `TimeOffStatus`, `TimeOffRequest`, `OutboxEvent` |
| [`AuthEntities.cs`](../src/HospitalitySaaS.Domain/Entities/AuthEntities.cs) | `UserRole`, `TenantJobRole`, `UserAccount`, `UserAccountJobRole`, `TenantCustomJobRole`, `TenantJobRolePermission`, `ApiKey`, `RefreshToken`, `PasswordResetToken`, `EmailVerificationToken` |
| [`MfaAndOAuthEntities.cs`](../src/HospitalitySaaS.Domain/Entities/MfaAndOAuthEntities.cs) | `MfaMethod`, `UserMfaCredential`, `UserMfaBackupCode`, `MfaLoginChallenge`, `OAuthProviderName`, `OAuthAccount`, `OAuthLoginState` |
| [`OrderingEntities.cs`](../src/HospitalitySaaS.Domain/Entities/OrderingEntities.cs) | `StockUnit`, `InventoryItem`, `InventoryCount`, `InventoryCountLine`, `InventoryCategory`, `MenuCategory`, `StockMovementType`, `StockMovement`, `MenuItem`, `MenuItemIngredient`, `TableStatus`, `DiningTable`, `DiningSection`, `ServerSectionAssignment`, `TableCombination`, `TableCombinationMember`, `PromotionDiscountType`, `Promotion`, `PromotionRedemption`, `FulfillmentType`, `OrderChannel`, `OrderStatus`, `PaymentStatus`, `Order`, `OrderLineItem` |
| [`KitchenEntities.cs`](../src/HospitalitySaaS.Domain/Entities/KitchenEntities.cs) | `KitchenStation`, `KitchenTicketStatus`, `KitchenTicket`, `KitchenTicketLineItem` |
| [`OrderSplitEntities.cs`](../src/HospitalitySaaS.Domain/Entities/OrderSplitEntities.cs) | `SplitPaymentStatus`, `OrderSplit`, `OrderSplitLineAllocation` |
| [`PaymentEntities.cs`](../src/HospitalitySaaS.Domain/Entities/PaymentEntities.cs) | `PaymentRecordStatus`, `Payment` |
| [`TaxAndReservationEntities.cs`](../src/HospitalitySaaS.Domain/Entities/TaxAndReservationEntities.cs) | `TaxRate`, `ReservationStatus`, `Reservation`, `WaitlistStatus`, `WaitlistEntry`, `ReportType`, `SavedReport` |
| [`CrmAndLoyaltyEntities.cs`](../src/HospitalitySaaS.Domain/Entities/CrmAndLoyaltyEntities.cs) | `Customer`, `CustomerFeedback`, `LoyaltyProgram`, `LoyaltyAccount`, `LoyaltyTransactionType`, `LoyaltyTransaction`, `GiftCardStatus`, `GiftCard`, `GiftCardTransactionType`, `GiftCardTransaction`, `Supplier`, `PurchaseOrderStatus`, `PurchaseOrder`, `PurchaseOrderLine`, `DeliveryStatus`, `Delivery` |
| [`AccountingAndHotelEntities.cs`](../src/HospitalitySaaS.Domain/Entities/AccountingAndHotelEntities.cs) | `IsoCurrency`, `TenantFinanceSettings`, `TenantExchangeRate`, `AccountingPeriod`, `ChartOfAccount`, `JournalEntry`, `JournalLine`, `ArInvoice`, `ApInvoice`, `ArReceipt`, `ApPayment`, `BankAccount`, `BankTransaction`, `BankReconciliation`, `RoomType`, `HotelRoom`, `HotelGuest`, `HotelCorporateAccount`, `HotelReservationGroup`, `HotelReservation`, `GuestFolio`, `HotelFolioWindow`, `HotelFolioTransfer`, `HotelFolioRefund`, `HotelFolioDepositApplication`, `HotelFolioAdjustmentRequest`, `HotelFolioSettlement`, `FolioCharge`, `FolioPayment`, `HotelNightAudit`, `HotelRatePlan`, `HotelSeasonalRate`, `HotelChargeCategory`, `HotelChargeRuleType`, `HotelChargeCalculationType`, `HotelChargeCalculationBasis`, `HotelChargeCode`, `HotelChargeRule`, `HousekeepingTask` |
| [`PayrollEntities.cs`](../src/HospitalitySaaS.Domain/Entities/PayrollEntities.cs) | `PayType`, `StaffCompensation`, `PayPeriodType`, `TenantPayPeriodConfig`, `PayrollRunStatus`, `PayrollRun`, `PayrollLineItem`, `TenantPayrollSettings`, `PayrollTaxResidency`, `PayrollTaxCategory`, `PayrollJurisdictionStatus`, `PayrollDeductionCalculationType`, `PayrollDeductionBasis`, `PayrollFilingBatchStatus`, `PayrollJurisdiction`, `StaffPayrollProfile`, `PayrollDeductionType`, `StaffDeductionAssignment`, `PayrollPayslip`, `PayrollFilingBatch`, `PayrollAccountMapping` |
| [`MealBookingEntities.cs`](../src/HospitalitySaaS.Domain/Entities/MealBookingEntities.cs) | `ContractEntityType`, `BillingMode`, `AllowancePeriod`, `ContractEntity`, `ContractMealPlan`, `EntityMember`, `MemberPreferences`, `MealPlanSchedule`, `ScheduleMenuItem`, `MealOrder`, `CreditLedgerEntry`, `EntityInvoiceMealOrder`, `EntityAccessLink`, `EntityInvoice`, `InvoiceLineItem` |
| [`StorefrontEntities.cs`](../src/HospitalitySaaS.Domain/Entities/StorefrontEntities.cs) | `CustomerEntityType`, `CustomerTeamKind`, `CustomerAccountStatus`, `CustomerAccount`, `CustomerAccountDocument`, `CustomerRefreshToken`, `RecurringOrderTemplateLine`, `CustomerRecurringOrderTemplate`, `TeamMemberInvite`, `CustomerAuthToken`, `CustomerRegistrationFile`, `StorefrontSettings` |
| [`StorefrontChannelEntities.cs`](../src/HospitalitySaaS.Domain/Entities/StorefrontChannelEntities.cs) | `StorefrontChannelConnection`, `StorefrontChannelChangeReview`, `StorefrontChannelItemMapping`, `StorefrontChannelInboundOrder` |
| [`PlatformAdminEntities.cs`](../src/HospitalitySaaS.Domain/Entities/PlatformAdminEntities.cs) | `PlatformAdmin`, `PlatformAdminRefreshToken`, `TenantFeatureFlag`, `PaymentGatewayProvider`, `TenantPaymentGatewayConfig`, `TenantIntegrationConfig`, `PlatformSubscriptionPlan`, `TenantSubscription`, `PlatformSubscriptionInvoice`, `PlatformBillingConfig`, `PlatformSettlementConfig`, `TenantPaymentAccount`, `TenantPaymentBeneficiary`, `TenantPaymentAccountMapping`, `TenantPaymentSettlement`, `PlatformPaymentPayout`, `PlatformAccountTransfer`, `TenantPaymentPayout`, `TenantAccountTransfer`, `PlatformModule`, `PlatformBundle`, `PlatformPlanBundle`, `PlatformBundleModule`, `PlatformPlanModuleEntitlement`, `TenantModuleSubscription`, `TenantModuleAddonRequest`, `PlatformUsageMeterDefinition`, `TenantUsageRecord`, `TenantUsagePeriodAggregate`, `PlatformSubscriptionInvoiceLine` |
| [`NotificationEntities.cs`](../src/HospitalitySaaS.Domain/Entities/NotificationEntities.cs) | `DevicePlatform`, `PushProvider`, `NotificationChannel`, `PushDeviceToken`, `NotificationTemplate`, `NotificationPreference`, `InAppNotification`, `PushDeliveryAttempt`, `CustomerMessageCampaign`, `CustomerMessageDelivery`, `CustomerMessageContactState` |
| [`WebhookEntities.cs`](../src/HospitalitySaaS.Domain/Entities/WebhookEntities.cs) | `WebhookSubscription`, `WebhookDeliveryAttempt` |
| [`DeliveryRiderEntities.cs`](../src/HospitalitySaaS.Domain/Entities/DeliveryRiderEntities.cs) | `RiderTenantLinkStatus`, `DeliveryRiderAccount`, `DeliveryRiderTenantLink`, `DeliveryRiderNotification` |
| [`FileUploadEntity.cs`](../src/HospitalitySaaS.Domain/Entities/FileUploadEntity.cs) | `FileUpload` |
| [`AuditLogEntity.cs`](../src/HospitalitySaaS.Domain/Entities/AuditLogEntity.cs) | `AuditLog` |

## Key domain source files

| Domain | Entity source |
|---|---|
| Tenant, venue, staff, shifts, time and outbox | [`Entities.cs`](../src/HospitalitySaaS.Domain/Entities/Entities.cs) |
| Authentication, user roles, API keys | [`AuthEntities.cs`](../src/HospitalitySaaS.Domain/Entities/AuthEntities.cs) |
| Catalog, inventory, orders and tables | [`OrderingEntities.cs`](../src/HospitalitySaaS.Domain/Entities/OrderingEntities.cs) |
| Payments and splits | [`PaymentEntities.cs`](../src/HospitalitySaaS.Domain/Entities/PaymentEntities.cs), [`OrderSplitEntities.cs`](../src/HospitalitySaaS.Domain/Entities/OrderSplitEntities.cs) |
| Finance and PMS | [`AccountingAndHotelEntities.cs`](../src/HospitalitySaaS.Domain/Entities/AccountingAndHotelEntities.cs) |
| Payroll | [`PayrollEntities.cs`](../src/HospitalitySaaS.Domain/Entities/PayrollEntities.cs) |
| Meal booking | [`MealBookingEntities.cs`](../src/HospitalitySaaS.Domain/Entities/MealBookingEntities.cs) |
| Customer storefront and channels | [`StorefrontEntities.cs`](../src/HospitalitySaaS.Domain/Entities/StorefrontEntities.cs), [`StorefrontChannelEntities.cs`](../src/HospitalitySaaS.Domain/Entities/StorefrontChannelEntities.cs) |
| Platform administration and billing | [`PlatformAdminEntities.cs`](../src/HospitalitySaaS.Domain/Entities/PlatformAdminEntities.cs) |
| Campaigns and notifications | [`NotificationEntities.cs`](../src/HospitalitySaaS.Domain/Entities/NotificationEntities.cs) |

