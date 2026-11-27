using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payments;

public sealed record PaymentAccountMappingDto(
    Guid Id,
    Guid CollectionAssetAccountId,
    Guid CollectionCounterAccountId,
    Guid PayoutAssetAccountId,
    Guid PayoutCounterAccountId,
    Guid RefundAccountId,
    Guid ProviderFeeExpenseAccountId,
    DateTimeOffset UpdatedAt);

public sealed record UpdatePaymentAccountMappingRequest(
    Guid CollectionAssetAccountId,
    Guid CollectionCounterAccountId,
    Guid PayoutAssetAccountId,
    Guid PayoutCounterAccountId,
    Guid RefundAccountId,
    Guid ProviderFeeExpenseAccountId);

public sealed record PaymentAccountingReconciliationResult(
    int DraftsCreated,
    IReadOnlyList<string> Errors);

public sealed class PaymentAccountingService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly FinanceService _financeService;

    public PaymentAccountingService(
        AppDbContext db,
        ITenantContext tenantContext,
        FinanceService financeService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _financeService = financeService;
    }

    public async Task<PaymentAccountMappingDto?> GetMappingAsync(CancellationToken ct)
    {
        var mapping = await _db.TenantPaymentAccountMappings.AsNoTracking().FirstOrDefaultAsync(ct);
        return mapping is null ? null : ToDto(mapping);
    }

    public async Task<(bool Success, string? Error, PaymentAccountMappingDto? Mapping)> UpdateMappingAsync(
        UpdatePaymentAccountMappingRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return (false, "No tenant resolved for this request.", null);

        (Guid Id, Func<ChartOfAccount, bool> IsValid)[] requirements =
        {
            (Id: request.CollectionAssetAccountId, IsValid: (ChartOfAccount account) => account.AccountType == "Asset" && account.NormalBalance == "Debit"),
            (Id: request.CollectionCounterAccountId, IsValid: (ChartOfAccount account) =>
                account.AccountType == "Asset" && account.NormalBalance == "Debit"
                || (account.AccountType is "Liability" or "Revenue") && account.NormalBalance == "Credit"),
            (Id: request.PayoutAssetAccountId, IsValid: (ChartOfAccount account) => account.AccountType == "Asset" && account.NormalBalance == "Debit"),
            (Id: request.PayoutCounterAccountId, IsValid: (ChartOfAccount account) =>
                account.AccountType == "Expense" && account.NormalBalance == "Debit"
                || (account.AccountType == "Liability" && account.NormalBalance == "Credit")),
            (Id: request.RefundAccountId, IsValid: (ChartOfAccount account) =>
                account.AccountType == "Expense" && account.NormalBalance == "Debit"
                || account.AccountType == "Revenue" && account.NormalBalance == "Credit"),
            (Id: request.ProviderFeeExpenseAccountId, IsValid: (ChartOfAccount account) => account.AccountType == "Expense" && account.NormalBalance == "Debit")
        };
        if (requirements.Any(item => item.Id == Guid.Empty)
            || request.CollectionAssetAccountId == request.PayoutAssetAccountId)
            return (false, "Select distinct Collection and Payout asset accounts and complete every transaction mapping.", null);

        var accountIds = requirements.Select(item => item.Id).Distinct().ToList();
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => accountIds.Contains(account.Id) && account.IsActive && account.VenueId == null)
            .ToDictionaryAsync(account => account.Id, ct);
        if (requirements.Any(requirement => !accounts.TryGetValue(requirement.Id, out var account)
            || !requirement.IsValid(account)))
            return (false, "Mappings must use active tenant-wide chart accounts with the required account types and normal balances.", null);

        var mapping = await _db.TenantPaymentAccountMappings.FirstOrDefaultAsync(ct);
        if (mapping is null)
        {
            mapping = new TenantPaymentAccountMapping { TenantId = tenantId };
            _db.TenantPaymentAccountMappings.Add(mapping);
        }

        mapping.CollectionAssetAccountId = request.CollectionAssetAccountId;
        mapping.CollectionCounterAccountId = request.CollectionCounterAccountId;
        mapping.PayoutAssetAccountId = request.PayoutAssetAccountId;
        mapping.PayoutCounterAccountId = request.PayoutCounterAccountId;
        mapping.RefundAccountId = request.RefundAccountId;
        mapping.ProviderFeeExpenseAccountId = request.ProviderFeeExpenseAccountId;
        mapping.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null, ToDto(mapping));
    }

    public async Task<FinanceOperationResult> CreateCollectionDraftAsync(
        Payment payment,
        Guid? venueId,
        CancellationToken ct)
    {
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(payment.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        return await CreateDraftAsync(
            payment.Id,
            "collection",
            payment.Amount,
            mapping.Mapping!.CollectionAssetAccountId,
            mapping.Mapping.CollectionCounterAccountId,
            debitFirst: true,
            $"Eganow collection {payment.ProviderPaymentIntentId}",
            venueId,
            DateOnly.FromDateTime((payment.SucceededAt ?? payment.CreatedAt).UtcDateTime),
            ct);
    }

    public async Task<FinanceOperationResult> CreateRefundDraftAsync(Payment payment, Guid? venueId, CancellationToken ct)
    {
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(payment.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        return await CreateDraftAsync(
            payment.Id,
            "refund",
            payment.Amount,
            mapping.Mapping!.RefundAccountId,
            mapping.Mapping.PayoutAssetAccountId,
            debitFirst: true,
            $"Eganow refund {payment.ProviderPaymentIntentId}",
            venueId,
            DateOnly.FromDateTime((payment.RefundedAt ?? DateTimeOffset.UtcNow).UtcDateTime),
            ct);
    }

    public async Task<FinanceOperationResult> CreatePayoutDraftAsync(Guid payoutId, CancellationToken ct)
    {
        var payout = await _db.Set<TenantPaymentPayout>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == payoutId, ct);
        if (payout is null || payout.Status != "successful")
            return new FinanceOperationResult(false, "Only a successful payout can be reconciled to a draft journal.");
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(payout.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        return await CreateDraftAsync(
            payout.Id,
            "payout",
            payout.Amount,
            mapping.Mapping!.PayoutCounterAccountId,
            mapping.Mapping.PayoutAssetAccountId,
            debitFirst: true,
            $"Eganow payout {payout.TransactionId}",
            payout.VenueId,
            DateOnly.FromDateTime((payout.CompletedAt ?? payout.CreatedAt).UtcDateTime),
            ct);
    }

    public async Task<FinanceOperationResult> CreateTransferDraftAsync(Guid transferId, CancellationToken ct)
    {
        var transfer = await _db.TenantAccountTransfers.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == transferId, ct);
        if (transfer is null || transfer.Status != "completed")
            return new FinanceOperationResult(false, "Only a completed internal transfer can be reconciled to a draft journal.");
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(transfer.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        return await CreateDraftAsync(
            transfer.Id,
            "internal_transfer",
            transfer.Amount,
            mapping.Mapping!.PayoutAssetAccountId,
            mapping.Mapping.CollectionAssetAccountId,
            debitFirst: true,
            "Eganow internal transfer: Collection to Payout",
            null,
            DateOnly.FromDateTime((transfer.CompletedAt ?? transfer.CreatedAt).UtcDateTime),
            ct);
    }

    public async Task<PaymentAccountingReconciliationResult> ReconcileCompletedTransactionsAsync(CancellationToken ct)
    {
        var errors = new List<string>();
        var draftsCreated = 0;
        var payments = await _db.Payments.AsNoTracking()
            .Where(payment => payment.Status == PaymentRecordStatus.Succeeded || payment.Status == PaymentRecordStatus.Refunded)
            .OrderBy(payment => payment.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        foreach (var payment in payments)
        {
            var venueId = await _db.Set<Order>().AsNoTracking()
                .Where(order => order.Id == payment.OrderId)
                .Select(order => (Guid?)order.VenueId)
                .FirstOrDefaultAsync(ct);
            var collectionDraft = await CreateCollectionDraftAsync(payment, venueId, ct);
            TrackResult(collectionDraft, $"Payment {payment.Id}", errors, ref draftsCreated);
            if (payment.Status == PaymentRecordStatus.Refunded)
            {
                var refundDraft = await CreateRefundDraftAsync(payment, venueId, ct);
                TrackResult(refundDraft, $"Refund {payment.Id}", errors, ref draftsCreated);
            }
        }

        var payouts = await _db.Set<TenantPaymentPayout>().AsNoTracking()
            .Where(item => item.Status == "successful")
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .ToListAsync(ct);
        foreach (var payout in payouts)
        {
            var result = await CreatePayoutDraftAsync(payout.Id, ct);
            TrackResult(result, $"Payout {payout.Id}", errors, ref draftsCreated);
        }

        var transfers = await _db.TenantAccountTransfers.AsNoTracking()
            .Where(item => item.Status == "completed")
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .ToListAsync(ct);
        foreach (var transfer in transfers)
        {
            var result = await CreateTransferDraftAsync(transfer.Id, ct);
            TrackResult(result, $"Transfer {transfer.Id}", errors, ref draftsCreated);
        }

        return new PaymentAccountingReconciliationResult(draftsCreated, errors);
    }

    private async Task<(TenantPaymentAccountMapping? Mapping, string? Error)> GetRequiredMappingAsync(CancellationToken ct)
    {
        var mapping = await _db.TenantPaymentAccountMappings.AsNoTracking().FirstOrDefaultAsync(ct);
        return mapping is null
            ? (null, "Configure payment account mappings before reconciling transactions to Finance journals.")
            : (mapping, null);
    }

    private async Task<string?> ValidateBaseCurrencyAsync(string currency, CancellationToken ct)
    {
        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return "Finance settings were not initialized for this tenant.";
        return string.Equals(settings.BaseCurrencyCode, currency, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"Transaction currency {currency} does not match Finance base currency {settings.BaseCurrencyCode}; configure FX accounting before journal reconciliation.";
    }

    private Task<FinanceOperationResult> CreateDraftAsync(
        Guid sourceId,
        string kind,
        decimal amount,
        Guid debitAccountId,
        Guid creditAccountId,
        bool debitFirst,
        string description,
        Guid? venueId,
        DateOnly journalDate,
        CancellationToken ct)
    {
        if (amount <= 0 || decimal.Round(amount, 4) != amount)
            return Task.FromResult(new FinanceOperationResult(false, "Transaction amount cannot be represented in the Finance ledger precision."));

        var lines = debitFirst
            ? new[]
            {
                new JournalLineRequest(debitAccountId, amount, 0m, description),
                new JournalLineRequest(creditAccountId, 0m, amount, description)
            }
            : new[]
            {
                new JournalLineRequest(creditAccountId, 0m, amount, description),
                new JournalLineRequest(debitAccountId, amount, 0m, description)
            };
        return _financeService.CreateEganowJournalDraftAsync(new CreateJournalDraftRequest(
            IdempotencyKey(sourceId, kind),
            journalDate,
            venueId,
            description,
            lines,
            sourceId), kind, ct);
    }

    private static Guid IdempotencyKey(Guid sourceId, string kind)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{sourceId:N}:{kind}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static void TrackResult(
        FinanceOperationResult result,
        string transactionName,
        ICollection<string> errors,
        ref int draftsCreated)
    {
        if (!result.Success)
            errors.Add($"{transactionName}: {result.Error}");
        else if (!result.AlreadyApplied)
            draftsCreated++;
    }

    private static PaymentAccountMappingDto ToDto(TenantPaymentAccountMapping mapping) => new(
        mapping.Id,
        mapping.CollectionAssetAccountId,
        mapping.CollectionCounterAccountId,
        mapping.PayoutAssetAccountId,
        mapping.PayoutCounterAccountId,
        mapping.RefundAccountId,
        mapping.ProviderFeeExpenseAccountId,
        mapping.UpdatedAt);
}
