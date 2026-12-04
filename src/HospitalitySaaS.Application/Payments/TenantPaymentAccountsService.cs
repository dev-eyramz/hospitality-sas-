using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;

namespace HospitalitySaaS.Application.Payments;

/// <summary>
/// Manages tenant payment accounts (Collection + Payout) and internal
/// transfers between them. Eganow uses two separate accounts:
///   - Collection Account: where incoming payments (Card + MOMO) land
///   - Payout Account: where outgoing payments (MOMO + Bank) are debited
/// Before an external payout can succeed, funds must be internally
/// transferred from Collection to Payout.
/// </summary>
public class TenantPaymentAccountsService
{
    private readonly AppDbContext _db;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly IDataProtectionProvider _dataProtectionProvider;
    private readonly IDataProtector _payoutAccountProtector;
    private readonly PaymentAccountingService? _accountingService;
    private readonly ILogger<TenantPaymentAccountsService>? _logger;

    public TenantPaymentAccountsService(
        AppDbContext db, IPaymentGatewayFactory gatewayFactory, IDataProtectionProvider dataProtectionProvider)
        : this(db, gatewayFactory, dataProtectionProvider, null, null)
    {
    }

    public TenantPaymentAccountsService(
        AppDbContext db,
        IPaymentGatewayFactory gatewayFactory,
        IDataProtectionProvider dataProtectionProvider,
        PaymentAccountingService? accountingService,
        ILogger<TenantPaymentAccountsService>? logger)
    {
        _db = db;
        _gatewayFactory = gatewayFactory;
        _dataProtectionProvider = dataProtectionProvider;
        _payoutAccountProtector = dataProtectionProvider.CreateProtector("HospitalitySaaS.TenantPaymentAccount.PayoutAccountNumber.v1");
        _accountingService = accountingService;
        _logger = logger;
    }

    // DTOs
    public record PaymentAccountDto(
        Guid Id,
        Guid TenantId,
        string Provider,
        string? CollectionAccountId,
        decimal CollectionBalance,
        decimal? CollectionAvailableBalance,
        string CollectionCurrency,
        string? PayoutAccountId,
        decimal PayoutBalance,
        decimal? PayoutAvailableBalance,
        string PayoutCurrency,
        DateTimeOffset? LastSyncedAt,
        string? PayoutPartnerCode,
        string? PayoutAccountType,
        string? PayoutAccountName,
        string? PayoutAccountNumberMasked,
        string SettlementMode,
        bool SettlementAdminApproved
    );

    public record ThirdPartyPayoutBalanceDto(
        string Provider, string Currency, decimal Balance, decimal? AvailableBalance,
        bool UsesDedicatedThirdPartyGateway = false);

    public record PayoutDestinationRequest(
        [property: Required, StringLength(100)] string PartnerCode,
        [property: Required, StringLength(10)] string AccountType,
        [property: Required, StringLength(120)] string AccountName,
        [property: StringLength(100)] string? AccountNumber,
        [property: Required, StringLength(20)] string SettlementMode = "accumulate");

    public record BeneficiaryRequest(
        [property: Required, StringLength(40)] string Category,
        [property: Required, StringLength(120)] string Label,
        [property: Required, StringLength(100)] string PartnerCode,
        [property: Required, StringLength(10)] string AccountType,
        [property: Required, StringLength(120)] string AccountName,
        [property: StringLength(100)] string? AccountNumber,
        [property: StringLength(3, MinimumLength = 3)] string Currency = "GHS",
        Guid? StaffMemberId = null);

    public record BeneficiaryDto(
        Guid Id, string Category, string Label, string Provider, string PaypartnerCode, string AccountType,
        string AccountName, string AccountNumberMasked, string Currency, bool IsActive,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, Guid? StaffMemberId);

    public record PayoutRequest(Guid IdempotencyKey, decimal Amount, string? Narration, Guid? VenueId = null,
        Guid? BeneficiaryId = null);

