using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.MealBooking;

public sealed record MealFinanceAccountOption(
    Guid Id, string Code, string Name, string AccountType, bool IsActive);

public sealed record MealBookingFinanceSettingsDto(
    Guid? CollectionAccountId,
    Guid? PrepaidLiabilityAccountId,
    Guid? ReceivableAccountId,
    Guid? MealRevenueAccountId,
    string? BaseCurrencyCode,
    IReadOnlyList<MealFinanceAccountOption> Accounts);

public sealed record UpdateMealBookingFinanceSettingsRequest(
    Guid CollectionAccountId,
    Guid PrepaidLiabilityAccountId,
    Guid ReceivableAccountId,
    Guid MealRevenueAccountId);

public sealed class MealBookingFinanceService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public MealBookingFinanceService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<MealBookingFinanceSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        var settings = await _db.MealBookingFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        var currency = await _db.TenantFinanceSettings.AsNoTracking()
            .Select(item => item.BaseCurrencyCode)
            .FirstOrDefaultAsync(ct);
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => account.IsActive && account.VenueId == null)
            .OrderBy(account => account.Code)
            .Select(account => new MealFinanceAccountOption(
                account.Id, account.Code, account.Name, account.AccountType, account.IsActive))
            .ToListAsync(ct);
        return new MealBookingFinanceSettingsDto(
            settings?.CollectionAccountId,
            settings?.PrepaidLiabilityAccountId,
            settings?.ReceivableAccountId,
            settings?.MealRevenueAccountId,
            currency,
            accounts);
    }

    public async Task<(bool Success, string? Error)> UpdateSettingsAsync(
        UpdateMealBookingFinanceSettingsRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return (false, "Tenant context is required.");

        if (new[]
            {
                request.CollectionAccountId,
                request.PrepaidLiabilityAccountId,
                request.ReceivableAccountId,
                request.MealRevenueAccountId
            }.Distinct().Count() != 4)
            return (false, "Use a different account for each meal accounting role.");

        var requiredTypes = new Dictionary<Guid, string>
        {
            [request.CollectionAccountId] = "Asset",
            [request.PrepaidLiabilityAccountId] = "Liability",
            [request.ReceivableAccountId] = "Asset",
            [request.MealRevenueAccountId] = "Revenue",
        };
        if (requiredTypes.Keys.Any(id => id == Guid.Empty))
            return (false, "Select all four meal accounting accounts.");

        var accountIds = requiredTypes.Keys.ToList();
        var accounts = await _db.ChartOfAccounts
            .Where(account => accountIds.Contains(account.Id) && account.VenueId == null && account.IsActive)
            .ToDictionaryAsync(account => account.Id, ct);
        if (accounts.Count != requiredTypes.Count ||
            requiredTypes.Any(pair => !accounts.TryGetValue(pair.Key, out var account)
                || !string.Equals(account.AccountType, pair.Value, StringComparison.OrdinalIgnoreCase)))
            return (false, "Choose active tenant-wide accounts with the required account types.");

        var settings = await _db.MealBookingFinanceSettings.FirstOrDefaultAsync(ct);
        var now = DateTimeOffset.UtcNow;
        if (settings is null)
        {
            settings = new MealBookingFinanceSettings
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CreatedAt = now
            };
            _db.MealBookingFinanceSettings.Add(settings);
        }

        settings.CollectionAccountId = request.CollectionAccountId;
        settings.PrepaidLiabilityAccountId = request.PrepaidLiabilityAccountId;
        settings.ReceivableAccountId = request.ReceivableAccountId;
        settings.MealRevenueAccountId = request.MealRevenueAccountId;
        settings.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public Task<FinanceOperationResult> PostDepositAsync(
        ContractEntity entity, Guid ledgerEntryId, decimal amount, CancellationToken ct) =>
        PostJournalAsync(entity, ledgerEntryId, "meal_credit_collection", "Meal credit deposit",
            amount, ct, debitAccount: "collection", prepaid: true);

    public Task<FinanceOperationResult> PostOrderAsync(
        ContractEntity entity, Guid orderId, decimal amount, CancellationToken ct) =>
        PostJournalAsync(entity, orderId, "meal_order_sale", "Group meal order",
            amount, ct, debitAccount: entity.BillingMode == BillingMode.Prepaid ? "prepaid" : "receivable",
            prepaid: entity.BillingMode == BillingMode.Prepaid);

    public async Task<FinanceOperationResult> ReverseOrderAsync(
        ContractEntity entity, Guid orderId, decimal amount, CancellationToken ct)
    {
        var originalSale = await _db.JournalEntries.AsNoTracking().AnyAsync(
            entry => entry.SourceType == "meal_order_sale" && entry.SourceId == orderId
                && entry.Status == "Posted", ct);
        if (!originalSale)
            return new FinanceOperationResult(true, null, AlreadyApplied: true);

        return await PostJournalAsync(entity, DeriveIdempotencyKey(orderId, "reversal"),
            "meal_order_sale_reversal", "Cancelled group meal order", amount, ct,
            debitAccount: "revenue", prepaid: entity.BillingMode == BillingMode.Prepaid,
            sourceId: orderId);
    }

    private async Task<FinanceOperationResult> PostJournalAsync(
        ContractEntity entity,
        Guid idempotencyKey,
        string sourceType,
        string description,
        decimal amount,
        CancellationToken ct,
        string debitAccount,
        bool prepaid,
        Guid? sourceId = null)
    {
        if (amount <= 0 || decimal.Round(amount, 4) != amount)
            return Failure("The meal finance amount must be positive and use no more than four decimal places.");

        var settings = await _db.MealBookingFinanceSettings.FirstOrDefaultAsync(ct);
        if (settings?.CollectionAccountId is not Guid collectionAccountId
            || settings.PrepaidLiabilityAccountId is not Guid liabilityAccountId
            || settings.ReceivableAccountId is not Guid receivableAccountId
            || settings.MealRevenueAccountId is not Guid revenueAccountId)
            return Failure("Configure meal accounting accounts before recording deposits or orders.");

        var financeSettings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (financeSettings is null)
            return Failure("Finance settings must be initialized before recording meal deposits or orders.");
        if (!string.Equals(financeSettings.BaseCurrencyCode, entity.Currency, StringComparison.OrdinalIgnoreCase))
            return Failure($"The contract currency ({entity.Currency}) must match Finance base currency ({financeSettings.BaseCurrencyCode}) before posting meal journals.");

        var accountIds = new[] { collectionAccountId, liabilityAccountId, receivableAccountId, revenueAccountId }
            .Distinct().ToArray();
        var accountsById = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => accountIds.Contains(account.Id) && account.IsActive && account.VenueId == null)
            .ToDictionaryAsync(account => account.Id, ct);
        if (accountsById.Count != accountIds.Length
            || !string.Equals(accountsById[collectionAccountId].AccountType, "Asset", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(accountsById[liabilityAccountId].AccountType, "Liability", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(accountsById[receivableAccountId].AccountType, "Asset", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(accountsById[revenueAccountId].AccountType, "Revenue", StringComparison.OrdinalIgnoreCase))
            return Failure("Meal accounting accounts are no longer active or have changed account type. Update the meal finance setup.");

        var debitId = debitAccount switch
        {
            "collection" => collectionAccountId,
            "prepaid" => liabilityAccountId,
            "receivable" => receivableAccountId,
            "revenue" => revenueAccountId,
            _ => throw new InvalidOperationException("Unsupported meal journal account side.")
        };
        var creditId = debitAccount switch
        {
            "collection" => liabilityAccountId,
            "revenue" => prepaid ? liabilityAccountId : receivableAccountId,
            _ => revenueAccountId
        };

        var debitLine = new JournalLineRequest(debitId, amount, 0m, description);
        var creditLine = new JournalLineRequest(creditId, 0m, amount, description);
        var amountText = amount.ToString(CultureInfo.InvariantCulture);
        var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{entity.Id:N}|{sourceType}|{sourceId ?? idempotencyKey:N}|{amountText}|{debitId:N}|{creditId:N}")));
        var existing = await _db.JournalEntries.FirstOrDefaultAsync(
            entry => entry.IdempotencyKey == idempotencyKey, ct);
        if (existing is not null)
            return existing.Status == "Posted" && existing.RequestHash == requestHash
                ? new FinanceOperationResult(true, null, existing.Id, AlreadyApplied: true)
                : Failure("A prior meal finance journal exists with a different request or was not posted.");

        var ownedTransaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;
        try
        {
            var tenantId = _tenantContext.TenantId
                ?? throw new InvalidOperationException("Tenant context is required.");
            var journalDate = DateOnly.FromDateTime(DateTime.UtcNow);
            var openPeriod = await _db.AccountingPeriods
                .FromSqlInterpolated($"""
                    SELECT * FROM accounting_periods
                    WHERE tenant_id = {tenantId}
                      AND venue_id IS NULL
                      AND status = 'Open'
                      AND period_start <= {journalDate}
                      AND period_end >= {journalDate}
                    FOR UPDATE
                    """)
                .FirstOrDefaultAsync(ct);
            if (openPeriod is null)
                return Failure("No open tenant-wide accounting period covers this meal transaction date.");

            var journal = new JournalEntry
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                JournalDate = journalDate,
                SourceType = sourceType,
                SourceId = sourceId ?? idempotencyKey,
                Description = $"{description}: {entity.Name}",
                Status = "Posted",
                PostedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow,
                IdempotencyKey = idempotencyKey,
                RequestHash = requestHash,
                CurrencyCode = financeSettings.BaseCurrencyCode
            };
            _db.JournalEntries.Add(journal);
            _db.JournalLines.AddRange(
                new JournalLine
                {
                    Id = Guid.NewGuid(), TenantId = tenantId, JournalEntryId = journal.Id,
                    AccountId = debitLine.AccountId, Debit = debitLine.Debit,
                    Credit = debitLine.Credit, Memo = debitLine.Memo,
                    TransactionCurrencyCode = entity.Currency, TransactionAmount = amount
                },
                new JournalLine
                {
                    Id = Guid.NewGuid(), TenantId = tenantId, JournalEntryId = journal.Id,
                    AccountId = creditLine.AccountId, Debit = creditLine.Debit,
                    Credit = creditLine.Credit, Memo = creditLine.Memo,
                    TransactionCurrencyCode = entity.Currency, TransactionAmount = -amount
                });
            await _db.SaveChangesAsync(ct);
            if (ownedTransaction is not null)
                await ownedTransaction.CommitAsync(ct);
            return new FinanceOperationResult(true, null, journal.Id);
        }
        catch (DbUpdateException exception) when (ownedTransaction is not null &&
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            if (ownedTransaction is not null)
                await ownedTransaction.RollbackAsync(ct);
            var concurrentEntry = await _db.JournalEntries.AsNoTracking()
                .FirstOrDefaultAsync(entry => entry.IdempotencyKey == idempotencyKey, ct);
            return concurrentEntry?.Status == "Posted"
                ? new FinanceOperationResult(true, null, concurrentEntry.Id, AlreadyApplied: true)
                : Failure("Could not save the meal finance journal because its idempotency key was already used.");
        }
        finally
        {
            if (ownedTransaction is not null)
                await ownedTransaction.DisposeAsync();
        }
    }

    private static Guid DeriveIdempotencyKey(Guid sourceId, string purpose)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{sourceId:N}:{purpose}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static FinanceOperationResult Failure(string error) => new(false, error);
}
