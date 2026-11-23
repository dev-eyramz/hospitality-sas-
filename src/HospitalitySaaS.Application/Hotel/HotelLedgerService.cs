using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace HospitalitySaaS.Application.Hotel;

public sealed class HotelLedgerService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public HotelLedgerService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<FinanceOperationResult> PostJournalAsync(
        Guid venueId,
        DateOnly journalDate,
        Guid idempotencyKey,
        string sourceType,
        Guid sourceId,
        string description,
        IReadOnlyList<JournalLineRequest> lines,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (idempotencyKey == Guid.Empty || lines.Count < 2 ||
            lines.Any(line => line.AccountId == Guid.Empty || line.Debit < 0 || line.Credit < 0 ||
                              (line.Debit > 0) == (line.Credit > 0) ||
                              decimal.Round(line.Debit, 4) != line.Debit ||
                              decimal.Round(line.Credit, 4) != line.Credit) ||
            lines.Sum(line => line.Debit) <= 0 ||
            lines.Sum(line => line.Debit) != lines.Sum(line => line.Credit))
            return Failure("A valid idempotency key and a balanced journal with at least two valid lines are required.");

        var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            venueId,
            journalDate,
            sourceType,
            sourceId,
            description,
            lines
        }))));
        var existing = await _db.JournalEntries.AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.IdempotencyKey == idempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == requestHash && existing.Status == "Posted"
                ? new FinanceOperationResult(true, null, existing.Id, AlreadyApplied: true)
                : Failure("This journal idempotency key was already used for a different or unposted entry.");

        var accountIds = lines.Select(line => line.AccountId).Distinct().ToArray();
        var accountIdList = accountIds.ToList();
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => accountIdList.Contains(account.Id) && account.IsActive)
            .ToListAsync(ct);
        if (accounts.Count != accountIds.Length ||
            accounts.Any(account => account.VenueId is not null && account.VenueId != venueId))
            return Failure("Every journal line must use an active account in the selected venue scope.");
        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");

        var ownedTransaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;
        try
        {
            var openPeriod = await _db.AccountingPeriods
                .FromSqlInterpolated($"""
                    SELECT * FROM accounting_periods
                    WHERE tenant_id = {tenantId}
                      AND status = 'Open'
                      AND period_start <= {journalDate}
                      AND period_end >= {journalDate}
                    FOR UPDATE
                    """)
                .FirstOrDefaultAsync(ct);
            if (openPeriod is null)
                return Failure("No open accounting period covers this hotel journal date.");

            var entry = new JournalEntry
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                VenueId = venueId,
                JournalDate = journalDate,
                SourceType = sourceType,
                SourceId = sourceId,
                Description = description,
                Status = "Draft",
                CreatedAt = DateTimeOffset.UtcNow,
                IdempotencyKey = idempotencyKey,
                RequestHash = requestHash,
                CurrencyCode = settings.BaseCurrencyCode
            };
            _db.JournalEntries.Add(entry);
            await _db.SaveChangesAsync(ct);
            _db.JournalLines.AddRange(lines.Select(line => new JournalLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                JournalEntryId = entry.Id,
                AccountId = line.AccountId,
                Debit = line.Debit,
                Credit = line.Credit,
                Memo = line.Memo,
                TransactionCurrencyCode = settings.BaseCurrencyCode,
                TransactionAmount = line.Debit - line.Credit
            }));
            await _db.SaveChangesAsync(ct);
            entry.Status = "Posted";
            entry.PostedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (ownedTransaction is not null)
                await ownedTransaction.CommitAsync(ct);
            return new FinanceOperationResult(true, null, entry.Id);
        }
        finally
        {
            if (ownedTransaction is not null)
                await ownedTransaction.DisposeAsync();
        }
    }

    private static FinanceOperationResult Failure(string error) => new(false, error);
}