    public record PayoutDto(
        Guid Id, Guid? VenueId, Guid? BeneficiaryId, string TransactionId, string Provider,
        string? ProviderReference, string? EganowReferenceNo, string PaypartnerCode,
        string AccountType, string AccountName, string AccountNumberMasked, decimal Amount,
        string Currency, string? Narration, string Status, string? FailureReason,
        string InitiatedBy, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

    public record TransferDto(
        Guid Id,
        decimal Amount,
        string Currency,
        string FromAccountType,
        string ToAccountType,
        string? ProviderReference,
        string Status,
        string? FailureReason,
        string InitiatedBy,
        DateTimeOffset CreatedAt,
        DateTimeOffset? CompletedAt
    );

    public record PaymentSettlementDto(
        Guid Id, Guid PaymentId, decimal Amount, string Currency, string Status,
        string? TransferReference, Guid? PayoutId, string? FailureReason,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

    public record TransferRequest(decimal Amount, string FromAccountType = "collection", string ToAccountType = "payout");
    public record TransferResult(bool Success, string? Error, TransferDto? Transfer);

    public async Task<List<BeneficiaryDto>> ListBeneficiariesAsync(Guid tenantId, CancellationToken ct)
    {
        var beneficiaries = await _db.TenantPaymentBeneficiaries.AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .OrderBy(item => item.Category)
            .ThenBy(item => item.Label)
            .ToListAsync(ct);
        return beneficiaries.Select(ToBeneficiaryDto).ToList();
    }

    public async Task<(bool Success, string? Error, BeneficiaryDto? Beneficiary)> CreateBeneficiaryAsync(
        Guid tenantId, BeneficiaryRequest request, CancellationToken ct)
    {
        var validationError = await ValidateBeneficiaryAsync(tenantId, request, isNew: true, ct);
        if (validationError is not null)
            return (false, validationError, null);

        var now = DateTimeOffset.UtcNow;
        var provider = await GetActivePayoutProviderAsync(tenantId, ct);
        if (provider is null)
            return (false, "Configure an active business-wide payment gateway or enable a dedicated third-party gateway before adding beneficiaries.", null);
        var beneficiary = new TenantPaymentBeneficiary
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StaffMemberId = request.StaffMemberId,
            Category = request.Category.Trim().ToLowerInvariant(),
            Label = request.Label.Trim(),
            Provider = provider.Value.ToString().ToLowerInvariant(),
            PaypartnerCode = request.PartnerCode.Trim(),
            AccountType = request.AccountType.Trim().ToLowerInvariant(),
            AccountName = request.AccountName.Trim(),
            AccountNumberProtected = BeneficiaryAccountProtector(tenantId).Protect(request.AccountNumber!.Trim()),
            AccountNumberMasked = MaskAccountNumber(request.AccountNumber.Trim()),
            Currency = request.Currency.Trim().ToUpperInvariant(),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.TenantPaymentBeneficiaries.Add(beneficiary);
        await _db.SaveChangesAsync(ct);
        return (true, null, ToBeneficiaryDto(beneficiary));
    }

    public async Task<(bool Success, string? Error, BeneficiaryDto? Beneficiary)> UpdateBeneficiaryAsync(
        Guid tenantId, Guid beneficiaryId, BeneficiaryRequest request, CancellationToken ct)
    {
        var beneficiary = await _db.TenantPaymentBeneficiaries
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == beneficiaryId, ct);
        if (beneficiary is null)
            return (false, "Beneficiary not found.", null);
        if (beneficiary.StaffMemberId.HasValue && beneficiary.StaffMemberId != request.StaffMemberId)
            return (false, "Salary beneficiary links can only be changed from Payroll.", ToBeneficiaryDto(beneficiary));

        var validationError = await ValidateBeneficiaryAsync(
            tenantId, request, isNew: false, ct, beneficiaryId);
        if (validationError is not null)
            return (false, validationError, ToBeneficiaryDto(beneficiary));

        var provider = await GetActivePayoutProviderAsync(tenantId, ct);
        if (provider is null)
            return (false, "Configure an active business-wide payment gateway or enable a dedicated third-party gateway before updating beneficiaries.", ToBeneficiaryDto(beneficiary));
        beneficiary.Category = request.Category.Trim().ToLowerInvariant();
        beneficiary.StaffMemberId = request.StaffMemberId;
        beneficiary.Label = request.Label.Trim();
        beneficiary.Provider = provider.Value.ToString().ToLowerInvariant();
        beneficiary.PaypartnerCode = request.PartnerCode.Trim();
        beneficiary.AccountType = request.AccountType.Trim().ToLowerInvariant();
        beneficiary.AccountName = request.AccountName.Trim();
        beneficiary.Currency = request.Currency.Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(request.AccountNumber))
        {
            beneficiary.AccountNumberProtected = BeneficiaryAccountProtector(tenantId).Protect(request.AccountNumber.Trim());
            beneficiary.AccountNumberMasked = MaskAccountNumber(request.AccountNumber.Trim());
        }
        beneficiary.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null, ToBeneficiaryDto(beneficiary));
    }

    public async Task<(bool Success, string? Error)> SetBeneficiaryActiveAsync(
        Guid tenantId, Guid beneficiaryId, bool isActive, CancellationToken ct)
    {
        var beneficiary = await _db.TenantPaymentBeneficiaries
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == beneficiaryId, ct);
        if (beneficiary is null)
            return (false, "Beneficiary not found.");
        beneficiary.IsActive = isActive;
        beneficiary.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    private async Task<string?> ValidateBeneficiaryAsync(
        Guid tenantId, BeneficiaryRequest request, bool isNew, CancellationToken ct, Guid? beneficiaryId = null)
    {
        var category = request.Category?.Trim();
        var label = request.Label?.Trim();
        var partnerCode = request.PartnerCode?.Trim();
        var accountType = request.AccountType?.Trim().ToLowerInvariant();
        var accountName = request.AccountName?.Trim();
        var accountNumber = request.AccountNumber?.Trim();
        var currency = request.Currency?.Trim();
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(label)
            || string.IsNullOrWhiteSpace(partnerCode) || string.IsNullOrWhiteSpace(accountName))
            return "Category, label, provider, and account holder are required.";
        if (category.Length > 40 || label.Length > 120 || accountName.Length > 120)
            return "Beneficiary category, label, or account holder exceeds the allowed length.";
        if (partnerCode.Length > 100)
            return "Selected payout provider exceeds the allowed length.";
        if (accountType is not ("bank" or "momo"))
            return "Beneficiary type must be a bank or mobile-money account.";
        if (isNew && string.IsNullOrWhiteSpace(accountNumber))
            return "An account number is required for a new beneficiary.";
        if (accountNumber?.Length > 100)
            return "Account number exceeds the allowed length.";
        if (currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            return "Enter a three-letter currency code.";

        if (request.StaffMemberId.HasValue)
        {
            if (!string.Equals(category, "salary", StringComparison.OrdinalIgnoreCase))
                return "Staff-linked beneficiaries must use the salary category.";
            if (!await _db.StaffMembers.AsNoTracking().AnyAsync(
                    item => item.TenantId == tenantId && item.Id == request.StaffMemberId.Value, ct))
                return "Select a staff member belonging to this tenant.";
            if (await _db.TenantPaymentBeneficiaries.AsNoTracking().AnyAsync(
                    item => item.TenantId == tenantId
                        && item.StaffMemberId == request.StaffMemberId.Value
                        && (!beneficiaryId.HasValue || item.Id != beneficiaryId.Value), ct))
                return "This staff member already has a salary beneficiary.";
        }
        else if (string.Equals(category, "salary", StringComparison.OrdinalIgnoreCase))
        {
            return "Salary beneficiaries must be linked to a staff member.";
        }

        if (await GetActivePayoutProviderAsync(tenantId, ct) is null)
            return "Configure an active business-wide payment gateway or enable a dedicated third-party gateway before managing beneficiaries.";
        var partners = await GetPayoutPartnersAsync(tenantId, ct);
        var partner = partners.FirstOrDefault(item =>
            string.Equals(item.PaypartnerCode, partnerCode, StringComparison.OrdinalIgnoreCase));
        var expectedType = accountType == "bank" ? "BANK" : "MOMO";
        if (partner is null || !string.Equals(partner.TransType, expectedType, StringComparison.OrdinalIgnoreCase))
            return "Selected payout provider does not support this bank or mobile-money account type.";
        return null;
    }

    public async Task<(bool Success, string? Error, PaymentAccountDto? Account)> UpdatePayoutDestinationAsync(
        Guid tenantId, PayoutDestinationRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PartnerCode)
            || string.IsNullOrWhiteSpace(request.AccountType)
            || string.IsNullOrWhiteSpace(request.AccountName))
            return (false, "Payout partner, account type, and account name are required.", null);

        var type = request.AccountType.Trim().ToLowerInvariant();
        if (type is not ("bank" or "momo"))
            return (false, "Payout destination must be a bank or mobile-money account.", null);
        var settlementMode = request.SettlementMode.Trim().ToLowerInvariant();
        if (settlementMode is not ("immediate" or "accumulate"))
            return (false, "Settlement mode must be immediate or accumulate.", null);

        var gateway = await GetActiveGatewayAsync(tenantId, ct);
        if (gateway is null)
            return (false, "Configure an active payment gateway first.", null);
        var partners = await gateway.GetPartnersAsync("GH0233", true, ct);
        var partner = partners.FirstOrDefault(item =>
            string.Equals(item.Code, request.PartnerCode, StringComparison.OrdinalIgnoreCase));
        if (partner is null || !string.Equals(partner.AccountType, type, StringComparison.OrdinalIgnoreCase))
            return (false, "Selected payout partner does not match the bank or mobile-money account type.", null);

        if (settlementMode == "immediate")
        {
            var selectedProvider = await GetActiveCollectionProviderAsync(tenantId, ct);
            if (selectedProvider is null)
                return (false, "Configure an active payment gateway first.", null);
            var payoutConfig = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
                .AnyAsync(item => item.TenantId == tenantId
                    && item.ConfigurationPurpose == "collection"
                    && item.Provider == selectedProvider.Value
                    && item.IsActive
                    && !string.IsNullOrWhiteSpace(item.WebhookUrl), ct);
            if (!payoutConfig)
                return (false, "Immediate settlement requires active gateway credentials and a payout callback URL.", null);
        }

        var provider = (await GetActiveCollectionProviderAsync(tenantId, ct))?.ToString().ToLowerInvariant();
        if (provider is null)
            return (false, "Configure an active payment gateway first.", null);
        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == provider, ct);
        if (string.IsNullOrWhiteSpace(request.AccountNumber)
            && string.IsNullOrWhiteSpace(account?.PayoutAccountNumberProtected))
            return (false, "A bank or mobile-money account number is required.", null);
        if (account is null)
        {
            account = new TenantPaymentAccount
            {
                TenantId = tenantId,
                Provider = provider,
                CreatedAt = DateTimeOffset.UtcNow
            };
            _db.TenantPaymentAccounts.Add(account);
        }

        account.PayoutPartnerCode = partner.Code;
        account.PayoutAccountType = type;
        account.PayoutAccountName = request.AccountName.Trim();
        if (!string.IsNullOrWhiteSpace(request.AccountNumber))
            account.PayoutAccountNumberProtected = _payoutAccountProtector.Protect(request.AccountNumber.Trim());
        account.SettlementMode = settlementMode;
        account.SettlementAdminApproved = true;
        account.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null, ToDto(account));
    }

    public async Task<IReadOnlyList<EganowPartner>> GetPayoutPartnersAsync(Guid tenantId, CancellationToken ct)
    {
        var gateway = await GetActivePayoutGatewayAsync(tenantId, ct);
        if (gateway is null)
            return [];
        return (await gateway.GetPartnersAsync("GH0233", true, ct))
            .Where(item => item.AccountType is "bank" or "momo")
            .Select(item => new EganowPartner(item.Code,
                item.AccountType.Equals("bank", StringComparison.OrdinalIgnoreCase) ? "BANK" : "MOMO",
                item.Name))
            .ToList();
    }

    public async Task<IReadOnlyList<EganowPartner>> GetCollectionPayoutPartnersAsync(Guid tenantId, CancellationToken ct)
    {
        var gateway = await GetActiveGatewayAsync(tenantId, ct);
        if (gateway is null)
            return [];
        return (await gateway.GetPartnersAsync("GH0233", true, ct))
            .Where(item => item.AccountType is "bank" or "momo")
            .Select(item => new EganowPartner(item.Code,
                item.AccountType.Equals("bank", StringComparison.OrdinalIgnoreCase) ? "BANK" : "MOMO",
                item.Name))
            .ToList();
    }

    public async Task<(bool Success, string? Error, PayoutDto? Payout)> InitiatePayoutAsync(
        Guid tenantId, PayoutRequest request, string initiatedBy, CancellationToken ct,
        bool createAccountingDraft = true,
        bool isPayrollSalary = false,
        bool useSavedBeneficiary = true)
    {
        if (request.IdempotencyKey == Guid.Empty)
            return (false, "A unique idempotency key is required.", null);
        if (request.Amount <= 0 || request.Amount > 999999999999.99m
            || decimal.Round(request.Amount, 2) != request.Amount)
            return (false, "Payout amount must be positive and no more than two decimal places.", null);

        var existing = await _db.Set<TenantPaymentPayout>()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
        {
            var existingBeneficiary = existing.BeneficiaryId.HasValue
                ? await _db.TenantPaymentBeneficiaries.AsNoTracking()
                    .FirstOrDefaultAsync(item => item.TenantId == tenantId
                        && item.Id == existing.BeneficiaryId.Value, ct)
                : null;
            if (existingBeneficiary is not null
                && (string.Equals(existingBeneficiary.Category, "salary", StringComparison.OrdinalIgnoreCase) != isPayrollSalary
                    || isPayrollSalary && !existingBeneficiary.StaffMemberId.HasValue))
                return (false, "Salary beneficiaries can only be paid through the Payroll bulk payout workflow.", ToPayoutDto(existing));

            var requestedNarration = request.Narration?.Trim();
            if (existing.Amount != request.Amount
                || request.VenueId.HasValue && existing.VenueId != request.VenueId
                || existing.BeneficiaryId != request.BeneficiaryId
                || !string.Equals(existing.Narration, requestedNarration, StringComparison.Ordinal))
                return (false, "This idempotency key was already used for a different payout.", ToPayoutDto(existing));
            return (true, null, ToPayoutDto(existing));
        }

        var gatewayConfig = useSavedBeneficiary
            ? await GetActivePayoutGatewayConfigAsync(tenantId, ct)
            : await GetActiveGatewayConfigAsync(tenantId, ct);
        if (gatewayConfig is null || string.IsNullOrWhiteSpace(gatewayConfig.WebhookUrl))
            return (false, useSavedBeneficiary
                ? "Configure an active business-wide payment gateway or enable a dedicated third-party gateway, and configure its callback URL before paying beneficiaries."
                : "Active business-wide gateway credentials and a callback URL are required for automatic settlement.", null);
        var provider = gatewayConfig.Provider.ToString().ToLowerInvariant();
        var account = gatewayConfig.ConfigurationPurpose == "collection"
            ? await _db.TenantPaymentAccounts
                .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == provider, ct)
            : null;
        var beneficiary = request.BeneficiaryId.HasValue
            ? await _db.TenantPaymentBeneficiaries.FirstOrDefaultAsync(
                item => item.TenantId == tenantId && item.Id == request.BeneficiaryId.Value && item.IsActive, ct)
            : null;
        if (request.BeneficiaryId.HasValue && beneficiary is null)
            return (false, "Select an active beneficiary belonging to this tenant.", null);
        if (beneficiary is not null
            && (string.Equals(beneficiary.Category, "salary", StringComparison.OrdinalIgnoreCase) != isPayrollSalary
                || isPayrollSalary && !beneficiary.StaffMemberId.HasValue))
            return (false, "Salary beneficiaries can only be paid through the Payroll bulk payout workflow.", null);
        if (beneficiary is not null && !string.Equals(beneficiary.Provider, provider, StringComparison.OrdinalIgnoreCase))
            return (false, $"This beneficiary is configured for {beneficiary.Provider}, not the selected payout provider {provider}. Update the beneficiary's payout partner for the selected provider.", null);
        if (useSavedBeneficiary && beneficiary is null)
            return (false, "Select a saved third-party beneficiary for this payment.", null);
        if (!useSavedBeneficiary && account is null)
            return (false, "Sync the collection gateway balances before requesting an automatic settlement.", null);
        if (!useSavedBeneficiary && beneficiary is null && account is not null
            && (string.IsNullOrWhiteSpace(account.PayoutPartnerCode)
                || string.IsNullOrWhiteSpace(account.PayoutAccountType)
                || string.IsNullOrWhiteSpace(account.PayoutAccountName)
                || string.IsNullOrWhiteSpace(account.PayoutAccountNumberProtected)))
            return (false, "Configure an external payout beneficiary first.", null);

        var destinationPartnerCode = beneficiary?.PaypartnerCode ?? account!.PayoutPartnerCode!;
        var destinationAccountType = beneficiary?.AccountType ?? account!.PayoutAccountType!;
        var destinationAccountName = beneficiary?.AccountName ?? account!.PayoutAccountName!;
        var protectedAccountNumber = beneficiary?.AccountNumberProtected ?? account!.PayoutAccountNumberProtected!;
        var destinationCurrency = beneficiary?.Currency ?? account!.PayoutCurrency;

        var tenant = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tenantId, ct);
        if (tenant is null)
            return (false, "Tenant details are unavailable for the payout transaction ID.", null);
        Venue? venue;
        if (request.VenueId.HasValue)
        {
            venue = await _db.Venues.AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == request.VenueId.Value && item.TenantId == tenantId && item.IsActive, ct);
            if (venue is null)
                return (false, "Selected payout venue is unavailable or inactive.", null);
        }
        else
        {
            var activeVenues = await _db.Venues.AsNoTracking()
                .Where(item => item.TenantId == tenantId && item.IsActive)
                .OrderBy(item => item.Name)
                .Take(2)
                .ToListAsync(ct);
            if (activeVenues.Count != 1)
                return (false, "Select a venue for this payout.", null);
            venue = activeVenues[0];
        }

        var gateway = _gatewayFactory.CreateGateway(gatewayConfig.Provider, ToPluggableConfig(gatewayConfig));

        var balances = await gateway.GetAccountBalancesAsync(ct);
        if (balances is null)
            return (false, $"Could not verify the current {provider} balances. Sync balances and try again.", null);
        var availablePayoutBalance = balances.PayoutAvailableBalance ?? balances.PayoutBalance;
        if (availablePayoutBalance < request.Amount)
            return (false, gateway.SupportsInternalTransfers && gatewayConfig.ConfigurationPurpose == "collection"
                ? $"Insufficient payout balance. Available: {availablePayoutBalance:0.00} {balances.PayoutCurrency}. Transfer funds from Collection to Payout first."
                : $"Insufficient {provider} payout balance. Available: {availablePayoutBalance:0.00} {balances.PayoutCurrency}.", null);
        if (!string.Equals(destinationCurrency, balances.PayoutCurrency, StringComparison.OrdinalIgnoreCase))
            return (false, $"Beneficiary currency {destinationCurrency} does not match the {provider} payout balance currency {balances.PayoutCurrency}.", null);

        if (gatewayConfig.ConfigurationPurpose == "collection" && account is not null)
        {
            UpdateAccountBalances(account, balances);
        }

        var transactionId = gatewayConfig.Provider == PaymentGatewayProvider.Eganow
            ? EganowTransactionIdGenerator.ForTenant(tenant.Name, venue.Name, EganowTransactionDirection.Payout, DateTimeOffset.UtcNow)
            : Guid.NewGuid().ToString("N");
        while (await _db.Set<TenantPaymentPayout>().AnyAsync(item => item.TransactionId == transactionId, ct))
        {
            transactionId = gatewayConfig.Provider == PaymentGatewayProvider.Eganow
                ? EganowTransactionIdGenerator.ForTenant(tenant.Name, venue.Name, EganowTransactionDirection.Payout, DateTimeOffset.UtcNow)
                : Guid.NewGuid().ToString("N");
        }
        var payout = new TenantPaymentPayout
        {
            TenantId = tenantId,
            GatewayConfigId = gatewayConfig.Id,
            VenueId = venue.Id,
            BeneficiaryId = beneficiary?.Id,
            IdempotencyKey = request.IdempotencyKey,
            TransactionId = transactionId,
            Provider = provider,
            PaypartnerCode = destinationPartnerCode,
            AccountType = destinationAccountType,
            AccountName = destinationAccountName,
            AccountNumberMasked = MaskAccountNumber(UnprotectAccountNumber(
                tenantId, protectedAccountNumber, beneficiary is not null)),
            Amount = request.Amount,
            Currency = destinationCurrency,
            Narration = request.Narration?.Trim(),
            Status = "pending",
            InitiatedBy = initiatedBy,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<TenantPaymentPayout>().Add(payout);
        await _db.SaveChangesAsync(ct);

        var result = await gateway.InitiatePayoutAsync(new GatewayPayoutRequest(
            transactionId, payout.PaypartnerCode, payout.AccountType, UnprotectAccountNumber(
                tenantId, protectedAccountNumber, beneficiary is not null),
            payout.AccountName, payout.Amount, payout.Currency, payout.Narration,
            gatewayConfig.WebhookUrl), ct);

        payout.ProviderReference = result.ProviderReference;
        payout.EganowReferenceNo = gatewayConfig.Provider == PaymentGatewayProvider.Eganow
            ? result.ProviderReference
            : null;
        payout.Status = result.Status;
        payout.FailureReason = result.Status == "failed" ? result.Error : null;
        payout.UpdatedAt = DateTimeOffset.UtcNow;
        if (result.Status is "successful" or "failed" or "expired" or "cancelled")
            payout.CompletedAt = payout.UpdatedAt;
        var balancesAfterPayout = await gateway.GetAccountBalancesAsync(ct);
        if (gatewayConfig.ConfigurationPurpose == "collection" && account is not null && balancesAfterPayout is not null)
            UpdateAccountBalances(account, balancesAfterPayout);
        await _db.SaveChangesAsync(ct);
        var isSalaryPayout = payout.BeneficiaryId.HasValue
            && await _db.TenantPaymentBeneficiaries.AsNoTracking().AnyAsync(
                item => item.TenantId == tenantId
                    && item.Id == payout.BeneficiaryId.Value
                    && item.Category == "salary", ct);
        if (createAccountingDraft && !isSalaryPayout
            && payout.Status == "successful" && _accountingService is not null)
            LogDraftFailure(await _accountingService.CreatePayoutDraftAsync(payout.Id, ct), payout.Id);

        return result.Success
            ? (true, null, ToPayoutDto(payout))
            : (false, result.Error ?? $"{provider} rejected the payout.", ToPayoutDto(payout));
    }

    public async Task<(bool Success, string? Error, PayoutDto? Payout)> RefreshPayoutAsync(
        Guid tenantId, Guid payoutId, CancellationToken ct, bool createAccountingDraft = true)
    {
        var payout = await _db.Set<TenantPaymentPayout>()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == payoutId, ct);
        if (payout is null)
            return (false, "Payout not found.", null);
        var timedOut = payout.Status == "failed"
            && PaymentReconciliationPolicy.IsTimedOut(payout.FailureReason);
        if (payout.Status != "pending" && !timedOut)
            return (true, null, ToPayoutDto(payout));

        if (!Enum.TryParse<PaymentGatewayProvider>(payout.Provider, true, out var provider))
            return (false, $"Unknown payment provider '{payout.Provider}' on this payout.", ToPayoutDto(payout));
        var gatewayConfig = payout.GatewayConfigId.HasValue
            ? await _db.TenantPaymentGatewayConfigs.AsNoTracking()
                .FirstOrDefaultAsync(item => item.TenantId == tenantId
                    && item.Id == payout.GatewayConfigId.Value, ct)
            : null;
        if (gatewayConfig is not null && gatewayConfig.Provider != provider)
            return (false, "The payout's gateway configuration does not match its provider.", ToPayoutDto(payout));
        var gateway = gatewayConfig is not null
            ? _gatewayFactory.CreateGateway(provider, ToPluggableConfig(gatewayConfig))
            : await _gatewayFactory.GetPluggableGatewayAsync(tenantId, provider, ct);
        if (gateway is null)
            return (false, $"No {payout.Provider} configuration is available for this tenant.", ToPayoutDto(payout));
        var result = await gateway.CheckPayoutStatusAsync(payout.TransactionId, ct);
        if (result is null)
        {
            if (payout.Status == "pending"
                && PaymentReconciliationPolicy.HasTimedOut(payout.CreatedAt, DateTimeOffset.UtcNow))
            {
                MarkPayoutTimedOut(payout);
                await _db.SaveChangesAsync(ct);
                return (true, null, ToPayoutDto(payout));
            }
            return (false, $"{payout.Provider} could not determine the payout status. Try again later.", ToPayoutDto(payout));
        }

        if (result.Status != PaymentCheckStatus.Pending)
        {
            payout.Status = result.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed";
            payout.FailureReason = result.FailureReason;
            payout.CompletedAt = DateTimeOffset.UtcNow;
            payout.UpdatedAt = payout.CompletedAt.Value;
            var account = await _db.TenantPaymentAccounts
                .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == payout.Provider, ct);
            var balances = await gateway.GetAccountBalancesAsync(ct);
            if (gatewayConfig?.ConfigurationPurpose != "third_party" && account is not null && balances is not null)
                UpdateAccountBalances(account, balances);
            await _db.SaveChangesAsync(ct);
            await UpdateSettlementStatusForPayoutAsync(payout.Id, payout.Status, payout.FailureReason, ct);
            var isSalaryPayout = payout.BeneficiaryId.HasValue
                && await _db.TenantPaymentBeneficiaries.AsNoTracking().AnyAsync(
                    item => item.TenantId == tenantId
                        && item.Id == payout.BeneficiaryId.Value
                        && item.Category == "salary", ct);
            if (createAccountingDraft && !isSalaryPayout
                && payout.Status == "successful" && _accountingService is not null)
                LogDraftFailure(await _accountingService.CreatePayoutDraftAsync(payout.Id, ct), payout.Id);
        }
        else if (payout.Status == "pending"
            && PaymentReconciliationPolicy.HasTimedOut(payout.CreatedAt, DateTimeOffset.UtcNow))
        {
            MarkPayoutTimedOut(payout);
            await _db.SaveChangesAsync(ct);
        }
        return (true, null, ToPayoutDto(payout));
    }

    private static void MarkPayoutTimedOut(TenantPaymentPayout payout)
    {
        payout.Status = "failed";
        payout.FailureReason = PaymentReconciliationPolicy.TimedOutFailureReason;
        payout.CompletedAt = DateTimeOffset.UtcNow;
        payout.UpdatedAt = payout.CompletedAt.Value;
    }

    public async Task<List<PayoutDto>> ListPayoutsAsync(Guid tenantId, int limit, CancellationToken ct)
    {
        var payouts = await _db.Set<TenantPaymentPayout>()
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .OrderByDescending(item => item.CreatedAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct);
        return payouts.Select(ToPayoutDto).ToList();
    }

    public async Task<PaymentSettlementDto?> SettleCollectedPaymentAsync(
        Guid tenantId, Guid paymentId, CancellationToken ct)
    {
        var payment = await _db.Set<Payment>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == paymentId && item.TenantId == tenantId
                && item.Status == PaymentRecordStatus.Succeeded, ct);
        if (payment is null || !Enum.TryParse<PaymentGatewayProvider>(payment.Provider, true, out var paymentProvider))
            return null;
        var provider = await GetActiveCollectionProviderAsync(tenantId, ct);
        if (provider != paymentProvider)
            return null;
        var providerName = paymentProvider.ToString().ToLowerInvariant();
        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == providerName, ct);
        if (account?.SettlementMode != "immediate" || !account.SettlementAdminApproved)
            return null;

        var order = await _db.Set<Order>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == payment.OrderId && item.TenantId == tenantId, ct);
        if (order is null)
            return null;

        var existing = await _db.Set<TenantPaymentSettlement>()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.PaymentId == paymentId, ct);
        if (existing is not null)
            return ToSettlementDto(existing);

        var now = DateTimeOffset.UtcNow;
        var settlement = new TenantPaymentSettlement
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PaymentId = paymentId,
            Amount = payment.Amount,
            Currency = payment.Currency,
            Status = "transfer_started",
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<TenantPaymentSettlement>().Add(settlement);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.Entry(settlement).State = EntityState.Detached;
            existing = await _db.Set<TenantPaymentSettlement>()
                .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.PaymentId == paymentId, ct);
            if (existing is not null)
                return ToSettlementDto(existing);
            throw;
        }

        if (!string.Equals(payment.Currency, account.CollectionCurrency, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(payment.Currency, account.PayoutCurrency, StringComparison.OrdinalIgnoreCase))
        {
            settlement.Status = "transfer_failed";
            settlement.FailureReason = "Payment currency does not match the configured Collection and Payout account currencies.";
            settlement.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return ToSettlementDto(settlement);
        }

        var gateway = await _gatewayFactory.GetPluggableGatewayAsync(tenantId, paymentProvider, ct);
        if (gateway is null)
        {
            settlement.Status = "transfer_failed";
            settlement.FailureReason = $"No {providerName} configuration is available for settlement.";
            settlement.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return ToSettlementDto(settlement);
        }

        if (gateway.SupportsInternalTransfers)
        {
            var transfer = await InternalTransferAsync(tenantId,
                new TransferRequest(payment.Amount), "automatic", ct);
            if (!transfer.Success)
            {
                settlement.Status = "transfer_failed";
                settlement.FailureReason = transfer.Error;
                settlement.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
                return ToSettlementDto(settlement);
            }
            settlement.TransferReference = transfer.Transfer?.ProviderReference;
        }
        settlement.Status = "payout_pending";
        settlement.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        var payout = await InitiatePayoutAsync(tenantId,
            new PayoutRequest(payment.Id, payment.Amount, $"Automatic settlement for payment {payment.Id:N}", order.VenueId),
            "automatic", ct, useSavedBeneficiary: false);
        settlement.PayoutId = payout.Payout?.Id;
        settlement.Status = payout.Success
            ? payout.Payout?.Status == "successful" ? "completed" : "payout_pending"
            : "payout_failed";
        settlement.FailureReason = payout.Success ? null : payout.Error;
        settlement.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return ToSettlementDto(settlement);
    }

    public async Task<List<PaymentSettlementDto>> ListSettlementsAsync(Guid tenantId, int limit, CancellationToken ct)
    {
        var items = await _db.Set<TenantPaymentSettlement>().AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .OrderByDescending(item => item.CreatedAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct);
        return items.Select(ToSettlementDto).ToList();
    }

    /// <summary>
    /// Gets the tenant's payment accounts (Collection + Payout) with
    /// balances synced from the provider.
    /// </summary>
    public async Task<PaymentAccountDto?> GetAccountAsync(Guid tenantId, CancellationToken ct)
    {
        var provider = await GetActiveCollectionProviderAsync(tenantId, ct);
        if (provider is null)
            return null;
        var providerName = provider.Value.ToString().ToLowerInvariant();
        var account = await _db.TenantPaymentAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Provider == providerName, ct);

        return account is null ? null : ToDto(account);
    }

    /// <summary>
    /// Syncs the tenant's account balances from the provider and
    /// returns the updated account. Creates the account record if
    /// it doesn't exist yet.
    /// </summary>
    public async Task<PaymentAccountDto?> SyncBalancesAsync(Guid tenantId, CancellationToken ct)
    {
        var collectionConfig = await GetActiveGatewayConfigAsync(tenantId, ct);
        var gateway = collectionConfig is null
            ? null
            : _gatewayFactory.CreateGateway(collectionConfig.Provider, ToPluggableConfig(collectionConfig));
        if (gateway is null)
            return null;
        var balances = await gateway.GetAccountBalancesAsync(ct);

        if (balances is null)
            return null;

        var providerName = collectionConfig!.Provider.ToString().ToLowerInvariant();
        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Provider == providerName, ct);

        if (account is null)
        {
            account = new TenantPaymentAccount
            {
                TenantId = tenantId,
                Provider = providerName,
                CollectionAccountId = balances.CollectionAccountId,
                CollectionBalance = balances.CollectionBalance,
                CollectionAvailableBalance = balances.CollectionAvailableBalance,
                CollectionCurrency = balances.CollectionCurrency,
                PayoutAccountId = balances.PayoutAccountId,
                PayoutBalance = balances.PayoutBalance,
                PayoutAvailableBalance = balances.PayoutAvailableBalance,
                PayoutCurrency = balances.PayoutCurrency,
                LastSyncedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _db.TenantPaymentAccounts.Add(account);
        }
        else
        {
            account.CollectionAccountId = balances.CollectionAccountId;
            account.CollectionBalance = balances.CollectionBalance;
            account.CollectionAvailableBalance = balances.CollectionAvailableBalance;
            account.CollectionCurrency = balances.CollectionCurrency;
            account.PayoutAccountId = balances.PayoutAccountId;
            account.PayoutBalance = balances.PayoutBalance;
            account.PayoutAvailableBalance = balances.PayoutAvailableBalance;
            account.PayoutCurrency = balances.PayoutCurrency;
            account.LastSyncedAt = DateTimeOffset.UtcNow;
            account.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);

        return ToDto(account);
    }

    /// <summary>
    /// Transfers funds internally from Collection to Payout account.
    /// Required before an external payout can succeed.
    /// </summary>
    public async Task<TransferResult> InternalTransferAsync(Guid tenantId, TransferRequest request, string initiatedBy, CancellationToken ct)
    {
        if (request.Amount <= 0)
            return new TransferResult(false, "Amount must be greater than zero.", null);
        if (!string.Equals(request.FromAccountType, "collection", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.ToAccountType, "payout", StringComparison.OrdinalIgnoreCase))
            return new TransferResult(false, "Transfers must move funds from Collection to Payout.", null);

        var selectedProvider = await GetActiveCollectionProviderAsync(tenantId, ct);
        if (selectedProvider is null)
            return new TransferResult(false, "Configure an active payment gateway first.", null);
        var providerName = selectedProvider.Value.ToString().ToLowerInvariant();
        var gateway = await GetActiveGatewayAsync(tenantId, ct);
        if (gateway is null)
            return new TransferResult(false, "Configure an active payment gateway first.", null);
        if (!gateway.SupportsInternalTransfers)
            return new TransferResult(false, "The active provider pays directly from its balance and does not support internal transfers.", null);
        var balancesBefore = await gateway.GetAccountBalancesAsync(ct);
        if (balancesBefore is null)
            return new TransferResult(false, "Could not verify the current provider balances. Sync balances and try again.", null);
        var availableCollectionBalance = balancesBefore.CollectionAvailableBalance ?? balancesBefore.CollectionBalance;
        if (availableCollectionBalance < request.Amount)
            return new TransferResult(false,
                $"Insufficient collection balance. Available: {availableCollectionBalance:0.00} {balancesBefore.CollectionCurrency}.",
                null);
        if (!string.Equals(balancesBefore.CollectionCurrency, balancesBefore.PayoutCurrency, StringComparison.OrdinalIgnoreCase))
            return new TransferResult(false, "Collection and payout accounts must use the same currency for an internal transfer.", null);

        var result = await gateway.InternalTransferAsync(request.Amount, request.FromAccountType, request.ToAccountType, ct);

        var transfer = new TenantAccountTransfer
        {
            TenantId = tenantId,
            Amount = request.Amount,
            Currency = balancesBefore.CollectionCurrency,
            FromAccountType = request.FromAccountType,
            ToAccountType = request.ToAccountType,
            ProviderReference = result.ProviderReference,
            Status = result.Success ? "completed" : "failed",
            FailureReason = result.Error,
            InitiatedBy = initiatedBy,
            CreatedAt = DateTimeOffset.UtcNow,
            CompletedAt = result.Success ? DateTimeOffset.UtcNow : null,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.TenantAccountTransfers.Add(transfer);

        // Update local balances if transfer succeeded
        if (result.Success)
        {
            var account = await _db.TenantPaymentAccounts
                .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Provider == providerName, ct);

            var balancesAfter = await gateway.GetAccountBalancesAsync(ct);
            if (account is null)
            {
                account = new TenantPaymentAccount
                {
                    TenantId = tenantId,
                    Provider = providerName,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                _db.TenantPaymentAccounts.Add(account);
            }
            account.CollectionAccountId = balancesAfter?.CollectionAccountId ?? balancesBefore.CollectionAccountId;
            account.CollectionBalance = balancesAfter?.CollectionBalance ?? balancesBefore.CollectionBalance - request.Amount;
            account.CollectionAvailableBalance = balancesAfter?.CollectionAvailableBalance
                ?? (balancesBefore.CollectionAvailableBalance is decimal availableCollection
                    ? availableCollection - request.Amount
                    : null);
            account.CollectionCurrency = balancesAfter?.CollectionCurrency ?? balancesBefore.CollectionCurrency;
            account.PayoutAccountId = balancesAfter?.PayoutAccountId ?? balancesBefore.PayoutAccountId;
            account.PayoutBalance = balancesAfter?.PayoutBalance ?? balancesBefore.PayoutBalance + request.Amount;
            account.PayoutAvailableBalance = balancesAfter?.PayoutAvailableBalance
                ?? (balancesBefore.PayoutAvailableBalance is decimal availablePayout
                    ? availablePayout + request.Amount
                    : null);
            account.PayoutCurrency = balancesAfter?.PayoutCurrency ?? balancesBefore.PayoutCurrency;
            account.LastSyncedAt = DateTimeOffset.UtcNow;
            account.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        if (result.Success && _accountingService is not null)
        {
            var draft = await _accountingService.CreateTransferDraftAsync(transfer.Id, ct);
            if (!draft.Success)
                _logger?.LogError("Could not create Collection-to-Payout transfer draft journal {TransferId}: {Error}", transfer.Id, draft.Error);
        }
        return new TransferResult(result.Success, result.Error, ToTransferDto(transfer));
    }

    public async Task UpdateSettlementStatusForPayoutAsync(
        Guid payoutId,
        string payoutStatus,
        string? failureReason,
        CancellationToken ct)
    {
        var settlement = await _db.Set<TenantPaymentSettlement>()
            .FirstOrDefaultAsync(item => item.PayoutId == payoutId, ct);
        if (settlement is null)
            return;
        settlement.Status = payoutStatus == "successful" ? "completed" : "payout_failed";
        settlement.FailureReason = payoutStatus == "successful" ? null : failureReason;
        settlement.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    private void LogDraftFailure(FinanceOperationResult result, Guid payoutId)
    {
        if (!result.Success)
            _logger?.LogError("Could not create payout draft journal for {PayoutId}: {Error}", payoutId, result.Error);
    }

    /// <summary>
    /// Lists the tenant's transfer history.
    /// </summary>
    public async Task<List<TransferDto>> ListTransfersAsync(Guid tenantId, int limit = 50, CancellationToken ct = default)
    {
        var transfers = await _db.TenantAccountTransfers
            .AsNoTracking()
            .Where(t => t.TenantId == tenantId)
            .OrderByDescending(t => t.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);

        return transfers.Select(ToTransferDto).ToList();
    }

    /// <summary>
    /// Checks if the tenant has sufficient balance in the Payout
    /// account for an external payout. Returns an error message if not.
    /// </summary>
    public async Task<string?> ValidatePayoutBalanceAsync(
        Guid tenantId, decimal amount, CancellationToken ct, bool useSelectedPayoutGateway = false)
    {
        var config = useSelectedPayoutGateway
            ? await GetActivePayoutGatewayConfigAsync(tenantId, ct)
            : await GetActiveGatewayConfigAsync(tenantId, ct);
        if (config is null)
            return useSelectedPayoutGateway
                ? "No active business-wide or enabled dedicated third-party payment gateway is configured."
                : "No active business-wide payment gateway is configured.";
        var gateway = _gatewayFactory.CreateGateway(config.Provider, ToPluggableConfig(config));
        var balances = await gateway.GetAccountBalancesAsync(ct);
        if (balances is null)
            return $"Could not verify the current {config.Provider} payout balance. Sync balances and try again.";
        var availablePayoutBalance = balances.PayoutAvailableBalance ?? balances.PayoutBalance;
        if (availablePayoutBalance < amount)
            return $"Insufficient {config.Provider} payout balance. Required: {amount}, Available: {availablePayoutBalance}.";

        return null;
    }

    public async Task<ThirdPartyPayoutBalanceDto?> GetThirdPartyPayoutBalanceAsync(
        Guid tenantId, CancellationToken ct)
    {
        var config = await GetActivePayoutGatewayConfigAsync(tenantId, ct);
        if (config is null)
            return null;
        var gateway = _gatewayFactory.CreateGateway(config.Provider, ToPluggableConfig(config));
        var balances = await gateway.GetAccountBalancesAsync(ct);
        return balances is null
            ? null
            : new ThirdPartyPayoutBalanceDto(
                config.Provider.ToString().ToLowerInvariant(),
                balances.PayoutCurrency,
                balances.PayoutBalance,
                balances.PayoutAvailableBalance,
                config.ConfigurationPurpose == "third_party");
    }

    private async Task<IPaymentGateway?> GetActiveGatewayAsync(Guid tenantId, CancellationToken ct)
    {
        var config = await GetActiveGatewayConfigAsync(tenantId, ct);
        return config is null ? null : _gatewayFactory.CreateGateway(config.Provider, ToPluggableConfig(config));
    }

    private Task<TenantPaymentGatewayConfig?> GetActiveGatewayConfigAsync(Guid tenantId, CancellationToken ct) =>
        _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && item.ConfigurationPurpose == "collection" && item.IsActive)
            .OrderBy(item => item.ServiceLabel == "" ? 0 : 1)
            .ThenBy(item => item.ServiceLabel)
            .FirstOrDefaultAsync(ct);

    private async Task<PaymentGatewayProvider?> GetActiveCollectionProviderAsync(Guid tenantId, CancellationToken ct) =>
        (await GetActiveGatewayConfigAsync(tenantId, ct))?.Provider;

    private Task<TenantPaymentGatewayConfig?> GetActiveThirdPartyGatewayConfigAsync(Guid tenantId, CancellationToken ct) =>
        _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && item.ConfigurationPurpose == "third_party" && item.IsThirdPartyPaymentActive)
            .OrderBy(item => item.ServiceLabel == "" ? 0 : 1)
            .ThenBy(item => item.ServiceLabel)
            .FirstOrDefaultAsync(ct);

    private async Task<TenantPaymentGatewayConfig?> GetActivePayoutGatewayConfigAsync(
        Guid tenantId, CancellationToken ct)
    {
        var businessWideConfig = await GetActiveGatewayConfigAsync(tenantId, ct);
        var dedicatedConfig = await GetActiveThirdPartyGatewayConfigAsync(tenantId, ct);
        return ResolvePayoutGatewayConfig(businessWideConfig, dedicatedConfig);
    }

    internal static TenantPaymentGatewayConfig? ResolvePayoutGatewayConfig(
        TenantPaymentGatewayConfig? businessWideConfig,
        TenantPaymentGatewayConfig? dedicatedConfig) =>
        dedicatedConfig?.IsThirdPartyPaymentActive == true ? dedicatedConfig : businessWideConfig;

    private async Task<IPaymentGateway?> GetActivePayoutGatewayAsync(Guid tenantId, CancellationToken ct)
    {
        var config = await GetActivePayoutGatewayConfigAsync(tenantId, ct);
        return config is null ? null : _gatewayFactory.CreateGateway(config.Provider, ToPluggableConfig(config));
    }

    private async Task<PaymentGatewayProvider?> GetActivePayoutProviderAsync(Guid tenantId, CancellationToken ct) =>
        (await GetActivePayoutGatewayConfigAsync(tenantId, ct))?.Provider;

    private static PluggableGatewayConfig ToPluggableConfig(TenantPaymentGatewayConfig config) =>
        new(config.TenantId, config.ApiUsername, config.ApiPassword, config.XAuth, config.WebhookUrl,
            config.ApiBaseUrl, config.PayoutApiUsername, config.PayoutApiPassword, config.PayoutXAuth);

    private PaymentAccountDto ToDto(TenantPaymentAccount a) => new(
        a.Id, a.TenantId, a.Provider,
        a.CollectionAccountId, a.CollectionBalance, a.CollectionAvailableBalance, a.CollectionCurrency,
        a.PayoutAccountId, a.PayoutBalance, a.PayoutAvailableBalance, a.PayoutCurrency,
        a.LastSyncedAt, a.PayoutPartnerCode, a.PayoutAccountType, a.PayoutAccountName,
        a.PayoutAccountNumberProtected is null
            ? null
            : MaskAccountNumber(_payoutAccountProtector.Unprotect(a.PayoutAccountNumberProtected)),
        a.SettlementMode,
        a.SettlementAdminApproved
    );

    private static PayoutDto ToPayoutDto(TenantPaymentPayout payout) => new(
        payout.Id, payout.VenueId, payout.BeneficiaryId, payout.TransactionId, payout.Provider,
        payout.ProviderReference, payout.EganowReferenceNo, payout.PaypartnerCode,
        payout.AccountType, payout.AccountName, payout.AccountNumberMasked, payout.Amount,
        payout.Currency, payout.Narration, payout.Status, payout.FailureReason,
        payout.InitiatedBy, payout.CreatedAt, payout.CompletedAt);

    private static BeneficiaryDto ToBeneficiaryDto(TenantPaymentBeneficiary beneficiary) => new(
        beneficiary.Id, beneficiary.Category, beneficiary.Label, beneficiary.Provider, beneficiary.PaypartnerCode,
        beneficiary.AccountType, beneficiary.AccountName, beneficiary.AccountNumberMasked,
        beneficiary.Currency, beneficiary.IsActive, beneficiary.CreatedAt, beneficiary.UpdatedAt,
        beneficiary.StaffMemberId);

    private static PaymentSettlementDto ToSettlementDto(TenantPaymentSettlement settlement) => new(
        settlement.Id, settlement.PaymentId, settlement.Amount, settlement.Currency, settlement.Status,
        settlement.TransferReference, settlement.PayoutId, settlement.FailureReason,
        settlement.CreatedAt, settlement.UpdatedAt);

    private static string MaskAccountNumber(string accountNumber) =>
        accountNumber.Length <= 4 ? new string('*', accountNumber.Length) : $"****{accountNumber[^4..]}";

    private IDataProtector BeneficiaryAccountProtector(Guid tenantId) =>
        _dataProtectionProvider.CreateProtector(
            "HospitalitySaaS.TenantPaymentBeneficiary.AccountNumber.v1", tenantId.ToString("D"));

    private string UnprotectAccountNumber(Guid tenantId, string protectedAccountNumber, bool isBeneficiary) =>
        isBeneficiary
            ? BeneficiaryAccountProtector(tenantId).Unprotect(protectedAccountNumber)
            : _payoutAccountProtector.Unprotect(protectedAccountNumber);

    private static void UpdateAccountBalances(TenantPaymentAccount account, AccountBalances balances)
    {
        account.CollectionAccountId = balances.CollectionAccountId;
        account.CollectionBalance = balances.CollectionBalance;
        account.CollectionAvailableBalance = balances.CollectionAvailableBalance;
        account.CollectionCurrency = balances.CollectionCurrency;
        account.PayoutAccountId = balances.PayoutAccountId;
        account.PayoutBalance = balances.PayoutBalance;
        account.PayoutAvailableBalance = balances.PayoutAvailableBalance;
        account.PayoutCurrency = balances.PayoutCurrency;
        account.LastSyncedAt = DateTimeOffset.UtcNow;
        account.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private static TransferDto ToTransferDto(TenantAccountTransfer t) => new(
        t.Id, t.Amount, t.Currency, t.FromAccountType, t.ToAccountType,
        t.ProviderReference, t.Status, t.FailureReason, t.InitiatedBy,
        t.CreatedAt, t.CompletedAt
    );
}
