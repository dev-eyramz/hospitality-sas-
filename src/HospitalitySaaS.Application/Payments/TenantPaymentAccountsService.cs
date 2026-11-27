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
        string SettlementMode
    );

    public record PayoutDestinationRequest(
        [property: Required, StringLength(100)] string PartnerCode,
        [property: Required, StringLength(10)] string AccountType,
        [property: Required, StringLength(120)] string AccountName,
        [property: StringLength(100)] string? AccountNumber,
        string SettlementMode = "accumulate");

    public record PayoutRequest(Guid IdempotencyKey, decimal Amount, string? Narration, Guid? VenueId = null);

    public record PayoutDto(
        Guid Id, Guid? VenueId, string TransactionId, string? EganowReferenceNo, string PaypartnerCode,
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

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var partners = await gateway.SearchEganowPartnersAsync("GH0233", true, ct);
        var partner = partners.FirstOrDefault(item =>
            string.Equals(item.PaypartnerCode, request.PartnerCode, StringComparison.OrdinalIgnoreCase));
        var expectedType = type == "bank" ? "BANK" : "MOMO";
        if (partner is null || !string.Equals(partner.TransType, expectedType, StringComparison.OrdinalIgnoreCase))
            return (false, "Selected payout partner does not match the bank or mobile-money account type.", null);

        if (settlementMode == "immediate")
        {
            var payoutConfig = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
                .AnyAsync(item => item.TenantId == tenantId
                    && item.Provider == PaymentGatewayProvider.Eganow
                    && item.IsActive
                    && !string.IsNullOrWhiteSpace(item.WebhookUrl), ct);
            if (!payoutConfig)
                return (false, "Immediate settlement requires active Eganow credentials and a payout callback URL.", null);
        }

        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == "eganow", ct);
        if (string.IsNullOrWhiteSpace(request.AccountNumber)
            && string.IsNullOrWhiteSpace(account?.PayoutAccountNumberProtected))
            return (false, "A bank or mobile-money account number is required.", null);
        if (account is null)
        {
            account = new TenantPaymentAccount
            {
                TenantId = tenantId,
                Provider = "eganow",
                CreatedAt = DateTimeOffset.UtcNow
            };
            _db.TenantPaymentAccounts.Add(account);
        }

        account.PayoutPartnerCode = partner.PaypartnerCode;
        account.PayoutAccountType = type;
        account.PayoutAccountName = request.AccountName.Trim();
        if (!string.IsNullOrWhiteSpace(request.AccountNumber))
            account.PayoutAccountNumberProtected = _payoutAccountProtector.Protect(request.AccountNumber.Trim());
        account.SettlementMode = settlementMode;
        account.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null, ToDto(account));
    }

    public async Task<IReadOnlyList<EganowPartner>> GetPayoutPartnersAsync(Guid tenantId, CancellationToken ct)
    {
        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        return (await gateway.SearchEganowPartnersAsync("GH0233", true, ct))
            .Where(item => string.Equals(item.TransType, "BANK", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.TransType, "MOMO", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public async Task<(bool Success, string? Error, PayoutDto? Payout)> InitiatePayoutAsync(
        Guid tenantId, PayoutRequest request, string initiatedBy, CancellationToken ct)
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
            var requestedNarration = request.Narration?.Trim();
            if (existing.Amount != request.Amount
                || request.VenueId.HasValue && existing.VenueId != request.VenueId
                || !string.Equals(existing.Narration, requestedNarration, StringComparison.Ordinal))
                return (false, "This idempotency key was already used for a different payout.", ToPayoutDto(existing));
            return (true, null, ToPayoutDto(existing));
        }

        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == "eganow", ct);
        if (account is null
            || string.IsNullOrWhiteSpace(account.PayoutPartnerCode)
            || string.IsNullOrWhiteSpace(account.PayoutAccountType)
            || string.IsNullOrWhiteSpace(account.PayoutAccountName)
            || string.IsNullOrWhiteSpace(account.PayoutAccountNumberProtected))
            return (false, "Configure the external bank or mobile-money payout account first.", null);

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

        var gatewayConfig = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.Provider == PaymentGatewayProvider.Eganow && item.IsActive)
            .OrderBy(item => item.ServiceLabel == "" ? 0 : 1)
            .ThenBy(item => item.ServiceLabel)
            .FirstOrDefaultAsync(ct);
        if (gatewayConfig is null || string.IsNullOrWhiteSpace(gatewayConfig.WebhookUrl))
            return (false, "Active Eganow credentials and a callback URL are required for payouts.", null);

        var gateway = await _gatewayFactory.GetPluggableGatewayAsync(tenantId, PaymentGatewayProvider.Eganow, ct);
        if (gateway is null)
            return (false, "No active Eganow configuration is available for this tenant.", null);

        var balances = await gateway.GetAccountBalancesAsync(ct);
        if (balances is null)
            return (false, "Could not verify the current Eganow balances. Sync balances and try again.", null);
        var availablePayoutBalance = balances.PayoutAvailableBalance ?? balances.PayoutBalance;
        if (availablePayoutBalance < request.Amount)
            return (false, $"Insufficient payout balance. Available: {availablePayoutBalance:0.00} {balances.PayoutCurrency}. Transfer funds from Collection to Payout first.", null);

        UpdateAccountBalances(account, balances);

        var transactionId = EganowTransactionIdGenerator.ForTenant(
            tenant.Name, venue.Name, EganowTransactionDirection.Payout, DateTimeOffset.UtcNow);
        while (await _db.Set<TenantPaymentPayout>().AnyAsync(item => item.TransactionId == transactionId, ct))
        {
            transactionId = EganowTransactionIdGenerator.ForTenant(
                tenant.Name, venue.Name, EganowTransactionDirection.Payout, DateTimeOffset.UtcNow);
        }
        var payout = new TenantPaymentPayout
        {
            TenantId = tenantId,
            VenueId = venue.Id,
            IdempotencyKey = request.IdempotencyKey,
            TransactionId = transactionId,
            PaypartnerCode = account.PayoutPartnerCode,
            AccountType = account.PayoutAccountType,
            AccountName = account.PayoutAccountName,
            AccountNumberMasked = MaskAccountNumber(_payoutAccountProtector.Unprotect(account.PayoutAccountNumberProtected)),
            Amount = request.Amount,
            Currency = account.PayoutCurrency,
            Narration = request.Narration?.Trim(),
            Status = "pending",
            InitiatedBy = initiatedBy,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<TenantPaymentPayout>().Add(payout);
        await _db.SaveChangesAsync(ct);

        var result = await gateway.InitiatePayoutAsync(new EganowPayoutRequest(
            transactionId, payout.PaypartnerCode, _payoutAccountProtector.Unprotect(account.PayoutAccountNumberProtected),
            payout.AccountName, payout.Amount, payout.Currency, payout.Narration,
            gatewayConfig.WebhookUrl), ct);

        payout.EganowReferenceNo = result.EganowReferenceNo;
        payout.Status = result.Status;
        payout.FailureReason = result.Status == "failed" ? result.Error : null;
        payout.UpdatedAt = DateTimeOffset.UtcNow;
        if (result.Status is "successful" or "failed" or "expired" or "cancelled")
            payout.CompletedAt = payout.UpdatedAt;
        var balancesAfterPayout = await gateway.GetAccountBalancesAsync(ct);
        if (balancesAfterPayout is not null)
            UpdateAccountBalances(account, balancesAfterPayout);
        await _db.SaveChangesAsync(ct);
        if (payout.Status == "successful" && _accountingService is not null)
            LogDraftFailure(await _accountingService.CreatePayoutDraftAsync(payout.Id, ct), payout.Id);

        return result.Success
            ? (true, null, ToPayoutDto(payout))
            : (false, result.Error ?? "Eganow rejected the payout.", ToPayoutDto(payout));
    }

    public async Task<(bool Success, string? Error, PayoutDto? Payout)> RefreshPayoutAsync(
        Guid tenantId, Guid payoutId, CancellationToken ct)
    {
        var payout = await _db.Set<TenantPaymentPayout>()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == payoutId, ct);
        if (payout is null)
            return (false, "Payout not found.", null);
        if (payout.Status != "pending")
            return (true, null, ToPayoutDto(payout));

        var gateway = await _gatewayFactory.GetPluggableGatewayAsync(tenantId, PaymentGatewayProvider.Eganow, ct);
        if (gateway is null)
            return (false, "No active Eganow configuration is available for this tenant.", ToPayoutDto(payout));
        var result = await gateway.CheckPayoutStatusAsync(payout.TransactionId, ct);
        if (result is null)
            return (false, "Eganow could not determine the payout status. Try again later.", ToPayoutDto(payout));

        if (result.Status != PaymentCheckStatus.Pending)
        {
            payout.Status = result.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed";
            payout.FailureReason = result.FailureReason;
            payout.CompletedAt = DateTimeOffset.UtcNow;
            payout.UpdatedAt = payout.CompletedAt.Value;
            var account = await _db.TenantPaymentAccounts
                .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == "eganow", ct);
            var balances = await gateway.GetAccountBalancesAsync(ct);
            if (account is not null && balances is not null)
                UpdateAccountBalances(account, balances);
            await _db.SaveChangesAsync(ct);
            await UpdateSettlementStatusForPayoutAsync(payout.Id, payout.Status, payout.FailureReason, ct);
            if (payout.Status == "successful" && _accountingService is not null)
                LogDraftFailure(await _accountingService.CreatePayoutDraftAsync(payout.Id, ct), payout.Id);
        }
        return (true, null, ToPayoutDto(payout));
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
        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Provider == "eganow", ct);
        if (account?.SettlementMode != "immediate")
            return null;

        var payment = await _db.Set<Payment>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == paymentId && item.Status == PaymentRecordStatus.Succeeded, ct);
        if (payment is null)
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
        settlement.Status = "payout_pending";
        settlement.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        var payout = await InitiatePayoutAsync(tenantId,
            new PayoutRequest(payment.Id, payment.Amount, $"Automatic settlement for payment {payment.Id:N}", order.VenueId),
            "automatic", ct);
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
        var account = await _db.TenantPaymentAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

        return account is null ? null : ToDto(account);
    }

    /// <summary>
    /// Syncs the tenant's account balances from the provider and
    /// returns the updated account. Creates the account record if
    /// it doesn't exist yet.
    /// </summary>
    public async Task<PaymentAccountDto?> SyncBalancesAsync(Guid tenantId, CancellationToken ct)
    {
        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var balances = await gateway.GetAccountBalancesAsync(ct);

        if (balances is null)
            return null;

        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

        if (account is null)
        {
            account = new TenantPaymentAccount
            {
                TenantId = tenantId,
                Provider = "eganow",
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

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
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
                .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

            var balancesAfter = await gateway.GetAccountBalancesAsync(ct);
            if (account is null)
            {
                account = new TenantPaymentAccount
                {
                    TenantId = tenantId,
                    Provider = "eganow",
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
    public async Task<string?> ValidatePayoutBalanceAsync(Guid tenantId, decimal amount, CancellationToken ct)
    {
        var account = await _db.TenantPaymentAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

        if (account is null)
            return "No payment account configured. Please sync balances first.";

        var availablePayoutBalance = account.PayoutAvailableBalance ?? account.PayoutBalance;
        if (availablePayoutBalance < amount)
            return $"Insufficient payout balance. Required: {amount}, Available: {availablePayoutBalance}. Transfer funds from Collection to Payout first.";

        return null;
    }

    private PaymentAccountDto ToDto(TenantPaymentAccount a) => new(
        a.Id, a.TenantId, a.Provider,
        a.CollectionAccountId, a.CollectionBalance, a.CollectionAvailableBalance, a.CollectionCurrency,
        a.PayoutAccountId, a.PayoutBalance, a.PayoutAvailableBalance, a.PayoutCurrency,
        a.LastSyncedAt, a.PayoutPartnerCode, a.PayoutAccountType, a.PayoutAccountName,
        a.PayoutAccountNumberProtected is null
            ? null
            : MaskAccountNumber(_payoutAccountProtector.Unprotect(a.PayoutAccountNumberProtected)),
        a.SettlementMode
    );

    private static PayoutDto ToPayoutDto(TenantPaymentPayout payout) => new(
        payout.Id, payout.VenueId, payout.TransactionId, payout.EganowReferenceNo, payout.PaypartnerCode,
        payout.AccountType, payout.AccountName, payout.AccountNumberMasked, payout.Amount,
        payout.Currency, payout.Narration, payout.Status, payout.FailureReason,
        payout.InitiatedBy, payout.CreatedAt, payout.CompletedAt);

    private static PaymentSettlementDto ToSettlementDto(TenantPaymentSettlement settlement) => new(
        settlement.Id, settlement.PaymentId, settlement.Amount, settlement.Currency, settlement.Status,
        settlement.TransferReference, settlement.PayoutId, settlement.FailureReason,
        settlement.CreatedAt, settlement.UpdatedAt);

    private static string MaskAccountNumber(string accountNumber) =>
        accountNumber.Length <= 4 ? new string('*', accountNumber.Length) : $"****{accountNumber[^4..]}";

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
