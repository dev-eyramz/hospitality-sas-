using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Finance;

public sealed record FinanceOperationResult(
    bool Success,
    string? Error,
    Guid? Id = null,
    bool AlreadyApplied = false,
    bool NotFound = false);

public sealed record CreateChartAccountRequest(
    Guid? VenueId,
    string Code,
    string Name,
    string AccountType,
    string NormalBalance,
    Guid? ParentId);

public sealed record CreateAccountingPeriodRequest(
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    Guid? VenueId);

public sealed record JournalLineRequest(
    Guid AccountId,
    decimal Debit,
    decimal Credit,
    string? Memo);

public sealed record CreateJournalDraftRequest(
    Guid IdempotencyKey,
    DateOnly JournalDate,
    Guid? VenueId,
    string? Description,
    IReadOnlyList<JournalLineRequest> Lines,
    Guid? SourceId = null);

public sealed record FinanceSettingsView(
    string BaseCurrencyCode,
    string AccountingBasis,
    short FiscalYearStartMonth,
    short FiscalYearStartDay,
    Guid? RealizedFxGainAccountId,
    Guid? RealizedFxLossAccountId,
    string PurchaseOrderReceiveFinanceMode,
    string VerifiedPaymentPostingMode);

public sealed record UpdateFinanceSettingsRequest(
    string BaseCurrencyCode,
    string AccountingBasis,
    short FiscalYearStartMonth,
    short FiscalYearStartDay,
    Guid? RealizedFxGainAccountId,
    Guid? RealizedFxLossAccountId,
    string PurchaseOrderReceiveFinanceMode,
    string? VerifiedPaymentPostingMode = null);

public sealed record CreateExchangeRateRequest(
    string SourceCurrencyCode,
    string TargetCurrencyCode,
    decimal Rate,
    DateOnly EffectiveFrom,
    string? RateSource);

public sealed record TrialBalanceLine(
    Guid AccountId,
    string Code,
    string Name,
    string AccountType,
    decimal Debit,
    decimal Credit);

public sealed partial class FinanceService
{
    private static readonly string[] AccountTypes = ["Asset", "Liability", "Equity", "Revenue", "Expense"];
    private static readonly string[] NormalBalances = ["Debit", "Credit"];
    private const decimal MaximumJournalLineAmount = 99_999_999_999_999.9999m;

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public FinanceService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<FinanceSettingsView?> GetSettingsAsync(CancellationToken ct)
    {
        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        return settings is null
            ? null
            : new FinanceSettingsView(
                settings.BaseCurrencyCode,
                settings.AccountingBasis,
                settings.FiscalYearStartMonth,
                settings.FiscalYearStartDay,
                settings.RealizedFxGainAccountId,
                settings.RealizedFxLossAccountId,
                NormalizePurchaseOrderReceiveFinanceMode(settings.PurchaseOrderReceiveFinanceMode),
                NormalizeVerifiedPaymentPostingMode(settings.VerifiedPaymentPostingMode));
    }

