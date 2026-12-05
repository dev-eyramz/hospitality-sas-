using System.Linq.Expressions;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace HospitalitySaaS.Infrastructure.Persistence;

public class AppDbContext : DbContext
{
    private readonly ITenantContext _tenantContext;
    private readonly TenantSessionCommandInterceptor? _sessionInterceptor;

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        ITenantContext tenantContext,
        TenantSessionCommandInterceptor? sessionInterceptor = null)
        : base(options)
    {
        _tenantContext = tenantContext;
        _sessionInterceptor = sessionInterceptor;
    }

    public override int SaveChanges() => SaveChanges(true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (!RequiresTenantSession())
            return base.SaveChanges(acceptAllChangesOnSuccess);

        using var transaction = Database.CurrentTransaction is null
            ? Database.BeginTransaction()
            : null;

        try
        {
            _sessionInterceptor!.SetLocalSessionVariables(Database.GetDbConnection());
            _sessionInterceptor.SkipPrependForNextCommand();
            var result = base.SaveChanges(acceptAllChangesOnSuccess);
            transaction?.Commit();
            return result;
        }
        catch
        {
            transaction?.Rollback();
            throw;
        }
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        if (!RequiresTenantSession())
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        await using var transaction = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;

        try
        {
            await _sessionInterceptor!.SetLocalSessionVariablesAsync(Database.GetDbConnection(), cancellationToken);
            _sessionInterceptor.SkipPrependForNextCommand();
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            if (transaction is not null)
                await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private bool RequiresTenantSession() =>
        _tenantContext.TenantId is not null
        && _sessionInterceptor is not null
        && ChangeTracker.HasChanges();

    public Guid CurrentTenantId => _tenantContext.TenantId ?? Guid.Empty;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Venue> Venues => Set<Venue>();
    public DbSet<StaffRole> StaffRoles => Set<StaffRole>();
    public DbSet<StaffMember> StaffMembers => Set<StaffMember>();
    public DbSet<TenantOperationalRole> TenantOperationalRoles => Set<TenantOperationalRole>();
    public DbSet<StaffOperationalRole> StaffOperationalRoles => Set<StaffOperationalRole>();
    public DbSet<OperationalShift> OperationalShifts => Set<OperationalShift>();
    public DbSet<ShiftAssignment> ShiftAssignments => Set<ShiftAssignment>();
    public DbSet<ShiftSwapRequest> ShiftSwapRequests => Set<ShiftSwapRequest>();
    public DbSet<TimeClockEntry> TimeClockEntries => Set<TimeClockEntry>();
    public DbSet<TimeOffRequest> TimeOffRequests => Set<TimeOffRequest>();
    public DbSet<UserAccount> UserAccounts => Set<UserAccount>();
    public DbSet<TenantCustomJobRole> TenantCustomJobRoles => Set<TenantCustomJobRole>();
    public DbSet<TenantJobRolePermission> TenantJobRolePermissions => Set<TenantJobRolePermission>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<EmailVerificationToken> EmailVerificationTokens => Set<EmailVerificationToken>();
    public DbSet<FileUpload> FileUploads => Set<FileUpload>();
    public DbSet<StaffCompensation> StaffCompensations => Set<StaffCompensation>();
    public DbSet<TenantPayPeriodConfig> TenantPayPeriodConfigs => Set<TenantPayPeriodConfig>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<PayrollLineItem> PayrollLineItems => Set<PayrollLineItem>();
    public DbSet<TenantPayrollSettings> PayrollSettings => Set<TenantPayrollSettings>();
    public DbSet<PayrollJurisdiction> PayrollJurisdictions => Set<PayrollJurisdiction>();
    public DbSet<StaffPayrollProfile> StaffPayrollProfiles => Set<StaffPayrollProfile>();
    public DbSet<PayrollDeductionType> PayrollDeductionTypes => Set<PayrollDeductionType>();
    public DbSet<StaffDeductionAssignment> StaffDeductionAssignments => Set<StaffDeductionAssignment>();
    public DbSet<PayrollPayslip> PayrollPayslips => Set<PayrollPayslip>();
    public DbSet<PayrollFilingBatch> PayrollFilingBatches => Set<PayrollFilingBatch>();
    public DbSet<PayrollAccountMapping> PayrollAccountMappings => Set<PayrollAccountMapping>();
    public DbSet<TenantPaymentAccountMapping> TenantPaymentAccountMappings => Set<TenantPaymentAccountMapping>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<TaxRate> TaxRates => Set<TaxRate>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();
    public DbSet<TenantBookingPaymentSettings> TenantBookingPaymentSettings => Set<TenantBookingPaymentSettings>();
    public DbSet<ReservationServicePackage> ReservationServicePackages => Set<ReservationServicePackage>();
    public DbSet<ReservationServicePackageItem> ReservationServicePackageItems => Set<ReservationServicePackageItem>();
    public DbSet<BookingPaymentAttempt> BookingPaymentAttempts => Set<BookingPaymentAttempt>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<InventoryCategory> InventoryCategories => Set<InventoryCategory>();
    public DbSet<InventoryCount> InventoryCounts => Set<InventoryCount>();
    public DbSet<InventoryCountLine> InventoryCountLines => Set<InventoryCountLine>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<MenuCategory> MenuCategories => Set<MenuCategory>();
    public DbSet<MenuItemIngredient> MenuItemIngredients => Set<MenuItemIngredient>();
    public DbSet<DiningTable> DiningTables => Set<DiningTable>();
    public DbSet<DiningSection> DiningSections => Set<DiningSection>();
    public DbSet<ServerSectionAssignment> ServerSectionAssignments => Set<ServerSectionAssignment>();
    public DbSet<TableCombination> TableCombinations => Set<TableCombination>();
    public DbSet<TableCombinationMember> TableCombinationMembers => Set<TableCombinationMember>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<PromotionRedemption> PromotionRedemptions => Set<PromotionRedemption>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLineItem> OrderLineItems => Set<OrderLineItem>();
    public DbSet<OrderSplit> OrderSplits => Set<OrderSplit>();
    public DbSet<OrderSplitLineAllocation> OrderSplitLineAllocations => Set<OrderSplitLineAllocation>();
    public DbSet<KitchenStation> KitchenStations => Set<KitchenStation>();
    public DbSet<KitchenTicket> KitchenTickets => Set<KitchenTicket>();
    public DbSet<KitchenTicketLineItem> KitchenTicketLineItems => Set<KitchenTicketLineItem>();
    public DbSet<KitchenProductionEntry> KitchenProductionEntries => Set<KitchenProductionEntry>();
    public DbSet<KitchenManualTicket> KitchenManualTickets => Set<KitchenManualTicket>();
    public DbSet<KitchenTeamMessage> KitchenTeamMessages => Set<KitchenTeamMessage>();
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerFeedback> CustomerFeedbacks => Set<CustomerFeedback>();
    public DbSet<LoyaltyProgram> LoyaltyPrograms => Set<LoyaltyProgram>();
    public DbSet<LoyaltyAccount> LoyaltyAccounts => Set<LoyaltyAccount>();
    public DbSet<LoyaltyTransaction> LoyaltyTransactions => Set<LoyaltyTransaction>();
    public DbSet<GiftCard> GiftCards => Set<GiftCard>();
    public DbSet<GiftCardTransaction> GiftCardTransactions => Set<GiftCardTransaction>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<DeliveryRiderAccount> DeliveryRiderAccounts => Set<DeliveryRiderAccount>();
    public DbSet<DeliveryRiderTenantLink> DeliveryRiderTenantLinks => Set<DeliveryRiderTenantLink>();
    public DbSet<DeliveryRiderNotification> DeliveryRiderNotifications => Set<DeliveryRiderNotification>();
    public DbSet<SavedReport> SavedReports => Set<SavedReport>();
    public DbSet<PlatformAdmin> PlatformAdmins => Set<PlatformAdmin>();
    public DbSet<PlatformAdminRefreshToken> PlatformAdminRefreshTokens => Set<PlatformAdminRefreshToken>();
    public DbSet<TenantFeatureFlag> TenantFeatureFlags => Set<TenantFeatureFlag>();
    public DbSet<TenantPaymentGatewayConfig> TenantPaymentGatewayConfigs => Set<TenantPaymentGatewayConfig>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDeliveryAttempt> WebhookDeliveryAttempts => Set<WebhookDeliveryAttempt>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<TenantIntegrationConfig> TenantIntegrationConfigs => Set<TenantIntegrationConfig>();
    public DbSet<PlatformSubscriptionPlan> PlatformSubscriptionPlans => Set<PlatformSubscriptionPlan>();
    public DbSet<TenantSubscription> TenantSubscriptions => Set<TenantSubscription>();
    public DbSet<PlatformSubscriptionInvoice> PlatformSubscriptionInvoices => Set<PlatformSubscriptionInvoice>();
    public DbSet<PlatformBillingConfig> PlatformBillingConfigs => Set<PlatformBillingConfig>();
    public DbSet<PlatformSettlementConfig> PlatformSettlementConfigs => Set<PlatformSettlementConfig>();
    public DbSet<PlatformModule> PlatformModules => Set<PlatformModule>();
    public DbSet<PlatformBundle> PlatformBundles => Set<PlatformBundle>();
    public DbSet<PlatformBundleModule> PlatformBundleModules => Set<PlatformBundleModule>();
    public DbSet<PlatformPlanBundle> PlatformPlanBundles => Set<PlatformPlanBundle>();
    public DbSet<PlatformPlanModuleEntitlement> PlatformPlanModuleEntitlements => Set<PlatformPlanModuleEntitlement>();
    public DbSet<TenantModuleSubscription> TenantModuleSubscriptions => Set<TenantModuleSubscription>();
    public DbSet<TenantModuleAddonRequest> TenantModuleAddonRequests => Set<TenantModuleAddonRequest>();
    public DbSet<PlatformUsageMeterDefinition> PlatformUsageMeterDefinitions => Set<PlatformUsageMeterDefinition>();
    public DbSet<TenantUsageRecord> TenantUsageRecords => Set<TenantUsageRecord>();
    public DbSet<TenantUsagePeriodAggregate> TenantUsagePeriodAggregates => Set<TenantUsagePeriodAggregate>();
    public DbSet<PlatformSubscriptionInvoiceLine> PlatformSubscriptionInvoiceLines => Set<PlatformSubscriptionInvoiceLine>();
    public DbSet<TenantPaymentAccount> TenantPaymentAccounts => Set<TenantPaymentAccount>();
    public DbSet<TenantPaymentBeneficiary> TenantPaymentBeneficiaries => Set<TenantPaymentBeneficiary>();
    public DbSet<TenantAccountTransfer> TenantAccountTransfers => Set<TenantAccountTransfer>();
    // Meal booking entities
    public DbSet<ContractEntity> ContractEntities => Set<ContractEntity>();
    public DbSet<MealPortalOtpChallenge> MealPortalOtpChallenges => Set<MealPortalOtpChallenge>();
    public DbSet<EntityAdminAccessLink> EntityAdminAccessLinks => Set<EntityAdminAccessLink>();
    public DbSet<EntityAdminOtpChallenge> EntityAdminOtpChallenges => Set<EntityAdminOtpChallenge>();
    public DbSet<ContractMealPlan> ContractMealPlans => Set<ContractMealPlan>();
    public DbSet<EntityContractProposal> EntityContractProposals => Set<EntityContractProposal>();
    public DbSet<EntityMember> EntityMembers => Set<EntityMember>();
    public DbSet<MemberPreferences> MemberPreferences => Set<MemberPreferences>();
    public DbSet<MealTypeOption> MealTypeOptions => Set<MealTypeOption>();
    public DbSet<MealPlanSchedule> MealPlanSchedules => Set<MealPlanSchedule>();
    public DbSet<MealOrder> MealOrders => Set<MealOrder>();
    public DbSet<MealBookingFinanceSettings> MealBookingFinanceSettings => Set<MealBookingFinanceSettings>();
    public DbSet<TeamMealOrderRequest> TeamMealOrderRequests => Set<TeamMealOrderRequest>();
    public DbSet<CreditLedgerEntry> CreditLedger => Set<CreditLedgerEntry>();
    public DbSet<EntityCreditTopUpPayment> EntityCreditTopUpPayments => Set<EntityCreditTopUpPayment>();
    public DbSet<EntityAccessLink> EntityAccessLinks => Set<EntityAccessLink>();
    public DbSet<EntityInvoice> EntityInvoices => Set<EntityInvoice>();
    public DbSet<EntityInvoiceMealOrder> EntityInvoiceMealOrders => Set<EntityInvoiceMealOrder>();
    // Storefront customer accounts (058)
    public DbSet<CustomerAccount> CustomerAccounts => Set<CustomerAccount>();
    public DbSet<StorefrontProductReview> StorefrontProductReviews => Set<StorefrontProductReview>();
    public DbSet<CustomerAccountDocument> CustomerAccountDocuments => Set<CustomerAccountDocument>();
    public DbSet<CustomerRefreshToken> CustomerRefreshTokens => Set<CustomerRefreshToken>();
    public DbSet<CustomerRecurringOrderTemplate> CustomerRecurringOrderTemplates => Set<CustomerRecurringOrderTemplate>();
    public DbSet<TeamMemberInvite> TeamMemberInvites => Set<TeamMemberInvite>();
    public DbSet<CustomerAuthToken> CustomerAuthTokens => Set<CustomerAuthToken>();
    public DbSet<CustomerRegistrationFile> CustomerRegistrationFiles => Set<CustomerRegistrationFile>();
    public DbSet<StorefrontSettings> StorefrontSettings => Set<StorefrontSettings>();
    public DbSet<CatalogImportBatch> CatalogImportBatches => Set<CatalogImportBatch>();
    public DbSet<StorefrontChannelConnection> StorefrontChannelConnections => Set<StorefrontChannelConnection>();
    public DbSet<StorefrontChannelChangeReview> StorefrontChannelChangeReviews => Set<StorefrontChannelChangeReview>();
    public DbSet<StorefrontChannelItemMapping> StorefrontChannelItemMappings => Set<StorefrontChannelItemMapping>();
    public DbSet<StorefrontChannelInboundOrder> StorefrontChannelInboundOrders => Set<StorefrontChannelInboundOrder>();
    // Notification entities
    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();
    public DbSet<NotificationTemplate> NotificationTemplates => Set<NotificationTemplate>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<CustomerMessageCampaign> CustomerMessageCampaigns => Set<CustomerMessageCampaign>();
    public DbSet<CustomerMessageDelivery> CustomerMessageDeliveries => Set<CustomerMessageDelivery>();
    public DbSet<InAppNotification> InAppNotifications => Set<InAppNotification>();
    public DbSet<PushDeliveryAttempt> PushDeliveryAttempts => Set<PushDeliveryAttempt>();
    // MFA / OAuth entities
    public DbSet<UserMfaCredential> UserMfaCredentials => Set<UserMfaCredential>();
    public DbSet<UserMfaBackupCode> UserMfaBackupCodes => Set<UserMfaBackupCode>();
    public DbSet<MfaLoginChallenge> MfaLoginChallenges => Set<MfaLoginChallenge>();
    public DbSet<OAuthAccount> OAuthAccounts => Set<OAuthAccount>();
    public DbSet<OAuthLoginState> OAuthLoginStates => Set<OAuthLoginState>();
    public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();
    public DbSet<ChartOfAccount> ChartOfAccounts => Set<ChartOfAccount>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<IsoCurrency> IsoCurrencies => Set<IsoCurrency>();
    public DbSet<TenantFinanceSettings> TenantFinanceSettings => Set<TenantFinanceSettings>();
    public DbSet<TenantExchangeRate> TenantExchangeRates => Set<TenantExchangeRate>();
    public DbSet<ArInvoice> ArInvoices => Set<ArInvoice>();
    public DbSet<ApInvoice> ApInvoices => Set<ApInvoice>();
    public DbSet<ArReceipt> ArReceipts => Set<ArReceipt>();
    public DbSet<ApPayment> ApPayments => Set<ApPayment>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<BankReconciliation> BankReconciliations => Set<BankReconciliation>();
    public DbSet<RoomType> RoomTypes => Set<RoomType>();
    public DbSet<HotelRoom> HotelRooms => Set<HotelRoom>();
    public DbSet<HotelGuest> HotelGuests => Set<HotelGuest>();
    public DbSet<HotelCorporateAccount> HotelCorporateAccounts => Set<HotelCorporateAccount>();
    public DbSet<HotelReservationGroup> HotelReservationGroups => Set<HotelReservationGroup>();
    public DbSet<HotelReservation> HotelReservations => Set<HotelReservation>();
    public DbSet<GuestFolio> GuestFolios => Set<GuestFolio>();
    public DbSet<HotelFolioWindow> HotelFolioWindows => Set<HotelFolioWindow>();
    public DbSet<HotelFolioTransfer> HotelFolioTransfers => Set<HotelFolioTransfer>();
    public DbSet<HotelFolioRefund> HotelFolioRefunds => Set<HotelFolioRefund>();
    public DbSet<HotelFolioDepositApplication> HotelFolioDepositApplications => Set<HotelFolioDepositApplication>();
    public DbSet<HotelFolioAdjustmentRequest> HotelFolioAdjustmentRequests => Set<HotelFolioAdjustmentRequest>();
    public DbSet<HotelFolioSettlement> HotelFolioSettlements => Set<HotelFolioSettlement>();
    public DbSet<FolioCharge> FolioCharges => Set<FolioCharge>();
    public DbSet<FolioPayment> FolioPayments => Set<FolioPayment>();
    public DbSet<HotelNightAudit> HotelNightAudits => Set<HotelNightAudit>();
    public DbSet<HotelRatePlan> HotelRatePlans => Set<HotelRatePlan>();
    public DbSet<HotelSeasonalRate> HotelSeasonalRates => Set<HotelSeasonalRate>();
    public DbSet<HotelChargeCode> HotelChargeCodes => Set<HotelChargeCode>();
    public DbSet<HotelDepositAccountingMapping> HotelDepositAccountingMappings => Set<HotelDepositAccountingMapping>();
    public DbSet<HotelChargeRule> HotelChargeRules => Set<HotelChargeRule>();
    public DbSet<HousekeepingTask> HousekeepingTasks => Set<HousekeepingTask>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Tenant>().ToTable("tenants");
        modelBuilder.Entity<Tenant>().Property(tenant => tenant.TimeZone).HasColumnName("timezone");
        modelBuilder.Entity<Venue>().ToTable("venues");
        modelBuilder.Entity<Venue>().Property(v => v.OperatingHours).HasColumnType("jsonb");
        modelBuilder.Entity<Venue>().Property(v => v.TimeZone).HasColumnName("timezone");
        modelBuilder.Entity<Venue>().Property(v => v.HotelCheckInTime).HasColumnName("hotel_check_in_time");
        modelBuilder.Entity<Venue>().Property(v => v.HotelCheckOutTime).HasColumnName("hotel_check_out_time");
        modelBuilder.Entity<Venue>().Property(v => v.HotelEarlyCheckInMinutes).HasColumnName("hotel_early_check_in_minutes");
        modelBuilder.Entity<Venue>().Property(v => v.HotelLateCheckOutMinutes).HasColumnName("hotel_late_check_out_minutes");
        modelBuilder.Entity<Venue>().Property(v => v.ReservationDurationMinutes).HasColumnName("reservation_duration_minutes");
        modelBuilder.Entity<Venue>().Property(v => v.ReservationAvailabilityIntervalMinutes).HasColumnName("reservation_availability_interval_minutes");
        modelBuilder.Entity<Venue>().Property(v => v.KitchenWarningThresholdMinutes).HasColumnName("kitchen_warning_threshold_minutes");
        modelBuilder.Entity<Venue>().Property(v => v.KitchenLateThresholdMinutes).HasColumnName("kitchen_late_threshold_minutes");
        modelBuilder.Entity<StaffRole>().ToTable("staff_roles");
        modelBuilder.Entity<StaffMember>().ToTable("staff_members");
        modelBuilder.Entity<TenantOperationalRole>().ToTable("tenant_operational_roles");
        modelBuilder.Entity<TenantOperationalRole>().HasKey(role => role.Id);
        modelBuilder.Entity<TenantOperationalRole>().Property(role => role.RoleKey).HasColumnName("role_key");
        modelBuilder.Entity<TenantOperationalRole>().Property(role => role.Name).HasColumnName("name");
        modelBuilder.Entity<TenantOperationalRole>().Property(role => role.IsCustom).HasColumnName("is_custom");
        modelBuilder.Entity<TenantOperationalRole>().Property(role => role.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<StaffOperationalRole>().ToTable("staff_operational_roles");
        modelBuilder.Entity<StaffOperationalRole>().HasKey(assignment => assignment.Id);
        modelBuilder.Entity<StaffOperationalRole>()
            .HasOne(assignment => assignment.StaffMember)
            .WithMany(staff => staff.OperationalRoleAssignments)
            .HasForeignKey(assignment => assignment.StaffMemberId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<StaffOperationalRole>()
            .HasOne(assignment => assignment.OperationalRole)
            .WithMany(role => role.StaffAssignments)
            .HasForeignKey(assignment => assignment.OperationalRoleId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<OperationalShift>().ToTable("operational_shifts");
        modelBuilder.Entity<OperationalShift>()
            .HasOne(shift => shift.RequiredOperationalRole)
            .WithMany()
            .HasForeignKey(shift => shift.RequiredOperationalRoleId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ShiftAssignment>().ToTable("shift_assignments");
        modelBuilder.Entity<ShiftSwapRequest>().ToTable("shift_swap_requests");
        modelBuilder.Entity<TimeClockEntry>().ToTable("time_clock_entries");
        modelBuilder.Entity<TimeOffRequest>().ToTable("time_off_requests");
        modelBuilder.Entity<UserAccount>().ToTable("user_accounts");
        modelBuilder.Entity<UserAccount>().Property(user => user.ProfilePhotoUrl).HasColumnName("profile_photo_url");
        modelBuilder.Entity<UserAccountJobRole>().ToTable("user_account_job_roles");
        modelBuilder.Entity<UserAccountJobRole>().HasKey(role => role.Id);
        modelBuilder.Entity<UserAccountJobRole>()
            .HasOne<UserAccount>()
            .WithMany(user => user.JobRoleAssignments)
            .HasForeignKey(role => role.UserAccountId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TenantCustomJobRole>().ToTable("tenant_custom_job_roles");
        modelBuilder.Entity<TenantCustomJobRole>().HasKey(role => role.Id);
        modelBuilder.Entity<TenantCustomJobRole>().Property(role => role.RoleKey).HasColumnName("role_key");
        modelBuilder.Entity<TenantCustomJobRole>().Property(role => role.Name).HasColumnName("name");
        modelBuilder.Entity<TenantCustomJobRole>().Property(role => role.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantCustomJobRole>().Property(role => role.CreatedByUserId).HasColumnName("created_by_user_id");
        modelBuilder.Entity<TenantJobRolePermission>().ToTable("tenant_job_role_permissions");
        modelBuilder.Entity<TenantJobRolePermission>().HasKey(permission => permission.Id);
        modelBuilder.Entity<TenantJobRolePermission>().Property(permission => permission.RoleKey).HasColumnName("role_key");
        modelBuilder.Entity<TenantJobRolePermission>().Property(permission => permission.Controller).HasColumnName("controller_name");
        modelBuilder.Entity<TenantJobRolePermission>().Property(permission => permission.Action).HasColumnName("action_name");
        modelBuilder.Entity<TenantJobRolePermission>().Property(permission => permission.HttpMethod).HasColumnName("http_method");
        modelBuilder.Entity<TenantJobRolePermission>().Property(permission => permission.Allowed).HasColumnName("allowed");
        modelBuilder.Entity<TenantJobRolePermission>().Property(permission => permission.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<TenantJobRolePermission>().Property(permission => permission.UpdatedByUserId).HasColumnName("updated_by_user_id");
        modelBuilder.Entity<ApiKey>().ToTable("api_keys");
        modelBuilder.Entity<RefreshToken>().ToTable("refresh_tokens");
        modelBuilder.Entity<PasswordResetToken>().ToTable("password_reset_tokens");
        modelBuilder.Entity<EmailVerificationToken>().ToTable("email_verification_tokens");
        modelBuilder.Entity<FileUpload>().ToTable("file_uploads");
        modelBuilder.Entity<StaffCompensation>().ToTable("staff_compensation");
        modelBuilder.Entity<TenantPayPeriodConfig>().ToTable("tenant_pay_period_config").HasKey(c => c.TenantId);
        modelBuilder.Entity<PayrollRun>().ToTable("payroll_runs");
        modelBuilder.Entity<PayrollRun>().Property(run => run.Version).IsConcurrencyToken();
        modelBuilder.Entity<PayrollRun>().Property(run => run.AccrualFxRate).HasPrecision(18, 8);
        modelBuilder.Entity<PayrollRun>().Property(run => run.PaymentFxRate).HasPrecision(18, 8);
        modelBuilder.Entity<PayrollRun>().Property(run => run.AccruedNetPayableBaseAmount).HasPrecision(19, 4);
        modelBuilder.Entity<PayrollRun>().Property(run => run.PaymentFxDifferenceBaseAmount).HasPrecision(19, 4);
        modelBuilder.Entity<PayrollRun>().HasOne<JournalEntry>().WithMany()
            .HasForeignKey(run => run.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PayrollRun>().HasOne<JournalEntry>().WithMany()
            .HasForeignKey(run => run.PaymentJournalEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PayrollLineItem>().ToTable("payroll_line_items");
        modelBuilder.Entity<PayrollLineItem>().Property(line => line.TaxRulesSnapshotJson).HasColumnType("jsonb");
        modelBuilder.Entity<PayrollLineItem>().Property(line => line.DeductionsSnapshotJson).HasColumnType("jsonb");
        modelBuilder.Entity<TenantPayrollSettings>().ToTable("tenant_payroll_settings").HasKey(s => s.TenantId);
        modelBuilder.Entity<TenantPayrollSettings>().Property(s => s.MinimumRestHours).HasColumnName("minimum_rest_hours");
        modelBuilder.Entity<PayrollJurisdiction>().ToTable("payroll_jurisdictions")
            .Property(j => j.TaxRulesJson).HasColumnType("jsonb");
        modelBuilder.Entity<PayrollJurisdiction>().Property(j => j.Status).HasConversion<string>();
        modelBuilder.Entity<StaffPayrollProfile>().ToTable("staff_payroll_profiles");
        modelBuilder.Entity<StaffPayrollProfile>().Property(p => p.TaxResidency).HasConversion<string>();
        modelBuilder.Entity<StaffPayrollProfile>().Property(p => p.TaxCategory).HasConversion<string>();
        modelBuilder.Entity<PayrollDeductionType>().ToTable("payroll_deduction_types");
        modelBuilder.Entity<PayrollDeductionType>().Property(d => d.CalculationType).HasConversion<string>();
        modelBuilder.Entity<PayrollDeductionType>().Property(d => d.CalculationBasis).HasConversion<string>();
        modelBuilder.Entity<StaffDeductionAssignment>().ToTable("staff_deduction_assignments");
        modelBuilder.Entity<PayrollPayslip>().ToTable("payroll_payslips")
            .Property(p => p.PayeeSnapshotJson).HasColumnType("jsonb");
        modelBuilder.Entity<PayrollPayslip>().Property(p => p.CalculationSnapshotJson).HasColumnType("jsonb");
        modelBuilder.Entity<PayrollPayslip>().Property(p => p.SalaryPayoutId).HasColumnName("salary_payout_id");
        modelBuilder.Entity<PayrollFilingBatch>().ToTable("payroll_filing_batches")
            .Property(batch => batch.PayloadJson).HasColumnType("jsonb");
        modelBuilder.Entity<PayrollAccountMapping>().ToTable("payroll_account_mappings")
            .HasIndex(mapping => mapping.TenantId).IsUnique();
        modelBuilder.Entity<TenantPaymentAccountMapping>().ToTable("tenant_payment_account_mappings")
            .HasIndex(mapping => mapping.TenantId).IsUnique();
        modelBuilder.Entity<Payment>().ToTable("payments");
        modelBuilder.Entity<Payment>()
            .HasOne<JournalEntry>().WithMany().HasForeignKey(payment => payment.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Payment>()
            .HasOne<JournalEntry>().WithMany().HasForeignKey(payment => payment.RefundJournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<TaxRate>().ToTable("tax_rates");
        modelBuilder.Entity<Reservation>().ToTable("reservations")
            .Property(r => r.CustomerAccountId).HasColumnName("customer_account_id");
        modelBuilder.Entity<Reservation>().Property(r => r.ServicePackageSnapshotJson).HasColumnType("jsonb");
        modelBuilder.Entity<Reservation>().HasOne<ReservationServicePackage>()
            .WithMany().HasForeignKey(reservation => reservation.ServicePackageId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Reservation>()
            .HasIndex(r => new { r.TenantId, r.CustomerAccountId, r.ReservationTime });
        modelBuilder.Entity<TenantBookingPaymentSettings>().ToTable("tenant_booking_payment_settings")
            .HasKey(settings => settings.TenantId);
        modelBuilder.Entity<ReservationServicePackage>().ToTable("reservation_service_packages")
            .HasIndex(package => new { package.TenantId, package.VenueId, package.Name }).IsUnique();
        modelBuilder.Entity<ReservationServicePackageItem>().ToTable("reservation_service_package_items")
            .HasOne<ReservationServicePackage>().WithMany()
            .HasForeignKey(item => item.PackageId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ReservationServicePackageItem>()
            .HasOne<MenuItem>().WithMany().HasForeignKey(item => item.MenuItemId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ReservationServicePackageItem>()
            .HasIndex(item => new { item.TenantId, item.PackageId, item.MenuItemId }).IsUnique();
        modelBuilder.Entity<BookingPaymentAttempt>().ToTable("booking_payment_attempts")
            .HasOne<Reservation>().WithMany().HasForeignKey(attempt => attempt.ReservationId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BookingPaymentAttempt>()
            .HasOne<HotelReservation>().WithMany().HasForeignKey(attempt => attempt.HotelReservationId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<WaitlistEntry>().ToTable("waitlist_entries");
        modelBuilder.Entity<InventoryItem>().ToTable("inventory_items")
            .Property(item => item.Sku).HasColumnName("sku");
        modelBuilder.Entity<InventoryCategory>().ToTable("inventory_categories");
        modelBuilder.Entity<InventoryCount>().ToTable("inventory_counts");
        modelBuilder.Entity<InventoryCountLine>().ToTable("inventory_count_lines");
        modelBuilder.Entity<StockMovement>().ToTable("stock_movements");
        modelBuilder.Entity<MenuItem>().ToTable("menu_items")
            .Property(item => item.Sku).HasColumnName("sku");
        modelBuilder.Entity<MenuCategory>().ToTable("menu_categories");
        modelBuilder.Entity<MenuItemIngredient>().ToTable("menu_item_ingredients");
        modelBuilder.Entity<DiningTable>().ToTable("dining_tables");
        modelBuilder.Entity<DiningSection>().ToTable("dining_sections");
        modelBuilder.Entity<ServerSectionAssignment>().ToTable("server_section_assignments");
        modelBuilder.Entity<TableCombination>().ToTable("table_combinations");
        modelBuilder.Entity<TableCombinationMember>().ToTable("table_combination_members")
            .HasKey(m => new { m.TableCombinationId, m.DiningTableId });
        modelBuilder.Entity<Promotion>().ToTable("promotions");
        modelBuilder.Entity<PromotionRedemption>().ToTable("promotion_redemptions");
        modelBuilder.Entity<Order>().ToTable("orders");
        modelBuilder.Entity<OrderLineItem>().ToTable("order_line_items");
        modelBuilder.Entity<OrderLineItem>().Property(l => l.RecipeSnapshot).HasColumnType("jsonb");
        modelBuilder.Entity<OrderSplit>().ToTable("order_splits");
        modelBuilder.Entity<OrderSplitLineAllocation>().ToTable("order_split_line_allocations");
        modelBuilder.Entity<KitchenStation>().ToTable("kitchen_stations");
        modelBuilder.Entity<KitchenStation>().Property(station => station.WarningThresholdMinutes).HasColumnName("warning_threshold_minutes");
        modelBuilder.Entity<KitchenStation>().Property(station => station.LateThresholdMinutes).HasColumnName("late_threshold_minutes");
        modelBuilder.Entity<KitchenTicket>().ToTable("kitchen_tickets");
        modelBuilder.Entity<KitchenTicketLineItem>().ToTable("kitchen_ticket_line_items");
        modelBuilder.Entity<KitchenProductionEntry>().ToTable("kitchen_production_entries")
            .HasIndex(entry => new { entry.TenantId, entry.VenueId, entry.ProductionDate, entry.MenuItemId })
            .IsUnique();
        modelBuilder.Entity<KitchenProductionEntry>()
            .HasOne(entry => entry.MenuItem).WithMany().HasForeignKey(entry => entry.MenuItemId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<KitchenProductionEntry>()
            .HasOne<UserAccount>().WithMany().HasForeignKey(entry => entry.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<KitchenManualTicket>().ToTable("kitchen_manual_tickets");
        modelBuilder.Entity<KitchenManualTicket>().Property(ticket => ticket.Status).HasConversion<string>();
        modelBuilder.Entity<KitchenManualTicket>()
            .HasOne(ticket => ticket.Station).WithMany().HasForeignKey(ticket => ticket.StationId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<KitchenManualTicket>()
            .HasOne(ticket => ticket.MenuItem).WithMany().HasForeignKey(ticket => ticket.MenuItemId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<KitchenManualTicket>()
            .HasOne<UserAccount>().WithMany().HasForeignKey(ticket => ticket.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<KitchenTeamMessage>().ToTable("kitchen_team_messages");
        modelBuilder.Entity<KitchenTeamMessage>()
            .HasOne(message => message.Ticket).WithMany().HasForeignKey(message => message.TicketId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<KitchenTeamMessage>()
            .HasOne(message => message.Order).WithMany().HasForeignKey(message => message.OrderId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<KitchenTeamMessage>()
            .HasOne(message => message.ManualTicket).WithMany().HasForeignKey(message => message.ManualTicketId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<KitchenTeamMessage>()
            .HasOne<UserAccount>().WithMany().HasForeignKey(message => message.AuthorUserId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<OutboxEvent>().ToTable("outbox_events");
        modelBuilder.Entity<OutboxEvent>().Property(e => e.Payload).HasColumnType("jsonb");
        modelBuilder.Entity<Customer>().ToTable("customers");
        modelBuilder.Entity<Customer>().Property(c => c.EmailMarketingOptIn).HasColumnName("email_marketing_opt_in");
        modelBuilder.Entity<Customer>().Property(c => c.EmailMarketingConsentAt).HasColumnName("email_marketing_consent_at");
        modelBuilder.Entity<Customer>().Property(c => c.EmailMarketingConsentSource).HasColumnName("email_marketing_consent_source");
        modelBuilder.Entity<Customer>().Property(c => c.SmsMarketingOptIn).HasColumnName("sms_marketing_opt_in");
        modelBuilder.Entity<Customer>().Property(c => c.SmsMarketingConsentAt).HasColumnName("sms_marketing_consent_at");
        modelBuilder.Entity<Customer>().Property(c => c.SmsMarketingConsentSource).HasColumnName("sms_marketing_consent_source");
        modelBuilder.Entity<CustomerFeedback>().ToTable("customer_feedback");
        modelBuilder.Entity<LoyaltyProgram>().ToTable("loyalty_programs");
        modelBuilder.Entity<LoyaltyAccount>().ToTable("loyalty_accounts");
        modelBuilder.Entity<LoyaltyTransaction>().ToTable("loyalty_transactions");
        modelBuilder.Entity<GiftCard>().ToTable("gift_cards");
        modelBuilder.Entity<GiftCardTransaction>().ToTable("gift_card_transactions");
        modelBuilder.Entity<Supplier>().ToTable("suppliers");
        modelBuilder.Entity<PurchaseOrder>().ToTable("purchase_orders");
        modelBuilder.Entity<PurchaseOrderLine>().ToTable("purchase_order_lines");
        modelBuilder.Entity<Delivery>().ToTable("deliveries");
        modelBuilder.Entity<Delivery>().HasOne(d => d.AssignedRider).WithMany()
            .HasForeignKey(d => d.AssignedRiderId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<DeliveryRiderAccount>().ToTable("delivery_rider_accounts");
        modelBuilder.Entity<DeliveryRiderTenantLink>().ToTable("delivery_rider_tenant_links");
        modelBuilder.Entity<DeliveryRiderTenantLink>().Property(link => link.Status).HasConversion<string>();
        modelBuilder.Entity<DeliveryRiderNotification>().ToTable("delivery_rider_notifications");
        modelBuilder.Entity<SavedReport>().ToTable("saved_reports");
        // ─── Notification Entities ───────────────────────────────────────────
        modelBuilder.Entity<PushDeviceToken>().ToTable("push_device_tokens");
        modelBuilder.Entity<PushDeviceToken>().Property(t => t.Platform).HasConversion<string>();
        modelBuilder.Entity<PushDeviceToken>().Property(t => t.Provider).HasConversion<string>();
        modelBuilder.Entity<NotificationPreference>().ToTable("notification_preferences");
        modelBuilder.Entity<NotificationPreference>().Property(p => p.Channel).HasConversion<string>();
        modelBuilder.Entity<CustomerMessageCampaign>().ToTable("customer_message_campaigns");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.Id).HasColumnName("id");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.Name).HasColumnName("name");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.Subject).HasColumnName("subject");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.Body).HasColumnName("body");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.Status).HasColumnName("status");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.CreatedByUserAccountId).HasColumnName("created_by_user_account_id");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<CustomerMessageCampaign>().Property(c => c.CompletedAt).HasColumnName("completed_at");
        modelBuilder.Entity<CustomerMessageDelivery>().ToTable("customer_message_deliveries");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.Id).HasColumnName("id");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.CampaignId).HasColumnName("campaign_id");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.Channel).HasColumnName("channel");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.RecipientType).HasColumnName("recipient_type");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.RecipientId).HasColumnName("recipient_id");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.RecipientName).HasColumnName("recipient_name");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.Destination).HasColumnName("destination");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.Status).HasColumnName("status");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.AttemptCount).HasColumnName("attempt_count");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.LastError).HasColumnName("last_error");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.SentAt).HasColumnName("sent_at");
        modelBuilder.Entity<CustomerMessageDelivery>().Property(d => d.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<CustomerMessageDelivery>().HasOne(d => d.Campaign).WithMany(c => c.Deliveries)
            .HasForeignKey(d => new { d.TenantId, d.CampaignId })
            .HasPrincipalKey(c => new { c.TenantId, c.Id })
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CustomerMessageCampaign>().HasAlternateKey(c => new { c.TenantId, c.Id });
        modelBuilder.Entity<CustomerMessageDelivery>().HasIndex(d => new { d.CampaignId, d.Channel, d.Destination }).IsUnique();
        modelBuilder.Entity<InAppNotification>().ToTable("in_app_notifications");
        modelBuilder.Entity<PushDeliveryAttempt>().ToTable("push_delivery_attempts");
        modelBuilder.Entity<NotificationTemplate>(entity =>
        {
            entity.ToTable("notification_templates");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.TemplateKey).HasColumnName("template_key");
            entity.Property(e => e.Channel).HasColumnName("channel").HasConversion<string>();
            entity.Property(e => e.Locale).HasColumnName("locale");
            entity.Property(e => e.Version).HasColumnName("version");
            entity.Property(e => e.IsCurrent).HasColumnName("is_current");
            entity.Property(e => e.SubjectTemplate).HasColumnName("subject_template");
            entity.Property(e => e.BodyTemplate).HasColumnName("body_template");
            entity.Property(e => e.Category).HasColumnName("category");
            entity.Property(e => e.CreatedByUserAccountId).HasColumnName("created_by_user_account_id");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });
        // ─── MFA / OAuth Entities ────────────────────────────────────────────
        modelBuilder.Entity<UserMfaCredential>().ToTable("user_mfa_credentials");
        modelBuilder.Entity<UserMfaCredential>().Property(e => e.Method).HasConversion<string>();
        modelBuilder.Entity<UserMfaBackupCode>().ToTable("user_mfa_backup_codes");
        modelBuilder.Entity<MfaLoginChallenge>().ToTable("mfa_login_challenges");
        modelBuilder.Entity<OAuthAccount>().ToTable("oauth_accounts");
        modelBuilder.Entity<OAuthAccount>().Property(e => e.Provider).HasConversion<string>();
        modelBuilder.Entity<OAuthLoginState>().ToTable("oauth_login_states");
        modelBuilder.Entity<OAuthLoginState>().Property(e => e.Provider).HasConversion<string>();
        modelBuilder.Entity<AccountingPeriod>().ToTable("accounting_periods");
        modelBuilder.Entity<ChartOfAccount>().ToTable("chart_of_accounts");
        modelBuilder.Entity<JournalEntry>().ToTable("journal_entries");
        modelBuilder.Entity<JournalLine>().ToTable("journal_lines");
        modelBuilder.Entity<JournalLine>()
            .HasOne<JournalEntry>()
            .WithMany()
            .HasForeignKey(line => line.JournalEntryId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<IsoCurrency>().ToTable("iso_currencies").HasKey(currency => currency.Code);
        modelBuilder.Entity<IsoCurrency>().Property(currency => currency.Code).HasColumnName("code");
        modelBuilder.Entity<IsoCurrency>().Property(currency => currency.Name).HasColumnName("name");
        modelBuilder.Entity<IsoCurrency>().Property(currency => currency.MinorUnits).HasColumnName("minor_units");
        modelBuilder.Entity<TenantFinanceSettings>().ToTable("tenant_finance_settings");
        modelBuilder.Entity<TenantExchangeRate>().ToTable("tenant_exchange_rates");
        modelBuilder.Entity<ArInvoice>().ToTable("ar_invoices")
            .HasOne<JournalEntry>().WithMany().HasForeignKey(invoice => invoice.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ApInvoice>().ToTable("ap_invoices")
            .HasOne<JournalEntry>().WithMany().HasForeignKey(invoice => invoice.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ApInvoice>()
            .HasOne<PurchaseOrder>().WithMany().HasForeignKey(invoice => invoice.PurchaseOrderId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ArReceipt>().ToTable("ar_receipts")
            .HasOne<JournalEntry>().WithMany().HasForeignKey(receipt => receipt.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ArReceipt>()
            .HasOne<ArInvoice>().WithMany().HasForeignKey(receipt => receipt.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ArReceipt>()
            .HasOne<BankAccount>().WithMany().HasForeignKey(receipt => receipt.BankAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ApPayment>().ToTable("ap_payments")
            .HasOne<JournalEntry>().WithMany().HasForeignKey(payment => payment.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ApPayment>()
            .HasOne<ApInvoice>().WithMany().HasForeignKey(payment => payment.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ApPayment>()
            .HasOne<BankAccount>().WithMany().HasForeignKey(payment => payment.BankAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BankAccount>().ToTable("bank_accounts")
            .HasOne<ChartOfAccount>().WithMany().HasForeignKey(account => account.GlAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BankTransaction>().ToTable("bank_transactions")
            .HasOne<BankAccount>().WithMany().HasForeignKey(item => item.BankAccountId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<BankTransaction>()
            .HasOne<JournalLine>().WithMany().HasForeignKey(item => item.MatchedJournalLineId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BankTransaction>()
            .HasOne<BankReconciliation>().WithMany().HasForeignKey(item => item.ReconciliationId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BankReconciliation>().ToTable("bank_reconciliations")
            .HasOne<BankAccount>().WithMany().HasForeignKey(item => item.BankAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RoomType>().ToTable("room_types");
        modelBuilder.Entity<RoomType>().Property(type => type.AmenitiesJson).HasColumnType("jsonb");
        modelBuilder.Entity<HotelRoom>().ToTable("rooms");
        modelBuilder.Entity<HotelRoom>().Property(room => room.FeaturesJson).HasColumnType("jsonb");
        modelBuilder.Entity<HotelRoom>().Property(room => room.PhotoUrl).HasColumnName("photo_url");
        modelBuilder.Entity<HotelCorporateAccount>().ToTable("hotel_corporate_accounts");
        modelBuilder.Entity<HotelCorporateAccount>().HasOne<Customer>().WithMany()
            .HasForeignKey(account => account.CustomerId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelReservationGroup>().ToTable("hotel_reservation_groups");
        modelBuilder.Entity<HotelReservationGroup>().HasOne<HotelGuest>().WithMany()
            .HasForeignKey(group => group.OrganizerGuestId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelGuest>().ToTable("hotel_guests")
            .Property(guest => guest.PreferencesJson).HasColumnType("jsonb");
        modelBuilder.Entity<HotelGuest>().Property(guest => guest.CustomerAccountId)
            .HasColumnName("customer_account_id");
        modelBuilder.Entity<HotelGuest>().HasIndex(guest => new { guest.TenantId, guest.CustomerAccountId })
            .IsUnique()
            .HasFilter("customer_account_id IS NOT NULL");
        modelBuilder.Entity<HotelGuest>().HasOne<CustomerAccount>().WithMany()
            .HasForeignKey(guest => guest.CustomerAccountId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<HotelGuest>().HasOne<HotelCorporateAccount>().WithMany()
            .HasForeignKey(guest => guest.CorporateAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelGuest>().HasOne<HotelGuest>().WithMany()
            .HasForeignKey(guest => guest.MergedIntoGuestId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelReservation>().ToTable("hotel_reservations")
            .HasOne<HotelGuest>().WithMany().HasForeignKey(reservation => reservation.GuestId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelReservation>().Property(reservation => reservation.RateSnapshotJson)
            .HasColumnType("jsonb");
        modelBuilder.Entity<HotelReservation>().Property(reservation => reservation.DepositPolicySnapshotJson)
            .HasColumnType("jsonb");
        modelBuilder.Entity<HotelReservation>().Property(reservation => reservation.CancellationPolicySnapshotJson)
            .HasColumnType("jsonb");
        modelBuilder.Entity<HotelReservation>().HasOne<HotelReservationGroup>().WithMany()
            .HasForeignKey(reservation => reservation.ReservationGroupId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelReservation>().HasOne<HotelRatePlan>().WithMany()
            .HasForeignKey(reservation => reservation.RatePlanId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelReservation>()
            .HasOne<HotelRoom>().WithMany().HasForeignKey(reservation => reservation.RoomId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelReservation>()
            .HasOne<RoomType>().WithMany().HasForeignKey(reservation => reservation.RoomTypeId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelRoom>()
            .HasOne<RoomType>().WithMany().HasForeignKey(room => room.RoomTypeId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<GuestFolio>().ToTable("guest_folios")
            .HasOne<HotelReservation>().WithMany().HasForeignKey(folio => folio.ReservationId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<HotelFolioWindow>().ToTable("hotel_folio_windows")
            .HasOne<GuestFolio>().WithMany().HasForeignKey(window => window.FolioId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<HotelFolioTransfer>().ToTable("hotel_folio_transfers");
        modelBuilder.Entity<HotelFolioRefund>().ToTable("hotel_folio_refunds")
            .HasOne<GuestFolio>().WithMany().HasForeignKey(refund => refund.FolioId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioRefund>().HasOne<FolioPayment>().WithMany()
            .HasForeignKey(refund => refund.PaymentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioRefund>().HasOne<JournalEntry>().WithMany()
            .HasForeignKey(refund => refund.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioDepositApplication>().ToTable("hotel_folio_deposit_applications")
            .HasOne<GuestFolio>().WithMany().HasForeignKey(application => application.FolioId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioDepositApplication>().HasOne<FolioPayment>().WithMany()
            .HasForeignKey(application => application.PaymentId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioDepositApplication>().HasOne<JournalEntry>().WithMany()
            .HasForeignKey(application => application.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioAdjustmentRequest>().ToTable("hotel_folio_adjustment_requests")
            .HasOne<GuestFolio>().WithMany().HasForeignKey(request => request.FolioId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioAdjustmentRequest>().HasOne<HotelFolioWindow>().WithMany()
            .HasForeignKey(request => request.FolioWindowId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioAdjustmentRequest>().HasOne<HotelChargeCode>().WithMany()
            .HasForeignKey(request => request.ChargeCodeId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioAdjustmentRequest>().HasOne<FolioCharge>().WithMany()
            .HasForeignKey(request => request.ChargeId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioAdjustmentRequest>().HasOne<FolioCharge>().WithMany()
            .HasForeignKey(request => request.PostedChargeId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioAdjustmentRequest>().HasOne<JournalEntry>().WithMany()
            .HasForeignKey(request => request.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioSettlement>().ToTable("hotel_folio_settlements")
            .HasOne<GuestFolio>().WithMany().HasForeignKey(settlement => settlement.FolioId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelFolioSettlement>().HasOne<ArInvoice>().WithMany()
            .HasForeignKey(settlement => settlement.ArInvoiceId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FolioCharge>().ToTable("folio_charges")
            .HasOne<GuestFolio>().WithMany().HasForeignKey(charge => charge.FolioId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FolioCharge>().HasOne<HotelFolioWindow>().WithMany()
            .HasForeignKey(charge => charge.FolioWindowId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FolioCharge>().HasOne<JournalEntry>().WithMany()
            .HasForeignKey(charge => charge.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FolioPayment>().ToTable("folio_payments")
            .HasOne<GuestFolio>().WithMany().HasForeignKey(payment => payment.FolioId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FolioPayment>().HasOne<HotelFolioWindow>().WithMany()
            .HasForeignKey(payment => payment.FolioWindowId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FolioPayment>().HasOne<JournalEntry>().WithMany()
            .HasForeignKey(payment => payment.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelNightAudit>().ToTable("night_audits")
            .Property(audit => audit.ReportSnapshotJson).HasColumnType("jsonb");
        modelBuilder.Entity<HotelRatePlan>().ToTable("hotel_rate_plans")
            .Property(plan => plan.CancellationPolicyJson).HasColumnType("jsonb");
        modelBuilder.Entity<HotelRatePlan>().Property(plan => plan.DepositPolicyJson).HasColumnType("jsonb");
        modelBuilder.Entity<HotelSeasonalRate>().ToTable("hotel_seasonal_rates");
        modelBuilder.Entity<HotelChargeCode>().ToTable("hotel_charge_codes");
        modelBuilder.Entity<HotelChargeCode>().Property(code => code.Category).HasConversion<string>();
        modelBuilder.Entity<HotelDepositAccountingMapping>().ToTable("hotel_deposit_accounting_mappings")
            .HasIndex(mapping => new { mapping.TenantId, mapping.VenueId }).IsUnique();
        modelBuilder.Entity<HotelDepositAccountingMapping>()
            .HasOne<Venue>().WithMany().HasForeignKey(mapping => mapping.VenueId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<HotelDepositAccountingMapping>()
            .HasOne<ChartOfAccount>().WithMany().HasForeignKey(mapping => mapping.AssetAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelDepositAccountingMapping>()
            .HasOne<HotelChargeCode>().WithMany().HasForeignKey(mapping => mapping.DepositLiabilityChargeCodeId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HotelChargeRule>().ToTable("hotel_charge_rules");
        modelBuilder.Entity<HotelChargeRule>().Property(rule => rule.RuleType).HasConversion<string>();
        modelBuilder.Entity<HotelChargeRule>().Property(rule => rule.CalculationType).HasConversion<string>();
        modelBuilder.Entity<HotelChargeRule>().Property(rule => rule.CalculationBasis).HasConversion<string>();
        modelBuilder.Entity<HousekeepingTask>().ToTable("housekeeping_tasks")
            .HasOne<HotelRoom>().WithMany().HasForeignKey(task => task.RoomId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<HousekeepingTask>()
            .HasOne<HotelReservation>().WithMany().HasForeignKey(task => task.SourceReservationId)
            .OnDelete(DeleteBehavior.SetNull);
        // Neither of these implements IMustHaveTenant, so the global
        // query filter loop below skips them — deliberate, see their
        // doc comments in PlatformAdminEntities.cs. Same for
        // TenantPaymentGatewayConfig just below: it has a TenantId
        // column (queried explicitly, e.g. in PaymentGatewayFactory)
        // but must NOT gain the automatic filter, since it's read from
        // webhook and platform-admin requests where ITenantContext
        // isn't the tenant the row belongs to.
        modelBuilder.Entity<PlatformAdmin>().ToTable("platform_admins");
        modelBuilder.Entity<PlatformAdmin>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformAdmin>().Property(e => e.Email).HasColumnName("email");
        modelBuilder.Entity<PlatformAdmin>().Property(e => e.PasswordHash).HasColumnName("password_hash");
        modelBuilder.Entity<PlatformAdmin>().Property(e => e.Role).HasColumnName("role");
        modelBuilder.Entity<PlatformAdmin>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<PlatformAdmin>().Property(e => e.LastLoginAt).HasColumnName("last_login_at");
        modelBuilder.Entity<PlatformAdmin>().Property(e => e.CreatedAt).HasColumnName("created_at");

        modelBuilder.Entity<PlatformAdminRefreshToken>().ToTable("platform_admin_refresh_tokens");
        modelBuilder.Entity<PlatformAdminRefreshToken>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformAdminRefreshToken>().Property(e => e.PlatformAdminId).HasColumnName("platform_admin_id");
        modelBuilder.Entity<PlatformAdminRefreshToken>().Property(e => e.TokenHash).HasColumnName("token_hash");
        modelBuilder.Entity<PlatformAdminRefreshToken>().Property(e => e.ExpiresAt).HasColumnName("expires_at");
        modelBuilder.Entity<PlatformAdminRefreshToken>().Property(e => e.RevokedAt).HasColumnName("revoked_at").IsConcurrencyToken();
        modelBuilder.Entity<PlatformAdminRefreshToken>().Property(e => e.ReplacedByTokenId).HasColumnName("replaced_by_token_id");
        modelBuilder.Entity<PlatformAdminRefreshToken>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformAdminRefreshToken>().HasIndex(e => e.TokenHash).IsUnique();
        modelBuilder.Entity<PlatformAdminRefreshToken>().HasOne<PlatformAdmin>()
            .WithMany()
            .HasForeignKey(e => e.PlatformAdminId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TenantFeatureFlag>().ToTable("tenant_feature_flags");
        modelBuilder.Entity<TenantFeatureFlag>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantFeatureFlag>().Property(e => e.FeatureKey).HasColumnName("feature_key");
        modelBuilder.Entity<TenantFeatureFlag>().Property(e => e.Enabled).HasColumnName("enabled");
        modelBuilder.Entity<TenantFeatureFlag>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<TenantFeatureFlag>()
            .HasKey(f => new { f.TenantId, f.FeatureKey });

        modelBuilder.Entity<TenantPaymentGatewayConfig>().ToTable("tenant_payment_gateway_configs");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.ConfigurationPurpose).HasColumnName("configuration_purpose");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.ServiceLabel).HasColumnName("service_label");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.ApiBaseUrl).HasColumnName("api_base_url");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.ApiUsername).HasColumnName("api_username");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.ApiPassword).HasColumnName("api_password");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.XAuth).HasColumnName("x_auth");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.WebhookUrl).HasColumnName("webhook_url");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.IsThirdPartyPaymentActive).HasColumnName("is_third_party_payment_active");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<WebhookSubscription>().ToTable("webhook_subscriptions");
        modelBuilder.Entity<WebhookDeliveryAttempt>().ToTable("webhook_delivery_attempts");
        modelBuilder.Entity<AuditLog>().ToTable("audit_logs");
        modelBuilder.Entity<AuditLog>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<AuditLog>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<AuditLog>().Property(e => e.TableName).HasColumnName("table_name");
        modelBuilder.Entity<AuditLog>().Property(e => e.RowId).HasColumnName("row_id");
        modelBuilder.Entity<AuditLog>().Property(e => e.Operation).HasColumnName("operation");
        modelBuilder.Entity<AuditLog>().Property(e => e.ActorUserId).HasColumnName("actor_user_id");
        modelBuilder.Entity<AuditLog>().Property(e => e.ActorType).HasColumnName("actor_type");
        modelBuilder.Entity<AuditLog>().Property(e => e.ActorIp).HasColumnName("actor_ip").HasColumnType("inet");
        modelBuilder.Entity<AuditLog>().Property(e => e.OldData).HasColumnName("old_data").HasColumnType("jsonb");
        modelBuilder.Entity<AuditLog>().Property(e => e.NewData).HasColumnName("new_data").HasColumnType("jsonb");
        modelBuilder.Entity<AuditLog>().Property(e => e.CorrelationId).HasColumnName("correlation_id");
        modelBuilder.Entity<AuditLog>().Property(e => e.RequestId).HasColumnName("request_id");
        modelBuilder.Entity<AuditLog>().Property(e => e.DeviceInfo).HasColumnName("device_info");
        modelBuilder.Entity<AuditLog>().Property(e => e.OccurredAt).HasColumnName("occurred_at");

        modelBuilder.Entity<Venue>().Property(v => v.VenueType).HasConversion<string>();
        modelBuilder.Entity<StaffRole>().Property(r => r.FunctionalGroup).HasConversion<string>();
        modelBuilder.Entity<ShiftAssignment>().Property(a => a.Status).HasConversion(
            status => status == AssignmentStatus.NoShow ? "no_show" : status.ToString().ToLowerInvariant(),
            status => status == "no_show" ? AssignmentStatus.NoShow : Enum.Parse<AssignmentStatus>(status, true));
        modelBuilder.Entity<ShiftSwapRequest>().Property(s => s.Status).HasConversion<string>();
        modelBuilder.Entity<TimeOffRequest>().Property(t => t.Status).HasConversion<string>();
        modelBuilder.Entity<UserAccount>().Property(u => u.Role).HasConversion<string>();
        modelBuilder.Entity<ApiKey>().Property(k => k.Role).HasConversion<string>();
        modelBuilder.Entity<Promotion>().Property(p => p.DiscountType).HasConversion<string>();
        modelBuilder.Entity<StaffMember>().Property(s => s.EmploymentStatus).HasConversion<string>();
        modelBuilder.Entity<StaffMember>().Property(s => s.EmploymentType).HasConversion<string>();
        modelBuilder.Entity<StaffCompensation>().Property(c => c.PayType).HasConversion<string>();
        modelBuilder.Entity<TenantPayPeriodConfig>().Property(c => c.PeriodType).HasConversion<string>();
        modelBuilder.Entity<PayrollRun>().Property(r => r.Status).HasConversion<string>();
        modelBuilder.Entity<PayrollLineItem>().Property(l => l.PayTypeSnapshot).HasConversion<string>();
        modelBuilder.Entity<PayrollFilingBatch>().Property(batch => batch.Status).HasConversion<string>();
        modelBuilder.Entity<Payment>().Property(p => p.Status).HasConversion<string>();
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(c => c.Provider).HasConversion<string>();
        modelBuilder.Entity<TenantIntegrationConfig>().ToTable("tenant_integration_configs");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.IntegrationType).HasColumnName("integration_type");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.ConfigJson).HasColumnName("config_json").HasColumnType("jsonb");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantIntegrationConfig>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        // Platform billing entities (053)
        modelBuilder.Entity<PlatformSubscriptionPlan>().ToTable("platform_subscription_plans");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.PlanKey).HasColumnName("plan_key");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.DisplayName).HasColumnName("display_name");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.Description).HasColumnName("description");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.MonthlyPrice).HasColumnName("monthly_price");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.AnnualPrice).HasColumnName("annual_price");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.PlanType).HasColumnName("plan_type");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.TrialDays).HasColumnName("trial_days");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.DiscountType).HasColumnName("discount_type");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.DiscountValue).HasColumnName("discount_value");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.MaxVenues).HasColumnName("max_venues");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.MaxStaff).HasColumnName("max_staff");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.SortOrder).HasColumnName("sort_order");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformSubscriptionPlan>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<TenantSubscription>().ToTable("tenant_subscriptions");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.PlanId).HasColumnName("plan_id");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.BillingCycle).HasColumnName("billing_cycle");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.CurrentPeriodStart).HasColumnName("current_period_start");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.CurrentPeriodEnd).HasColumnName("current_period_end");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.CancelledAt).HasColumnName("cancelled_at");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.CancelAtPeriodEnd).HasColumnName("cancel_at_period_end");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.PendingPlanId).HasColumnName("pending_plan_id");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.PendingBillingCycle).HasColumnName("pending_billing_cycle");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.LastPaymentAt).HasColumnName("last_payment_at");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.LastPaymentReference).HasColumnName("last_payment_reference");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.TrialStartedAt).HasColumnName("trial_started_at");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.NextPaymentAttempt).HasColumnName("next_payment_attempt");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.AutoRenew).HasColumnName("auto_renew");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.TenantPaymentMethod).HasColumnName("tenant_payment_method");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.TenantPaymentPhone).HasColumnName("tenant_payment_phone");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.TenantPaymentNetwork).HasColumnName("tenant_payment_network");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.TenantPaymentEmail).HasColumnName("tenant_payment_email");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.TenantPaymentReturnUrl).HasColumnName("tenant_payment_return_url");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantSubscription>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<TenantSubscription>().HasOne(e => e.Plan).WithMany().HasForeignKey(e => e.PlanId);
        modelBuilder.Entity<TenantSubscription>().HasOne(e => e.PendingPlan).WithMany().HasForeignKey(e => e.PendingPlanId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PlatformSubscriptionInvoice>().ToTable("platform_subscription_invoices");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.SubscriptionId).HasColumnName("subscription_id");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.Purpose).HasColumnName("purpose");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.GatewayConfigId).HasColumnName("gateway_config_id");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.PaymentReference).HasColumnName("payment_reference");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.ProviderReference).HasColumnName("provider_reference");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.PaymentMethod).HasColumnName("payment_method");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.PaymentPhone).HasColumnName("payment_phone");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.PaymentNetwork).HasColumnName("payment_network");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.FailureReason).HasColumnName("failure_reason");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.ManualReconciledBy).HasColumnName("manual_reconciled_by");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.ManualReconciledAt).HasColumnName("manual_reconciled_at");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.ManualReconciliationReference).HasColumnName("manual_reconciliation_reference");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.DueDate).HasColumnName("due_date");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.PaidAt).HasColumnName("paid_at");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<PlatformSubscriptionInvoice>().HasOne(e => e.Subscription).WithMany().HasForeignKey(e => e.SubscriptionId);

        modelBuilder.Entity<PlatformBillingConfig>().ToTable("platform_billing_config");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.ConfigKey).HasColumnName("config_key");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.ApiBaseUrl).HasColumnName("api_base_url");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.ApiUsername).HasColumnName("api_username");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.ApiPassword).HasColumnName("api_password");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.MerchantCode).HasColumnName("merchant_code");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PayoutApiUsername).HasColumnName("payout_api_username");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PayoutApiPassword).HasColumnName("payout_api_password");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PayoutXAuth).HasColumnName("payout_x_auth");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PayoutPartnerCode).HasColumnName("payout_partner_code");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PayoutAccountType).HasColumnName("payout_account_type");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PayoutAccountName).HasColumnName("payout_account_name");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PayoutAccountNumberProtected).HasColumnName("payout_account_number_protected");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.SettlementMode).HasColumnName("settlement_mode");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.WebhookUrl).HasColumnName("webhook_url");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.StrictModuleEntitlementEnforcement).HasColumnName("strict_module_entitlement_enforcement");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.EntitlementUiMode).HasColumnName("entitlement_ui_mode");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.UsageBillingMode).HasColumnName("usage_billing_mode");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.PublicStorefrontBypass).HasColumnName("public_storefront_bypass");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformBillingConfig>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<PlatformSettlementConfig>().ToTable("platform_settlement_config");
        modelBuilder.Entity<PlatformSettlementConfig>().HasKey(e => e.ConfigKey);
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.ConfigKey).HasColumnName("config_key");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.PayoutPartnerCode).HasColumnName("payout_partner_code");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.PayoutPartnerName).HasColumnName("payout_partner_name");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.PayoutAccountType).HasColumnName("payout_account_type");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.PayoutAccountName).HasColumnName("payout_account_name");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.PayoutAccountNumberProtected).HasColumnName("payout_account_number_protected");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.SettlementMode).HasColumnName("settlement_mode");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformSettlementConfig>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        // Tenant payment accounts (collection + payout)
        modelBuilder.Entity<TenantPaymentAccount>().ToTable("tenant_payment_accounts");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.CollectionAccountId).HasColumnName("collection_account_id");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.CollectionBalance).HasColumnName("collection_balance");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.CollectionAvailableBalance).HasColumnName("collection_available_balance");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.CollectionCurrency).HasColumnName("collection_currency");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutAccountId).HasColumnName("payout_account_id");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutBalance).HasColumnName("payout_balance");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutAvailableBalance).HasColumnName("payout_available_balance");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutCurrency).HasColumnName("payout_currency");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutPartnerCode).HasColumnName("payout_partner_code");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutAccountType).HasColumnName("payout_account_type");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutAccountName).HasColumnName("payout_account_name");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutAccountNumberProtected).HasColumnName("payout_account_number_protected");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.SettlementMode).HasColumnName("settlement_mode");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.SettlementAdminApproved).HasColumnName("settlement_admin_approved");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.PayoutGatewayConfigId).HasColumnName("payout_gateway_config_id");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.LastSyncedAt).HasColumnName("last_synced_at");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.Metadata).HasColumnType("jsonb");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantPaymentAccount>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<TenantPaymentBeneficiary>().ToTable("tenant_payment_beneficiaries");
        modelBuilder.Entity<TenantPaymentBeneficiary>().HasKey(e => e.Id);
        modelBuilder.Entity<TenantPaymentBeneficiary>()
            .HasIndex(e => new { e.TenantId, e.IsActive, e.Label });
        modelBuilder.Entity<TenantPaymentBeneficiary>()
            .HasIndex(e => new { e.TenantId, e.StaffMemberId })
            .IsUnique()
            .HasFilter("staff_member_id IS NOT NULL");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.StaffMemberId).HasColumnName("staff_member_id");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.Category).HasColumnName("category");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.Label).HasColumnName("label");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.PaypartnerCode).HasColumnName("paypartner_code");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.AccountType).HasColumnName("account_type");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.AccountName).HasColumnName("account_name");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.AccountNumberProtected).HasColumnName("account_number_protected");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.AccountNumberMasked).HasColumnName("account_number_masked");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantPaymentBeneficiary>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<TenantPaymentPayout>().ToTable("tenant_payment_payouts");
        modelBuilder.Entity<TenantPaymentPayout>().HasKey(e => e.Id);
        modelBuilder.Entity<TenantPaymentPayout>().HasIndex(e => new { e.TenantId, e.IdempotencyKey }).IsUnique();
        modelBuilder.Entity<TenantPaymentPayout>().HasIndex(e => e.TransactionId).IsUnique();
        modelBuilder.Entity<TenantPaymentPayout>().HasIndex(e => new { e.TenantId, e.BeneficiaryId });
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.GatewayConfigId).HasColumnName("gateway_config_id");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.VenueId).HasColumnName("venue_id");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.BeneficiaryId).HasColumnName("beneficiary_id");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.IdempotencyKey).HasColumnName("idempotency_key");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.TransactionId).HasColumnName("transaction_id");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.ProviderReference).HasColumnName("provider_reference");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.EganowReferenceNo).HasColumnName("eganow_reference_no");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.PaypartnerCode).HasColumnName("paypartner_code");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.AccountType).HasColumnName("account_type");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.AccountName).HasColumnName("account_name");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.AccountNumberMasked).HasColumnName("account_number_masked");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.Narration).HasColumnName("narration");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.FailureReason).HasColumnName("failure_reason");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.InitiatedBy).HasColumnName("initiated_by");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<TenantPaymentPayout>().Property(e => e.CompletedAt).HasColumnName("completed_at");

        modelBuilder.Entity<TenantPaymentSettlement>().ToTable("tenant_payment_settlements");
        modelBuilder.Entity<TenantPaymentSettlement>().HasKey(e => e.Id);
        modelBuilder.Entity<TenantPaymentSettlement>().HasIndex(e => new { e.TenantId, e.PaymentId }).IsUnique();
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.PaymentId).HasColumnName("payment_id");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.TransferReference).HasColumnName("transfer_reference");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.PayoutId).HasColumnName("payout_id");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.FailureReason).HasColumnName("failure_reason");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantPaymentSettlement>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<PlatformPaymentPayout>().ToTable("platform_payment_payouts");
        modelBuilder.Entity<PlatformPaymentPayout>().HasKey(e => e.Id);
        modelBuilder.Entity<PlatformPaymentPayout>().HasIndex(e => e.IdempotencyKey).IsUnique();
        modelBuilder.Entity<PlatformPaymentPayout>().HasIndex(e => e.TransactionId).IsUnique();
        modelBuilder.Entity<PlatformPaymentPayout>().HasIndex(e => e.SourceInvoiceId);
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.IdempotencyKey).HasColumnName("idempotency_key");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.SourceInvoiceId).HasColumnName("source_invoice_id");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.SourceTenantId).HasColumnName("source_tenant_id");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.TransactionId).HasColumnName("transaction_id");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.Provider).HasColumnName("provider");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.ProviderReference).HasColumnName("provider_reference");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.EganowReferenceNo).HasColumnName("eganow_reference_no");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.PaypartnerCode).HasColumnName("paypartner_code");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.AccountType).HasColumnName("account_type");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.AccountName).HasColumnName("account_name");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.AccountNumberMasked).HasColumnName("account_number_masked");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.Narration).HasColumnName("narration");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.FailureReason).HasColumnName("failure_reason");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.InitiatedBy).HasColumnName("initiated_by");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<PlatformPaymentPayout>().Property(e => e.CompletedAt).HasColumnName("completed_at");

        modelBuilder.Entity<PlatformAccountTransfer>().ToTable("platform_account_transfers");
        modelBuilder.Entity<PlatformAccountTransfer>().HasKey(e => e.Id);
        modelBuilder.Entity<PlatformAccountTransfer>().HasIndex(e => e.SourceInvoiceId).IsUnique();
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.SourceInvoiceId).HasColumnName("source_invoice_id");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.ProviderReference).HasColumnName("provider_reference");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.FailureReason).HasColumnName("failure_reason");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.CompletedAt).HasColumnName("completed_at");
        modelBuilder.Entity<PlatformAccountTransfer>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        // Tenant account transfers (internal collection → Payout)
        modelBuilder.Entity<TenantAccountTransfer>().ToTable("tenant_account_transfers");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.FromAccountType).HasColumnName("from_account_type");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.ToAccountType).HasColumnName("to_account_type");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.ProviderReference).HasColumnName("provider_reference");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.FailureReason).HasColumnName("failure_reason");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.InitiatedBy).HasColumnName("initiated_by");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.CompletedAt).HasColumnName("completed_at");
        modelBuilder.Entity<TenantAccountTransfer>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        // Platform module billing catalog
        modelBuilder.Entity<PlatformModule>().ToTable("platform_modules");
        modelBuilder.Entity<PlatformModule>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformModule>().Property(e => e.ModuleKey).HasColumnName("module_key");
        modelBuilder.Entity<PlatformModule>().Property(e => e.DisplayName).HasColumnName("display_name");
        modelBuilder.Entity<PlatformModule>().Property(e => e.Description).HasColumnName("description");
        modelBuilder.Entity<PlatformModule>().Property(e => e.Category).HasColumnName("category");
        modelBuilder.Entity<PlatformModule>().Property(e => e.IsAddon).HasColumnName("is_addon");
        modelBuilder.Entity<PlatformModule>().Property(e => e.DefaultMonthlyPrice).HasColumnName("default_monthly_price");
        modelBuilder.Entity<PlatformModule>().Property(e => e.DefaultAnnualPrice).HasColumnName("default_annual_price");
        modelBuilder.Entity<PlatformModule>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<PlatformModule>().Property(e => e.UsageUnit).HasColumnName("usage_unit");
        modelBuilder.Entity<PlatformModule>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<PlatformModule>().Property(e => e.SortOrder).HasColumnName("sort_order");
        modelBuilder.Entity<PlatformModule>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<PlatformModule>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformModule>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<PlatformBundle>().ToTable("platform_bundles");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.BundleKey).HasColumnName("bundle_key");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.DisplayName).HasColumnName("display_name");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.Description).HasColumnName("description");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.SortOrder).HasColumnName("sort_order");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformBundle>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<PlatformBundleModule>().ToTable("platform_bundle_modules");
        modelBuilder.Entity<PlatformBundleModule>().HasKey(e => new { e.BundleId, e.ModuleId });
        modelBuilder.Entity<PlatformBundleModule>().Property(e => e.BundleId).HasColumnName("bundle_id");
        modelBuilder.Entity<PlatformBundleModule>().Property(e => e.ModuleId).HasColumnName("module_id");
        modelBuilder.Entity<PlatformBundleModule>().Property(e => e.IncludedByDefault).HasColumnName("included_by_default");
        modelBuilder.Entity<PlatformBundleModule>().Property(e => e.CreatedAt).HasColumnName("created_at");

        modelBuilder.Entity<PlatformPlanBundle>().ToTable("platform_plan_bundles");
        modelBuilder.Entity<PlatformPlanBundle>().HasKey(e => new { e.PlanId, e.BundleId });
        modelBuilder.Entity<PlatformPlanBundle>().Property(e => e.PlanId).HasColumnName("plan_id");
        modelBuilder.Entity<PlatformPlanBundle>().Property(e => e.BundleId).HasColumnName("bundle_id");
        modelBuilder.Entity<PlatformPlanBundle>().Property(e => e.CreatedAt).HasColumnName("created_at");

        modelBuilder.Entity<PlatformPlanModuleEntitlement>().ToTable("platform_plan_module_entitlements");
        modelBuilder.Entity<PlatformPlanModuleEntitlement>().HasKey(e => new { e.PlanId, e.ModuleId });
        modelBuilder.Entity<PlatformPlanModuleEntitlement>().Property(e => e.PlanId).HasColumnName("plan_id");
        modelBuilder.Entity<PlatformPlanModuleEntitlement>().Property(e => e.ModuleId).HasColumnName("module_id");
        modelBuilder.Entity<PlatformPlanModuleEntitlement>().Property(e => e.EntitlementSource).HasColumnName("entitlement_source");
        modelBuilder.Entity<PlatformPlanModuleEntitlement>().Property(e => e.CreatedAt).HasColumnName("created_at");

        modelBuilder.Entity<TenantModuleSubscription>().ToTable("tenant_module_subscriptions");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.ModuleId).HasColumnName("module_id");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.Source).HasColumnName("source");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.BillingCycle).HasColumnName("billing_cycle");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.StartsAt).HasColumnName("starts_at");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.EndsAt).HasColumnName("ends_at");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.CancelledAt).HasColumnName("cancelled_at");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantModuleSubscription>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<TenantModuleSubscription>().HasOne(e => e.Module).WithMany().HasForeignKey(e => e.ModuleId);

        modelBuilder.Entity<TenantModuleAddonRequest>().ToTable("tenant_module_addon_requests");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.ModuleId).HasColumnName("module_id");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.Reason).HasColumnName("reason");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.ReviewedBy).HasColumnName("reviewed_by");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TenantModuleAddonRequest>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<TenantModuleAddonRequest>().HasOne(e => e.Module).WithMany().HasForeignKey(e => e.ModuleId);

        modelBuilder.Entity<PlatformUsageMeterDefinition>().ToTable("platform_usage_meter_definitions");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.MeterKey).HasColumnName("meter_key");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.DisplayName).HasColumnName("display_name");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.ModuleKey).HasColumnName("module_key");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.Unit).HasColumnName("unit");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.Aggregation).HasColumnName("aggregation");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<PlatformUsageMeterDefinition>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<TenantUsageRecord>().ToTable("tenant_usage_records");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.MeterKey).HasColumnName("meter_key");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.Quantity).HasColumnName("quantity");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.OccurredAt).HasColumnName("occurred_at");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.PeriodStart).HasColumnName("period_start");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.PeriodEnd).HasColumnName("period_end");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.SourceType).HasColumnName("source_type");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.SourceId).HasColumnName("source_id");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<TenantUsageRecord>().Property(e => e.CreatedAt).HasColumnName("created_at");

        modelBuilder.Entity<TenantUsagePeriodAggregate>().ToTable("tenant_usage_period_aggregates");
        modelBuilder.Entity<TenantUsagePeriodAggregate>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TenantUsagePeriodAggregate>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TenantUsagePeriodAggregate>().Property(e => e.MeterKey).HasColumnName("meter_key");
        modelBuilder.Entity<TenantUsagePeriodAggregate>().Property(e => e.PeriodStart).HasColumnName("period_start");
        modelBuilder.Entity<TenantUsagePeriodAggregate>().Property(e => e.PeriodEnd).HasColumnName("period_end");
        modelBuilder.Entity<TenantUsagePeriodAggregate>().Property(e => e.Quantity).HasColumnName("quantity");
        modelBuilder.Entity<TenantUsagePeriodAggregate>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().ToTable("platform_subscription_invoice_lines");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.InvoiceId).HasColumnName("invoice_id");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.LineType).HasColumnName("line_type");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.ModuleKey).HasColumnName("module_key");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.MeterKey).HasColumnName("meter_key");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.Description).HasColumnName("description");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.Quantity).HasColumnName("quantity");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.UnitAmount).HasColumnName("unit_amount");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.IsBillable).HasColumnName("is_billable");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<PlatformSubscriptionInvoiceLine>().Property(e => e.CreatedAt).HasColumnName("created_at");

        // Payout config fields on TenantPaymentGatewayConfig
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.PayoutApiUsername).HasColumnName("payout_api_username");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.PayoutApiPassword).HasColumnName("payout_api_password");
        modelBuilder.Entity<TenantPaymentGatewayConfig>().Property(e => e.PayoutXAuth).HasColumnName("payout_x_auth");

        // ─── Meal Booking Entities ───────────────────────────────────────────
        // ContractEntity
        modelBuilder.Entity<ContractEntity>().ToTable("contract_entities");
        modelBuilder.Entity<ContractEntity>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<ContractEntity>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<ContractEntity>().Property(e => e.ContractMealPlanId).HasColumnName("contract_meal_plan_id");
        modelBuilder.Entity<ContractEntity>().Property(e => e.Name).HasColumnName("name");
        modelBuilder.Entity<ContractEntity>().Property(e => e.EntityType).HasConversion<string>().HasColumnName("entity_type");
        modelBuilder.Entity<ContractEntity>().Property(e => e.BillingMode).HasConversion<string>().HasColumnName("billing_mode");
        modelBuilder.Entity<ContractEntity>().Property(e => e.CreditLimit).HasColumnName("credit_limit");
        modelBuilder.Entity<ContractEntity>().Property(e => e.CreditBalance).HasColumnName("credit_balance");
        modelBuilder.Entity<ContractEntity>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<ContractEntity>().Property(e => e.PayAsYouEatCollectionDays).HasColumnName("pay_as_you_eat_collection_days");
        modelBuilder.Entity<ContractEntity>().Property(e => e.AllowanceAmount).HasColumnName("allowance_amount");
        modelBuilder.Entity<ContractEntity>().Property(e => e.AllowancePeriod).HasConversion<string>().HasColumnName("allowance_period");
        modelBuilder.Entity<ContractEntity>().Property(e => e.AllowExcessCopay).HasColumnName("allow_excess_copay");
        modelBuilder.Entity<ContractEntity>().Property(e => e.CutoffHoursBefore).HasColumnName("cutoff_hours_before");
        modelBuilder.Entity<ContractEntity>().Property(e => e.MealTimesPerWeek).HasColumnName("meal_times_per_week");
        modelBuilder.Entity<ContractEntity>().Property(e => e.MealTimesPerMonth).HasColumnName("meal_times_per_month");
        modelBuilder.Entity<ContractEntity>().Property(e => e.ActiveDays).HasColumnName("active_days");
        modelBuilder.Entity<ContractEntity>().Property(e => e.AdminName).HasColumnName("admin_name");
        modelBuilder.Entity<ContractEntity>().Property(e => e.AdminEmail).HasColumnName("admin_email");
        modelBuilder.Entity<ContractEntity>().Property(e => e.AdminPhone).HasColumnName("admin_phone");
        modelBuilder.Entity<ContractEntity>().Property(e => e.ContactAddress).HasColumnName("contact_address");
        modelBuilder.Entity<ContractEntity>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<ContractEntity>().Property(e => e.Metadata).HasColumnType("jsonb");
        modelBuilder.Entity<ContractEntity>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<ContractEntity>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<ContractEntity>()
            .HasOne(e => e.ContractMealPlan).WithMany(plan => plan.ContractEntities)
            .HasForeignKey(e => new { e.TenantId, e.ContractMealPlanId })
            .HasPrincipalKey(plan => new { plan.TenantId, plan.Id })
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<EntityContractProposal>().ToTable("entity_contract_proposals");
        modelBuilder.Entity<EntityContractProposal>().HasKey(e => e.Id);
        modelBuilder.Entity<EntityContractProposal>().HasIndex(e => new { e.TenantId, e.ContractEntityId, e.CreatedAt });
        modelBuilder.Entity<EntityContractProposal>().HasIndex(e => new { e.TenantId, e.ContractEntityId })
            .IsUnique().HasFilter("status = 'PENDING'");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.TermsJson).HasColumnName("terms_json").HasColumnType("jsonb");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.ReviewNote).HasColumnName("review_note");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<EntityContractProposal>().Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
        modelBuilder.Entity<EntityContractProposal>()
            .HasOne<ContractEntity>()
            .WithMany()
            .HasForeignKey(e => new { e.TenantId, e.ContractEntityId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id })
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<MealPortalOtpChallenge>().ToTable("meal_portal_otp_challenges");
        modelBuilder.Entity<MealPortalOtpChallenge>().HasKey(e => e.Id);
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.MemberId).HasColumnName("member_id");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.AccessLinkId).HasColumnName("access_link_id");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.Channel).HasColumnName("channel");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.CodeHash).HasColumnName("code_hash");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.CodeSalt).HasColumnName("code_salt");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.CodeExpiresAt).HasColumnName("code_expires_at");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.AttemptCount).HasColumnName("attempt_count");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.VerifiedAt).HasColumnName("verified_at");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.PortalTokenHash).HasColumnName("portal_token_hash");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.PortalTokenExpiresAt).HasColumnName("portal_token_expires_at");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.SubmissionUsedAt).HasColumnName("submission_used_at");
        modelBuilder.Entity<MealPortalOtpChallenge>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<MealPortalOtpChallenge>().HasIndex(e => new { e.TenantId, e.MemberId, e.CreatedAt });
        modelBuilder.Entity<MealPortalOtpChallenge>().HasIndex(e => e.PortalTokenHash).IsUnique();
        modelBuilder.Entity<MealPortalOtpChallenge>()
            .HasIndex(e => new { e.AccessLinkId, e.MemberId })
            .IsUnique()
            .HasFilter("submission_used_at IS NOT NULL");

        modelBuilder.Entity<EntityAdminAccessLink>().ToTable("entity_admin_access_links");
        modelBuilder.Entity<EntityAdminAccessLink>().HasKey(e => e.Id);
        modelBuilder.Entity<EntityAdminAccessLink>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<EntityAdminAccessLink>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityAdminAccessLink>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<EntityAdminAccessLink>().Property(e => e.TokenHash).HasColumnName("token_hash");
        modelBuilder.Entity<EntityAdminAccessLink>().Property(e => e.ExpiresAt).HasColumnName("expires_at");
        modelBuilder.Entity<EntityAdminAccessLink>().Property(e => e.RevokedAt).HasColumnName("revoked_at");
        modelBuilder.Entity<EntityAdminAccessLink>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<EntityAdminAccessLink>().HasIndex(e => e.TokenHash).IsUnique();
        modelBuilder.Entity<EntityAdminAccessLink>().HasIndex(e => new { e.TenantId, e.ContractEntityId, e.CreatedAt });

        modelBuilder.Entity<EntityAdminOtpChallenge>().ToTable("entity_admin_otp_challenges");
        modelBuilder.Entity<EntityAdminOtpChallenge>().HasKey(e => e.Id);
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.AccessLinkId).HasColumnName("access_link_id");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.Channel).HasColumnName("channel");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.CodeHash).HasColumnName("code_hash");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.CodeSalt).HasColumnName("code_salt");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.CodeExpiresAt).HasColumnName("code_expires_at");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.AttemptCount).HasColumnName("attempt_count");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.VerifiedAt).HasColumnName("verified_at");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.SessionTokenHash).HasColumnName("session_token_hash");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.SessionTokenExpiresAt).HasColumnName("session_token_expires_at");
        modelBuilder.Entity<EntityAdminOtpChallenge>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<EntityAdminOtpChallenge>().HasIndex(e => new { e.TenantId, e.AccessLinkId, e.CreatedAt });
        modelBuilder.Entity<EntityAdminOtpChallenge>().HasIndex(e => e.SessionTokenHash).IsUnique();

        // ContractMealPlan
        modelBuilder.Entity<ContractMealPlan>().ToTable("contract_meal_plans");
        modelBuilder.Entity<ContractMealPlan>().HasAlternateKey(plan => new { plan.TenantId, plan.Id });
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.Id).HasColumnName("id");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.Name).HasColumnName("name");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.Description).HasColumnName("description");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.EntityType).HasConversion<string>().HasColumnName("entity_type");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.BillingMode).HasConversion<string>().HasColumnName("billing_mode");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.CreditLimit).HasColumnName("credit_limit");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.Currency).HasColumnName("currency");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.AllowanceAmount).HasColumnName("allowance_amount");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.AllowancePeriod).HasConversion<string>().HasColumnName("allowance_period");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.AllowExcessCopay).HasColumnName("allow_excess_copay");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.CutoffHoursBefore).HasColumnName("cutoff_hours_before");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.MealTimesPerWeek).HasColumnName("meal_times_per_week");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.MealTimesPerMonth).HasColumnName("meal_times_per_month");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.ActiveDays).HasColumnName("active_days");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<ContractMealPlan>().Property(plan => plan.UpdatedAt).HasColumnName("updated_at");

        // EntityMember
        modelBuilder.Entity<EntityMember>().ToTable("entity_members");
        modelBuilder.Entity<EntityMember>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<EntityMember>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<EntityMember>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityMember>().Property(e => e.ExternalId).HasColumnName("external_id");
        modelBuilder.Entity<EntityMember>().Property(e => e.FirstName).HasColumnName("first_name");
        modelBuilder.Entity<EntityMember>().Property(e => e.LastName).HasColumnName("last_name");
        modelBuilder.Entity<EntityMember>().Property(e => e.Email).HasColumnName("email");
        modelBuilder.Entity<EntityMember>().Property(e => e.Phone).HasColumnName("phone");
        modelBuilder.Entity<EntityMember>().Property(e => e.Department).HasColumnName("department");
        modelBuilder.Entity<EntityMember>().Property(e => e.ShiftPattern).HasColumnName("shift_pattern");
        modelBuilder.Entity<EntityMember>().Property(e => e.Relationship).HasColumnName("relationship");
        modelBuilder.Entity<EntityMember>().Property(e => e.AgeCategory).HasColumnName("age_category");
        modelBuilder.Entity<EntityMember>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<EntityMember>().Property(e => e.PersonalAllowanceAmount).HasColumnName("personal_allowance_amount");
        modelBuilder.Entity<EntityMember>().Property(e => e.PersonalAllowancePeriod).HasConversion<string>().HasColumnName("personal_allowance_period");
        modelBuilder.Entity<EntityMember>().Property(e => e.PersonalMealCountLimit).HasColumnName("personal_meal_count_limit");
        modelBuilder.Entity<EntityMember>().Property(e => e.OrderingToken).HasColumnName("ordering_token");
        modelBuilder.Entity<EntityMember>().Property(e => e.TokenExpiresAt).HasColumnName("token_expires_at");
        modelBuilder.Entity<EntityMember>().Property(e => e.Metadata).HasColumnType("jsonb");
        modelBuilder.Entity<EntityMember>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<EntityMember>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<EntityMember>().HasOne(e => e.ContractEntity).WithMany(c => c.Members).HasForeignKey(e => e.ContractEntityId);

        // MemberPreferences
        modelBuilder.Entity<MemberPreferences>().ToTable("member_preferences");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.MemberId).HasColumnName("member_id");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.IsVegetarian).HasColumnName("is_vegetarian");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.IsVegan).HasColumnName("is_vegan");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.IsHalal).HasColumnName("is_halal");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.SaltLevel).HasColumnName("salt_level");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.PepperLevel).HasColumnName("pepper_level");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.NoOnions).HasColumnName("no_onions");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.NoGarlic).HasColumnName("no_garlic");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.NoDairy).HasColumnName("no_dairy");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.NoGluten).HasColumnName("no_gluten");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.NoNuts).HasColumnName("no_nuts");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.ExtraPortion).HasColumnName("extra_portion");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.Allergies).HasColumnName("allergies");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.Notes).HasColumnName("notes");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<MemberPreferences>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<MemberPreferences>().HasOne(e => e.Member).WithOne(m => m.Preferences).HasForeignKey<MemberPreferences>(e => e.MemberId);

        // MealPlanSchedule
        modelBuilder.Entity<MealPlanSchedule>().ToTable("meal_plan_schedules");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.Name).HasColumnName("name");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.ValidFrom).HasColumnName("valid_from");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.ValidTo).HasColumnName("valid_to");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.ActiveDays).HasColumnName("active_days");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.MealType).HasColumnName("meal_type");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.ShiftPattern).HasColumnName("shift_pattern");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.MenuItems)
            .HasColumnType("jsonb")
            .HasConversion(
                v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                v => System.Text.Json.JsonSerializer.Deserialize<List<ScheduleMenuItem>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new List<ScheduleMenuItem>());
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.Metadata).HasColumnType("jsonb");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<MealPlanSchedule>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        modelBuilder.Entity<MealTypeOption>().ToTable("meal_type_options");
        modelBuilder.Entity<MealTypeOption>().HasKey(option => option.Id);
        modelBuilder.Entity<MealTypeOption>().HasIndex(option => new { option.TenantId, option.Code }).IsUnique();
        modelBuilder.Entity<MealTypeOption>().Property(option => option.Id).HasColumnName("id");
        modelBuilder.Entity<MealTypeOption>().Property(option => option.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<MealTypeOption>().Property(option => option.Code).HasColumnName("code");
        modelBuilder.Entity<MealTypeOption>().Property(option => option.DisplayName).HasColumnName("display_name");
        modelBuilder.Entity<MealTypeOption>().Property(option => option.SortOrder).HasColumnName("sort_order");
        modelBuilder.Entity<MealTypeOption>().Property(option => option.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<MealTypeOption>().Property(option => option.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<MealTypeOption>().Property(option => option.UpdatedAt).HasColumnName("updated_at");

        // MealOrder
        modelBuilder.Entity<MealOrder>().ToTable("meal_orders");
        modelBuilder.Entity<MealBookingFinanceSettings>().ToTable("meal_booking_finance_settings")
            .HasIndex(settings => settings.TenantId).IsUnique();
        modelBuilder.Entity<MealOrder>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<MealOrder>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<MealOrder>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<MealOrder>().Property(e => e.MemberId).HasColumnName("member_id");
        modelBuilder.Entity<MealOrder>().Property(e => e.TeamOrderRequestId).HasColumnName("team_order_request_id");
        modelBuilder.Entity<MealOrder>().Property(e => e.MealDate).HasColumnName("meal_date");
        modelBuilder.Entity<MealOrder>().Property(e => e.MealType).HasColumnName("meal_type");
        modelBuilder.Entity<MealOrder>().Property(e => e.MenuItemId).HasColumnName("menu_item_id");
        modelBuilder.Entity<MealOrder>().Property(e => e.MenuItemName).HasColumnName("menu_item_name");
        modelBuilder.Entity<MealOrder>().Property(e => e.Quantity).HasColumnName("quantity");
        modelBuilder.Entity<MealOrder>().Property(e => e.UnitPrice).HasColumnName("unit_price");
        modelBuilder.Entity<MealOrder>().Property(e => e.TotalPrice).HasColumnName("total_price");
        modelBuilder.Entity<MealOrder>().Property(e => e.Preferences)
            .HasColumnType("jsonb")
            .HasConversion(
                v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                v => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(v, (System.Text.Json.JsonSerializerOptions?)null));
        modelBuilder.Entity<MealOrder>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<MealOrder>().Property(e => e.CutoffTime).HasColumnName("cutoff_time");
        modelBuilder.Entity<MealOrder>().Property(e => e.ServedAt).HasColumnName("served_at");
        modelBuilder.Entity<MealOrder>().Property(e => e.ServedBy).HasColumnName("served_by");
        modelBuilder.Entity<MealOrder>().Property(e => e.EntityCoveredAmount).HasColumnName("entity_covered_amount");
        modelBuilder.Entity<MealOrder>().Property(e => e.MemberCopayAmount).HasColumnName("member_copay_amount");
        modelBuilder.Entity<MealOrder>().Property(e => e.CancelledAt).HasColumnName("cancelled_at");
        modelBuilder.Entity<MealOrder>().Property(e => e.CancellationReason).HasColumnName("cancellation_reason");
        modelBuilder.Entity<MealOrder>().Property(e => e.Metadata).HasColumnType("jsonb");
        modelBuilder.Entity<MealOrder>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<MealOrder>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<MealOrder>().HasOne(e => e.ContractEntity).WithMany().HasForeignKey(e => e.ContractEntityId);
        modelBuilder.Entity<MealOrder>().HasOne(e => e.Member).WithMany(m => m.Orders).HasForeignKey(e => e.MemberId);
        modelBuilder.Entity<MealOrder>().HasIndex(e => e.TeamOrderRequestId)
            .IsUnique().HasFilter("team_order_request_id IS NOT NULL");

        modelBuilder.Entity<TeamMealOrderRequest>().ToTable("team_meal_order_requests");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.MemberId).HasColumnName("member_id");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.RequestedByAccountId).HasColumnName("requested_by_account_id");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.MealDate).HasColumnName("meal_date");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.MealType).HasColumnName("meal_type");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.MenuItemId).HasColumnName("menu_item_id");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.MenuItemName).HasColumnName("menu_item_name");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.Quantity).HasColumnName("quantity");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.UnitPrice).HasColumnName("unit_price");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.TotalPrice).HasColumnName("total_price");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.ReviewedByAccountId).HasColumnName("reviewed_by_account_id");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.RejectionReason).HasColumnName("rejection_reason");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<TeamMealOrderRequest>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<TeamMealOrderRequest>().HasIndex(e => new { e.TenantId, e.MemberId, e.MealDate, e.Status });
        modelBuilder.Entity<TeamMealOrderRequest>().HasIndex(e => e.RequestedByAccountId);
        modelBuilder.Entity<TeamMealOrderRequest>().HasIndex(e => e.ReviewedByAccountId);

        // CreditLedgerEntry
        modelBuilder.Entity<CreditLedgerEntry>().ToTable("credit_ledger");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.JournalEntryId).HasColumnName("journal_entry_id");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.PaymentMethod).HasColumnName("payment_method");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.PaymentDueAt).HasColumnName("payment_due_at");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.TransactionType).HasColumnName("transaction_type");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.RunningBalance).HasColumnName("running_balance");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.ReferenceType).HasColumnName("reference_type");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.ReferenceId).HasColumnName("reference_id");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.Description).HasColumnName("description");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.InitiatedBy).HasColumnName("initiated_by");
        modelBuilder.Entity<CreditLedgerEntry>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<CreditLedgerEntry>().HasOne(e => e.ContractEntity).WithMany(c => c.LedgerEntries).HasForeignKey(e => e.ContractEntityId);

        modelBuilder.Entity<EntityCreditTopUpPayment>().ToTable("entity_credit_top_up_payments");
        modelBuilder.Entity<EntityCreditTopUpPayment>().HasKey(payment => payment.Id);
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.Id).HasColumnName("id");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.Provider).HasColumnName("provider");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.ProviderPaymentIntentId).HasColumnName("provider_payment_intent_id");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.Amount).HasColumnName("amount").HasPrecision(18, 4);
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.Currency).HasColumnName("currency");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.Status).HasColumnName("status");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.FailureReason).HasColumnName("failure_reason");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<EntityCreditTopUpPayment>().Property(payment => payment.SucceededAt).HasColumnName("succeeded_at");
        modelBuilder.Entity<EntityCreditTopUpPayment>().HasIndex(payment => new
        {
            payment.TenantId, payment.Provider, payment.ProviderPaymentIntentId
        }).IsUnique().HasFilter("provider_payment_intent_id IS NOT NULL");
        modelBuilder.Entity<EntityCreditTopUpPayment>().HasIndex(payment => new
        {
            payment.TenantId, payment.ContractEntityId, payment.CreatedAt
        });

        // EntityAccessLink
        modelBuilder.Entity<EntityAccessLink>().ToTable("entity_access_links");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.Token).HasColumnName("token");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.Name).HasColumnName("name");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.ValidFrom).HasColumnName("valid_from");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.ValidTo).HasColumnName("valid_to");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.MaxUses).HasColumnName("max_uses");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.CurrentUses).HasColumnName("current_uses");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.TargetShift).HasColumnName("target_shift");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.AllowedMealTypes).HasColumnName("allowed_meal_types");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<EntityAccessLink>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<EntityAccessLink>().HasOne(e => e.ContractEntity).WithMany().HasForeignKey(e => e.ContractEntityId);

        // EntityInvoice
        modelBuilder.Entity<EntityInvoice>().ToTable("entity_invoices");
        modelBuilder.Entity<EntityInvoice>().HasAlternateKey(invoice => new { invoice.TenantId, invoice.Id });
        modelBuilder.Entity<EntityInvoice>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.InvoiceNumber).HasColumnName("invoice_number");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.Amount).HasColumnName("amount");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.Currency).HasColumnName("currency");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.PeriodFrom).HasColumnName("period_from");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.PeriodTo).HasColumnName("period_to");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.LineItems)
            .HasColumnType("jsonb")
            .HasConversion(
                v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                v => System.Text.Json.JsonSerializer.Deserialize<List<InvoiceLineItem>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new List<InvoiceLineItem>());
        modelBuilder.Entity<EntityInvoice>().Property(e => e.Status).HasColumnName("status");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.DueDate).HasColumnName("due_date");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.PaidAt).HasColumnName("paid_at");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.PaymentReference).HasColumnName("payment_reference");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.Metadata).HasColumnType("jsonb");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<EntityInvoice>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<EntityInvoice>().HasOne(e => e.ContractEntity).WithMany(c => c.Invoices).HasForeignKey(e => e.ContractEntityId);

        // EntityInvoiceMealOrder
        modelBuilder.Entity<EntityInvoiceMealOrder>().ToTable("entity_invoice_meal_orders");
        modelBuilder.Entity<EntityInvoiceMealOrder>().HasKey(link => new { link.TenantId, link.InvoiceId, link.MealOrderId });
        modelBuilder.Entity<EntityInvoiceMealOrder>().Property(link => link.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<EntityInvoiceMealOrder>().Property(link => link.InvoiceId).HasColumnName("invoice_id");
        modelBuilder.Entity<EntityInvoiceMealOrder>().Property(link => link.MealOrderId).HasColumnName("meal_order_id");
        modelBuilder.Entity<EntityInvoiceMealOrder>()
            .HasOne(link => link.Invoice).WithMany(invoice => invoice.MealOrderLinks)
            .HasForeignKey(link => new { link.TenantId, link.InvoiceId })
            .HasPrincipalKey(invoice => new { invoice.TenantId, invoice.Id })
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<EntityInvoiceMealOrder>()
            .HasOne(link => link.MealOrder).WithMany()
            .HasForeignKey(link => new { link.TenantId, link.MealOrderId })
            .HasPrincipalKey(order => new { order.TenantId, order.Id })
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MealOrder>().HasAlternateKey(order => new { order.TenantId, order.Id });

        // CustomerAccount (058) — storefront self-service login identity
        modelBuilder.Entity<CustomerAccount>().ToTable("customer_accounts");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.CustomerId).HasColumnName("customer_id");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.EntityMemberId).HasColumnName("entity_member_id");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.EntityType).HasConversion<string>().HasColumnName("entity_type");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.TeamKind).HasConversion<string>().HasColumnName("team_kind");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.Email).HasColumnName("email");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.Phone).HasColumnName("phone");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.EmailMarketingOptIn).HasColumnName("email_marketing_opt_in");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.EmailMarketingConsentAt).HasColumnName("email_marketing_consent_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.EmailMarketingConsentSource).HasColumnName("email_marketing_consent_source");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.SmsMarketingOptIn).HasColumnName("sms_marketing_opt_in");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.SmsMarketingConsentAt).HasColumnName("sms_marketing_consent_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.SmsMarketingConsentSource).HasColumnName("sms_marketing_consent_source");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.PasswordHash).HasColumnName("password_hash");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.MustChangePassword).HasColumnName("must_change_password");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.FirstName).HasColumnName("first_name");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.LastName).HasColumnName("last_name");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.TeamName).HasColumnName("team_name");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.AdminName).HasColumnName("admin_name");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.KycKybData).HasColumnName("kyc_kyb_data").HasColumnType("jsonb");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.Status).HasConversion<string>().HasColumnName("status");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.RejectedReason).HasColumnName("rejected_reason");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.ApprovedBy).HasColumnName("approved_by");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.ApprovedAt).HasColumnName("approved_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.CredentialsSentAt).HasColumnName("credentials_sent_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.TeamRole).HasColumnName("team_role");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.EmailVerifiedAt).HasColumnName("email_verified_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.TermsAcceptedAt).HasColumnName("terms_accepted_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.PrivacyAcceptedAt).HasColumnName("privacy_accepted_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.IsActive).HasColumnName("is_active");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.LastLoginAt).HasColumnName("last_login_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<CustomerAccount>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        modelBuilder.Entity<CustomerAccount>().HasOne(e => e.ContractEntity).WithMany().HasForeignKey(e => e.ContractEntityId);
        modelBuilder.Entity<CustomerAccount>().HasOne(e => e.EntityMember).WithMany().HasForeignKey(e => e.EntityMemberId);
        modelBuilder.Entity<CustomerAccount>().HasIndex(e => new { e.TenantId, e.Email }).IsUnique();

        // CustomerAccountDocument
        modelBuilder.Entity<CustomerAccountDocument>().ToTable("customer_account_documents");
        modelBuilder.Entity<CustomerAccountDocument>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<CustomerAccountDocument>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<CustomerAccountDocument>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        modelBuilder.Entity<CustomerAccountDocument>().Property(e => e.FileUploadId).HasColumnName("file_upload_id");
        modelBuilder.Entity<CustomerAccountDocument>().Property(e => e.DocumentType).HasColumnName("document_type");
        modelBuilder.Entity<CustomerAccountDocument>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<CustomerAccountDocument>().HasOne(e => e.CustomerAccount).WithMany(a => a.Documents).HasForeignKey(e => e.CustomerAccountId);
        modelBuilder.Entity<CustomerAccountDocument>().HasOne(e => e.FileUpload).WithMany().HasForeignKey(e => e.FileUploadId);

        // CustomerRefreshToken
        modelBuilder.Entity<CustomerRefreshToken>().ToTable("customer_refresh_tokens");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.Id).HasColumnName("id");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.TenantId).HasColumnName("tenant_id");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.TokenHash).HasColumnName("token_hash");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.DeviceInfo).HasColumnName("device_info");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.CreatedIp).HasColumnName("created_ip");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.ExpiresAt).HasColumnName("expires_at");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.RevokedAt).HasColumnName("revoked_at");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.ReplacedByTokenId).HasColumnName("replaced_by_token_id");
        modelBuilder.Entity<CustomerRefreshToken>().Property(e => e.CreatedAt).HasColumnName("created_at");
        modelBuilder.Entity<CustomerRefreshToken>().HasIndex(e => e.TokenHash).IsUnique();

        modelBuilder.ApplyStorefrontModel();

        modelBuilder.Entity<Reservation>().Property(r => r.Status).HasConversion<string>();
        modelBuilder.Entity<BookingPaymentAttempt>().Property(attempt => attempt.BookingType).HasConversion<string>();
        modelBuilder.Entity<BookingPaymentAttempt>().Property(attempt => attempt.Status).HasConversion<string>();
        modelBuilder.Entity<WaitlistEntry>().Property(w => w.Status).HasConversion<string>();
        modelBuilder.Entity<InventoryItem>().Property(i => i.Unit).HasConversion<string>();
        modelBuilder.Entity<StockMovement>().Property(m => m.MovementType).HasConversion<string>();
        modelBuilder.Entity<DiningTable>().Property(t => t.Status).HasConversion<string>();
        modelBuilder.Entity<Order>().Property(o => o.Channel).HasConversion<string>();
        modelBuilder.Entity<Order>().Property(o => o.FulfillmentType).HasConversion<string>();
        modelBuilder.Entity<Order>().Property(o => o.Status).HasConversion<string>();
        modelBuilder.Entity<Order>().Property(o => o.PaymentStatus).HasConversion<string>();
        modelBuilder.Entity<Order>().Property(o => o.PaymentMethod).HasMaxLength(20);
        // phase4's original AppDbContext omitted this HasConversion<string>() for
        // OrderSplit.PaymentStatus even though 041_order_splits.sql defines the
        // column as TEXT with a CHECK constraint (same pattern as every other
        // enum in this codebase) — left unconfigured, EF would have written it
        // as an int and every insert would have failed the CHECK constraint.
        // Fixed here as part of reconciling the two branches.
        modelBuilder.Entity<OrderSplit>().Property(s => s.PaymentStatus).HasConversion<string>();
        modelBuilder.Entity<KitchenTicket>().Property(t => t.Status).HasConversion<string>();
        modelBuilder.Entity<LoyaltyTransaction>().Property(t => t.Type).HasConversion<string>();
        modelBuilder.Entity<GiftCard>().Property(g => g.Status).HasConversion<string>();
        modelBuilder.Entity<GiftCardTransaction>().Property(t => t.Type).HasConversion<string>();
        modelBuilder.Entity<PurchaseOrder>().Property(p => p.Status).HasConversion<string>();
        modelBuilder.Entity<Delivery>().Property(d => d.Status).HasConversion<string>();
        modelBuilder.Entity<SavedReport>().Property(r => r.ReportType).HasConversion<string>();

        // --- Layer 1 of defense-in-depth: EF Core global query filters.
        // These make it hard to *accidentally* forget a WHERE tenant_id
        // clause in LINQ. They are NOT the security boundary — RLS
        // (Layer 2, enforced in Postgres regardless of what the app
        // does) is. If TenantId is null (no tenant resolved), every
        // filtered query returns zero rows rather than throwing, so a
        // misrouted request fails safe.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(IMustHaveTenant).IsAssignableFrom(entityType.ClrType))
                continue;

            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var property = Expression.Property(parameter, nameof(IMustHaveTenant.TenantId));
            var tenantIdAccessor = Expression.Property(
                Expression.Constant(this),
                nameof(CurrentTenantId));

            // e => e.TenantId == CurrentTenantId. Keeping the accessor on
            // the DbContext lets EF parameterize it for each scoped context.
            // Guid.Empty as the fallback ensures "no tenant resolved"
            // never accidentally matches a real row with a default Guid.
            var equality = Expression.Equal(property, tenantIdAccessor);
            var lambda = Expression.Lambda(equality, parameter);
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(lambda);
        }
    }

    // Session-scoping of app.current_tenant_id is now handled per-command
    // by TenantSessionCommandInterceptor (registered in Program.cs), not
    // here. See that class's doc comment for why: it replaces an earlier
    // request-long-transaction approach that was correct but held a
    // transaction open for the whole HTTP request under load.
}