    public async Task<FinanceOperationResult> UpdateSettingsAsync(
        UpdateFinanceSettingsRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.BaseCurrencyCode))
            return Failure("Base currency is required.");
        var currencyCode = request.BaseCurrencyCode.Trim().ToUpperInvariant();
        if (!await _db.IsoCurrencies.AnyAsync(currency => currency.Code == currencyCode, ct))
            return Failure("Base currency must be a supported ISO 4217 currency.");
        if (request.AccountingBasis is not ("Accrual" or "Cash"))
            return Failure("Accounting basis must be Accrual or Cash.");
        if (request.FiscalYearStartMonth is < 1 or > 12 ||
            request.FiscalYearStartDay < 1 ||
            request.FiscalYearStartDay > DateTime.DaysInMonth(
                2000, Math.Clamp((int)request.FiscalYearStartMonth, 1, 12)))
            return Failure("Fiscal year start date is invalid.");
        var poReceiveFinanceMode = NormalizePurchaseOrderReceiveFinanceMode(request.PurchaseOrderReceiveFinanceMode);
        if (!IsSupportedPurchaseOrderReceiveFinanceMode(poReceiveFinanceMode))
            return Failure("Purchase order receive finance mode must be Manual or AutoDraftAp.");
        var verifiedPaymentPostingMode = request.VerifiedPaymentPostingMode is null
            ? null
            : NormalizeVerifiedPaymentPostingMode(request.VerifiedPaymentPostingMode);
        if (verifiedPaymentPostingMode is not null && !IsSupportedVerifiedPaymentPostingMode(verifiedPaymentPostingMode))
            return Failure("Verified payment posting mode must be AutoPost or DraftForReview.");

        var gainAccountId = request.RealizedFxGainAccountId;
        var lossAccountId = request.RealizedFxLossAccountId;
        var accountsToValidate = new[] { gainAccountId, lossAccountId }
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        if (accountsToValidate.Length > 0)
        {
            var accountQuery = _db.ChartOfAccounts.AsNoTracking();
            if (gainAccountId is Guid gainIdForQuery && lossAccountId is Guid lossIdForQuery)
                accountQuery = accountQuery.Where(account =>
                    account.Id == gainIdForQuery || account.Id == lossIdForQuery);
            else if (gainAccountId is Guid onlyGainId)
                accountQuery = accountQuery.Where(account => account.Id == onlyGainId);
            else if (lossAccountId is Guid onlyLossId)
                accountQuery = accountQuery.Where(account => account.Id == onlyLossId);

            var accounts = await accountQuery
                .Where(account => account.IsActive)
                .ToListAsync(ct);
            if (accounts.Count != accountsToValidate.Length)
                return Failure("FX gain and loss mappings must reference active tenant accounts.");
            if (accounts.Any(account => account.VenueId is not null))
                return Failure("Tenant FX gain and loss mappings must use tenant-wide accounts.");
            if (gainAccountId is Guid gainId &&
                accounts.Single(account => account.Id == gainId).AccountType != "Revenue")
                return Failure("The realized FX gain mapping must be a Revenue account.");
            if (lossAccountId is Guid lossId &&
                accounts.Single(account => account.Id == lossId).AccountType != "Expense")
                return Failure("The realized FX loss mapping must be an Expense account.");
        }

        var settings = await _db.TenantFinanceSettings.FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        if (settings.BaseCurrencyCode != currencyCode &&
            (await _db.JournalEntries.AnyAsync(ct) ||
             await _db.ArInvoices.AnyAsync(ct) ||
             await _db.ApInvoices.AnyAsync(ct) ||
             await _db.BankAccounts.AnyAsync(ct) ||
             await _db.TenantExchangeRates.AnyAsync(ct)))
            return Failure("Tenant base currency cannot change after finance transactions, bank accounts, or exchange rates have been created.");
        settings.BaseCurrencyCode = currencyCode;
        settings.AccountingBasis = request.AccountingBasis;
        settings.FiscalYearStartMonth = request.FiscalYearStartMonth;
        settings.FiscalYearStartDay = request.FiscalYearStartDay;
        settings.RealizedFxGainAccountId = request.RealizedFxGainAccountId;
        settings.RealizedFxLossAccountId = request.RealizedFxLossAccountId;
        settings.PurchaseOrderReceiveFinanceMode = poReceiveFinanceMode;
        if (verifiedPaymentPostingMode is not null)
            settings.VerifiedPaymentPostingMode = verifiedPaymentPostingMode;
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Success(settings.Id);
    }

    private static string NormalizePurchaseOrderReceiveFinanceMode(string? mode) =>
        string.IsNullOrWhiteSpace(mode) ? "Manual" : mode.Trim();

    private static bool IsSupportedPurchaseOrderReceiveFinanceMode(string mode) =>
        mode is "Manual" or "AutoDraftAp";

    private static string NormalizeVerifiedPaymentPostingMode(string? mode) =>
        string.IsNullOrWhiteSpace(mode) ? "AutoPost" : mode.Trim();

    private static bool IsSupportedVerifiedPaymentPostingMode(string mode) =>
        mode is "AutoPost" or "DraftForReview";

    public async Task<FinanceOperationResult> CreateExchangeRateDraftAsync(
        CreateExchangeRateRequest request,
        Guid actorId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");

        if (string.IsNullOrWhiteSpace(request.SourceCurrencyCode) ||
            string.IsNullOrWhiteSpace(request.TargetCurrencyCode))
            return Failure("Source and target currency codes are required.");
        var sourceCode = request.SourceCurrencyCode.Trim().ToUpperInvariant();
        var targetCode = request.TargetCurrencyCode.Trim().ToUpperInvariant();
        if (sourceCode == targetCode)
            return Failure("Source and target currencies must differ.");
        if (request.Rate <= 0 ||
            request.Rate > 9_999_999_999.99999999m ||
            decimal.Round(request.Rate, 8) != request.Rate)
            return Failure("Exchange rate must be positive and have no more than eight decimal places.");
        if (string.IsNullOrWhiteSpace(request.RateSource) || request.RateSource.Trim().Length > 80)
            return Failure("Rate source is required and must be at most 80 characters.");

        var currencies = await _db.IsoCurrencies.AsNoTracking()
            .Where(currency => currency.Code == sourceCode || currency.Code == targetCode)
            .Select(currency => currency.Code)
            .ToListAsync(ct);
        if (currencies.Count != 2)
            return Failure("Both currencies must be supported ISO 4217 currencies.");

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        if (targetCode != settings.BaseCurrencyCode)
            return Failure("Exchange-rate target currency must be the tenant base currency.");

        var rate = new TenantExchangeRate
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SourceCurrencyCode = sourceCode,
            TargetCurrencyCode = targetCode,
            Rate = request.Rate,
            EffectiveFrom = request.EffectiveFrom,
            Status = "Draft",
            RateSource = request.RateSource.Trim(),
            CreatedByUserId = actorId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.TenantExchangeRates.Add(rate);
        await _db.SaveChangesAsync(ct);
        return Success(rate.Id);
    }

    public async Task<FinanceOperationResult> ReviewExchangeRateAsync(
        Guid rateId,
        Guid actorId,
        bool approve,
        string? note,
        CancellationToken ct)
    {
        if (note is not null && note.Trim().Length > 500)
            return Failure("Review note must be at most 500 characters.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var rate = await _db.TenantExchangeRates
            .FromSqlInterpolated($"SELECT * FROM tenant_exchange_rates WHERE id = {rateId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (rate is null)
            return Failure("Exchange rate not found.", notFound: true);

        var nextStatus = approve ? "Approved" : "Rejected";
        if (rate.Status == nextStatus)
            return Success(rate.Id, alreadyApplied: true);
        if (rate.Status != "Draft")
            return Failure("Only a draft exchange rate can be reviewed.");

        if (approve)
        {
            var settings = await _db.TenantFinanceSettings
                .FromSqlInterpolated($"SELECT * FROM tenant_finance_settings WHERE tenant_id = {rate.TenantId} FOR SHARE")
                .FirstOrDefaultAsync(ct);
            if (settings is null || rate.TargetCurrencyCode != settings.BaseCurrencyCode)
                return Failure("The rate target must match the current tenant base currency.");
        }

        rate.Status = nextStatus;
        rate.ReviewedByUserId = actorId;
        rate.ReviewedAt = DateTimeOffset.UtcNow;
        rate.ReviewNote = note?.Trim();
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(rate.Id);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Failure("An approved rate already exists for this currency pair and effective date.");
        }
    }

    public async Task<FinanceOperationResult> CreateAccountAsync(
        CreateChartAccountRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");

        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            return Failure("Account code and name are required.");
        var code = request.Code.Trim();
        var name = request.Name.Trim();
        if (code.Length is 0 or > 32 || name.Length is 0 or > 160)
            return Failure("Account code and name are required and must be within their supported lengths.");
        if (!AccountTypes.Contains(request.AccountType, StringComparer.Ordinal))
            return Failure("Account type must be Asset, Liability, Equity, Revenue, or Expense.");
        if (!NormalBalances.Contains(request.NormalBalance, StringComparer.Ordinal))
            return Failure("Normal balance must be Debit or Credit.");
        if (request.VenueId is Guid venueId &&
            !await _db.Venues.AnyAsync(venue => venue.Id == venueId, ct))
            return Failure("Venue not found in this tenant.");

        if (await _db.ChartOfAccounts.AnyAsync(account =>
                account.Code == code && account.VenueId == request.VenueId, ct))
            return Failure("An account with this code already exists in this scope.");

        if (request.ParentId is Guid parentId &&
            !await _db.ChartOfAccounts.AnyAsync(account =>
                account.Id == parentId &&
                (account.VenueId == request.VenueId || account.VenueId == null), ct))
            return Failure("Parent account not found in this tenant and venue scope.");

        var account = new ChartOfAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            Code = code,
            Name = name,
            AccountType = request.AccountType,
            NormalBalance = request.NormalBalance,
            ParentId = request.ParentId,
            IsActive = true
        };

        _db.ChartOfAccounts.Add(account);
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(account.Id);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Failure("An account with this code already exists in this scope.");
        }
    }

    public async Task<FinanceOperationResult> SetAccountActiveAsync(
        Guid accountId,
        bool isActive,
        CancellationToken ct)
    {
        var account = await _db.ChartOfAccounts.FirstOrDefaultAsync(item => item.Id == accountId, ct);
        if (account is null)
            return Failure("Account not found.");
        if (account.IsActive == isActive)
            return Success(account.Id, alreadyApplied: true);

        account.IsActive = isActive;
        await _db.SaveChangesAsync(ct);
        return Success(account.Id);
    }

    public async Task<FinanceOperationResult> CreatePeriodAsync(
        CreateAccountingPeriodRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (request.PeriodEnd < request.PeriodStart)
            return Failure("Period end must be on or after period start.");
        if (request.VenueId is not null)
            return Failure("Accounting periods are tenant-wide; property scope is applied to journals and reports.");

        var period = new AccountingPeriod
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = null,
            PeriodStart = request.PeriodStart,
            PeriodEnd = request.PeriodEnd,
            Status = "Open"
        };
        _db.AccountingPeriods.Add(period);

        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(period.Id);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation })
        {
            return Failure("This period overlaps another accounting period for the tenant.");
        }
    }

    public async Task<FinanceOperationResult> ClosePeriodAsync(
        Guid periodId,
        Guid actorId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var period = await _db.AccountingPeriods
            .FromSqlInterpolated($"SELECT * FROM accounting_periods WHERE id = {periodId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (period is null)
            return Failure("Accounting period not found.", notFound: true);
        if (period.Status is "Closed" or "Locked")
            return Success(period.Id, alreadyApplied: true);
        if (period.Status != "Open")
            return Failure("Only an open accounting period can be closed.");

        if (await _db.JournalEntries.AnyAsync(entry =>
                entry.TenantId == tenantId &&
                entry.JournalDate >= period.PeriodStart &&
                entry.JournalDate <= period.PeriodEnd &&
                entry.Status == "Draft", ct))
            return Failure("Draft journal entries must be posted or removed before closing this period.");

        period.Status = "Closed";
        period.ClosedAt = DateTimeOffset.UtcNow;
        period.ClosedByUserId = actorId;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(period.Id);
    }

    public async Task<FinanceOperationResult> LockPeriodAsync(Guid periodId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var period = await _db.AccountingPeriods
            .FromSqlInterpolated($"SELECT * FROM accounting_periods WHERE id = {periodId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (period is null)
            return Failure("Accounting period not found.", notFound: true);
        if (period.Status == "Locked")
            return Success(period.Id, alreadyApplied: true);
        if (period.Status != "Closed")
            return Failure("Only a closed accounting period can be locked.");

        period.Status = "Locked";
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(period.Id);
    }

    public async Task<FinanceOperationResult> ReopenPeriodAsync(
        Guid periodId,
        Guid actorId,
        string reason,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Failure("No tenant resolved for this request.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return Failure("A reopening reason of at most 500 characters is required.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var period = await _db.AccountingPeriods
            .FromSqlInterpolated($"SELECT * FROM accounting_periods WHERE id = {periodId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (period is null)
            return Failure("Accounting period not found.", notFound: true);
        if (period.Status == "Open")
            return Success(period.Id, alreadyApplied: true);
        if (period.Status is not ("Closed" or "Locked"))
            return Failure("Only a closed or locked accounting period can be reopened.");

        period.Status = "Open";
        period.ReopenedAt = DateTimeOffset.UtcNow;
        period.ReopenedByUserId = actorId;
        period.LastReopenReason = reason.Trim();
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(period.Id);
    }

    public Task<FinanceOperationResult> CreateJournalDraftAsync(
        CreateJournalDraftRequest request,
        CancellationToken ct) =>
        CreateJournalDraftAsync(request, "manual", ct);

    public Task<FinanceOperationResult> CreatePayrollJournalDraftAsync(
        CreateJournalDraftRequest request,
        CancellationToken ct) =>
        CreateJournalDraftAsync(request, "payroll_accrual", ct);

    public Task<FinanceOperationResult> CreatePayrollPaymentJournalDraftAsync(
        CreateJournalDraftRequest request,
        CancellationToken ct) =>
        CreateJournalDraftAsync(request, "payroll_payment", ct);

    public Task<FinanceOperationResult> CreateEganowJournalDraftAsync(
        CreateJournalDraftRequest request,
        string transactionType,
        CancellationToken ct)
    {
        if (transactionType is not ("collection" or "refund" or "payout" or "internal_transfer" or "order_payment"))
            return Task.FromResult(Failure("Unsupported Eganow journal transaction type."));
        return CreateJournalDraftAsync(request, $"eganow_{transactionType}", ct);
    }

    public Task<FinanceOperationResult> CreateOrderPaymentJournalDraftAsync(
        CreateJournalDraftRequest request,
        CancellationToken ct) =>
        CreateJournalDraftAsync(request, "order_payment", ct);

    private async Task<FinanceOperationResult> CreateJournalDraftAsync(
        CreateJournalDraftRequest request,
        string sourceType,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (request.IdempotencyKey == Guid.Empty)
            return Failure("A non-empty idempotency key is required.");
        if (request.Lines is null || request.Lines.Count < 2 || request.Lines.Count > 500)
            return Failure("A journal entry must contain between 2 and 500 lines.");
        if (request.Lines.Any(line =>
                line.AccountId == Guid.Empty ||
                line.Debit < 0 ||
                line.Credit < 0 ||
                line.Debit > MaximumJournalLineAmount ||
                line.Credit > MaximumJournalLineAmount ||
                (line.Debit > 0) == (line.Credit > 0) ||
                decimal.Round(line.Debit, 4) != line.Debit ||
                decimal.Round(line.Credit, 4) != line.Credit))
            return Failure("Each line must have exactly one positive debit or credit, fit the ledger amount range, and use no more than four decimal places.");

        var debitTotal = request.Lines.Sum(line => line.Debit);
        var creditTotal = request.Lines.Sum(line => line.Credit);
        if (debitTotal <= 0 || debitTotal != creditTotal)
            return Failure("Journal debits and credits must be equal and non-zero.");
        if (request.VenueId is Guid venueId &&
            !await _db.Venues.AnyAsync(venue => venue.Id == venueId, ct))
            return Failure("Venue not found in this tenant.");

        var requestHash = ComputeRequestHash(request, sourceType);
        var existing = await _db.JournalEntries.AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == requestHash
                ? Success(existing.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different journal request.");

        var accountIds = request.Lines.Select(line => line.AccountId).Distinct().ToList();
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => accountIds.Contains(account.Id) && account.IsActive)
            .ToListAsync(ct);
        if (accounts.Count != accountIds.Count)
            return Failure("Every journal line must reference an active account in this tenant.");
        if (accounts.Any(account => account.VenueId is not null && account.VenueId != request.VenueId))
            return Failure("A venue-specific account cannot be used for a different venue.");

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        var currencyCode = settings.BaseCurrencyCode;

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var openPeriod = await LockOpenPeriodAsync(request.JournalDate, ct);
        if (openPeriod is null)
            return Failure("No open accounting period covers this journal date.");

        var journal = new JournalEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            JournalDate = request.JournalDate,
            SourceType = sourceType,
            SourceId = request.SourceId,
            Description = request.Description?.Trim(),
            Status = "Draft",
            CreatedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = requestHash,
            CurrencyCode = currencyCode
        };

        var lines = request.Lines.Select(line => new JournalLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            JournalEntryId = journal.Id,
            AccountId = line.AccountId,
            Debit = line.Debit,
            Credit = line.Credit,
            Memo = line.Memo?.Trim(),
            TransactionCurrencyCode = currencyCode,
            TransactionAmount = line.Debit - line.Credit
        }).ToArray();

        _db.JournalEntries.Add(journal);
        _db.JournalLines.AddRange(lines);
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(journal.Id);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(ct);
            _db.Entry(journal).State = EntityState.Detached;
            foreach (var line in lines)
                _db.Entry(line).State = EntityState.Detached;

            var concurrentEntry = await _db.JournalEntries.AsNoTracking()
                .FirstOrDefaultAsync(entry => entry.IdempotencyKey == request.IdempotencyKey, ct);
            if (concurrentEntry is null)
                throw;
            return concurrentEntry.RequestHash == requestHash
                ? Success(concurrentEntry.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different journal request.");
        }
    }

    public async Task<FinanceOperationResult> PostJournalAsync(Guid journalId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Failure("No tenant resolved for this request.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var journal = await _db.JournalEntries
            .FromSqlInterpolated($"SELECT * FROM journal_entries WHERE id = {journalId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (journal is null)
            return Failure("Journal entry not found.", notFound: true);
        if (journal.Status == "Posted")
            return Success(journal.Id, alreadyApplied: true);
        if (journal.Status != "Draft")
            return Failure("Only a draft journal entry can be posted.");

        if (await LockOpenPeriodAsync(journal.JournalDate, ct) is null)
            return Failure("The journal date is not in an open accounting period.");

        var lines = await _db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == journal.Id)
            .ToListAsync(ct);
        if (lines.Count < 2 ||
            lines.Sum(line => line.Debit) <= 0 ||
            lines.Sum(line => line.Debit) != lines.Sum(line => line.Credit))
            return Failure("Journal debits and credits must be equal and non-zero before posting.");
        var accountIds = lines.Select(line => line.AccountId).Distinct().ToList();
        if (await _db.ChartOfAccounts.CountAsync(account =>
                accountIds.Contains(account.Id) &&
                account.IsActive &&
                (account.VenueId == null || account.VenueId == journal.VenueId), ct) != accountIds.Count)
            return Failure("Journal entries can only be posted with active accounts in the selected venue scope.");
        if (await IsInCompletedBankStatementAsync(accountIds, journal.JournalDate, ct))
            return Failure("A completed bank reconciliation prevents new ledger postings to that account and statement date.");

        journal.Status = "Posted";
        journal.PostedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(journal.Id);
    }

    public async Task<FinanceOperationResult> DeleteJournalDraftAsync(Guid journalId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var journal = await _db.JournalEntries
            .FromSqlInterpolated($"SELECT * FROM journal_entries WHERE id = {journalId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (journal is null)
            return Failure("Journal entry not found.", notFound: true);
        if (journal.Status != "Draft")
            return Failure("Only a draft journal entry can be deleted.");

        _db.JournalEntries.Remove(journal);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(journal.Id);
    }

    public async Task<FinanceOperationResult> ReverseJournalAsync(
        Guid journalId,
        Guid idempotencyKey,
        DateOnly reversalDate,
        string reason,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (idempotencyKey == Guid.Empty)
            return Failure("A non-empty idempotency key is required.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return Failure("A reversal reason of at most 500 characters is required.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var original = await _db.JournalEntries
            .FromSqlInterpolated($"SELECT * FROM journal_entries WHERE id = {journalId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (original is null)
            return Failure("Journal entry not found.", notFound: true);
        if (original.Status != "Posted")
            return Failure("Only a posted journal entry can be reversed.");

        var requestHash = HashText($"{original.Id:N}|{reversalDate:yyyy-MM-dd}|{reason.Trim()}");
        var keyedEntry = await _db.JournalEntries.AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.IdempotencyKey == idempotencyKey, ct);
        if (keyedEntry is not null)
            return keyedEntry.RequestHash == requestHash
                ? Success(keyedEntry.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different journal request.");

        var priorReversal = await _db.JournalEntries.AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.ReversalOfId == original.Id, ct);
        if (priorReversal is not null)
            return Success(priorReversal.Id, alreadyApplied: true);
        if (await LockOpenPeriodAsync(reversalDate, ct) is null)
            return Failure("The reversal date is not in an open accounting period.");

        var originalLines = await _db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == original.Id)
            .ToListAsync(ct);
        if (await IsInCompletedBankStatementAsync(
                originalLines.Select(line => line.AccountId),
                reversalDate,
                ct))
            return Failure("A completed bank reconciliation prevents reversals to that account and statement date.");

        var reversal = new JournalEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = original.VenueId,
            JournalDate = reversalDate,
            SourceType = "reversal",
            SourceId = original.Id,
            Description = reason.Trim(),
            Status = "Draft",
            CreatedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            CurrencyCode = original.CurrencyCode,
            ReversalOfId = original.Id
        };
        var reversalLines = originalLines.Select(line => new JournalLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            JournalEntryId = reversal.Id,
            AccountId = line.AccountId,
            Debit = line.Credit,
            Credit = line.Debit,
            Memo = $"Reversal: {line.Memo}".Trim(),
            TransactionCurrencyCode = line.TransactionCurrencyCode,
            TransactionAmount = line.TransactionAmount is null ? null : -line.TransactionAmount
        }).ToArray();

        _db.JournalEntries.Add(reversal);
        _db.JournalLines.AddRange(reversalLines);
        try
        {
            await _db.SaveChangesAsync(ct);
            reversal.Status = "Posted";
            reversal.PostedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(reversal.Id);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(ct);
            _db.Entry(reversal).State = EntityState.Detached;
            foreach (var line in reversalLines)
                _db.Entry(line).State = EntityState.Detached;

            var concurrentEntry = await _db.JournalEntries.AsNoTracking()
                .FirstOrDefaultAsync(entry => entry.IdempotencyKey == idempotencyKey, ct);
            if (concurrentEntry is null)
                throw;
            return concurrentEntry.RequestHash == requestHash
                ? Success(concurrentEntry.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different journal request.");
        }
    }

    public async Task<IReadOnlyList<TrialBalanceLine>> GetTrialBalanceAsync(
        DateOnly fromDate,
        DateOnly toDate,
        Guid? venueId,
        CancellationToken ct)
    {
        if (toDate < fromDate)
            throw new ArgumentException("The end date must be on or after the start date.", nameof(toDate));

        var query =
            from line in _db.JournalLines.AsNoTracking()
            join entry in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
            join account in _db.ChartOfAccounts.AsNoTracking() on line.AccountId equals account.Id
            where entry.Status == "Posted" &&
                  entry.JournalDate >= fromDate &&
                  entry.JournalDate <= toDate &&
                  (venueId == null || entry.VenueId == venueId)
            group line by new
            {
                account.Id,
                account.Code,
                account.Name,
                account.AccountType
            }
            into totals
            orderby totals.Key.Code
            select new TrialBalanceLine(
                totals.Key.Id,
                totals.Key.Code,
                totals.Key.Name,
                totals.Key.AccountType,
                totals.Sum(line => line.Debit),
                totals.Sum(line => line.Credit));

        return await query.ToListAsync(ct);
    }

    private async Task<AccountingPeriod?> LockOpenPeriodAsync(DateOnly date, CancellationToken ct)
    {
        return await _db.AccountingPeriods
            .FromSqlInterpolated($"""
                SELECT * FROM accounting_periods
                WHERE period_start <= {date} AND period_end >= {date}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(period => period.Status == "Open", ct);
    }

    private async Task<bool> IsInCompletedBankStatementAsync(
        IEnumerable<Guid> accountIds,
        DateOnly journalDate,
        CancellationToken ct)
    {
        var accountIdArray = accountIds.Distinct().ToArray();
        if (accountIdArray.Length == 0)
            return false;

        var bankAccounts = await _db.BankAccounts
            .FromSqlInterpolated($"SELECT * FROM bank_accounts WHERE gl_account_id = ANY({accountIdArray}) ORDER BY id FOR UPDATE")
            .ToListAsync(ct);
        var bankAccountIds = bankAccounts.Select(account => account.Id).ToList();
        return bankAccountIds.Count > 0 &&
               await _db.BankReconciliations.AsNoTracking().AnyAsync(reconciliation =>
                   bankAccountIds.Contains(reconciliation.BankAccountId) &&
                   reconciliation.Status == "Completed" &&
                   journalDate >= reconciliation.StatementFrom &&
                   journalDate <= reconciliation.StatementTo, ct);
    }

    private static string ComputeRequestHash(CreateJournalDraftRequest request, string sourceType)
    {
        var lines = request.Lines
            .OrderBy(line => line.AccountId)
            .ThenBy(line => line.Debit)
            .ThenBy(line => line.Credit)
            .Select(line => new
            {
                line.AccountId,
                Debit = line.Debit.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
                Credit = line.Credit.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
                Memo = line.Memo?.Trim()
            })
            .ToArray();
        var canonical = JsonSerializer.Serialize(new
        {
            request.JournalDate,
            request.VenueId,
            request.SourceId,
            sourceType,
            Description = request.Description?.Trim(),
            Lines = lines
        });
        return HashText(canonical);
    }

    private static string HashText(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static FinanceOperationResult Success(Guid id, bool alreadyApplied = false) =>
        new(true, null, id, alreadyApplied);

    private static FinanceOperationResult Failure(string error, bool notFound = false) =>
        new(false, error, NotFound: notFound);
}
