using System.Security.Cryptography;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

/// <summary>
/// Generates and manages shareable access links for entity members
/// to place orders without needing an account.
/// </summary>
public class AccessLinkService
{
    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;
    private readonly MealTypeCatalogService _mealTypes;

    public AccessLinkService(
        AppDbContext db,
        TenantSessionCommandInterceptor sessionInterceptor,
        MealTypeCatalogService mealTypes)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
        _mealTypes = mealTypes;
    }

    // DTOs
    public record AccessLinkDto(
        Guid Id, Guid ContractEntityId, string Token, string? Name,
        DateTimeOffset ValidFrom, DateTimeOffset ValidTo,
        int? MaxUses, int CurrentUses,
        string? TargetShift, string AllowedMealTypes,
        bool IsActive, string FullUrl, DateTimeOffset CreatedAt
    );

    public record CreateLinkRequest(
        string? Name, DateTimeOffset ValidFrom, DateTimeOffset ValidTo,
        int? MaxUses = null, string? TargetShift = null,
        string? AllowedMealTypes = null
    );

    /// <summary>
    /// Creates a new access link for a contract entity.
    /// </summary>
    public async Task<AccessLinkDto> CreateLinkAsync(Guid entityId, CreateLinkRequest request, CancellationToken ct)
    {
        if (request.ValidTo <= request.ValidFrom)
            throw new InvalidOperationException("The ordering link must expire after it becomes active.");
        if (request.MaxUses is <= 0)
            throw new InvalidOperationException("Maximum link uses must be positive or left blank.");

        var entity = await _db.ContractEntities.FirstOrDefaultAsync(e => e.Id == entityId, ct)
            ?? throw new InvalidOperationException("Contract entity not found.");
        var activeMealTypes = await _mealTypes.GetActiveCodesAsync(entity.TenantId, ct);
        var requestedTypes = activeMealTypes;
        if (!string.IsNullOrWhiteSpace(request.AllowedMealTypes))
        {
            var parsedTypes = request.AllowedMealTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(MealTypeCatalogService.NormalizeCode)
                .ToList();
            if (parsedTypes.Any(code => code is null))
                throw new InvalidOperationException("Choose meal types using the codes from this tenant's catalog.");
            requestedTypes = parsedTypes.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        }
        if (requestedTypes.Count == 0 || requestedTypes.Any(code => !activeMealTypes.Contains(code, StringComparer.Ordinal)))
            throw new InvalidOperationException("Choose one or more active meal types from this tenant's catalog.");

        var token = GenerateSecureToken();
        var link = new EntityAccessLink
        {
            ContractEntityId = entityId,
            TenantId = entity.TenantId,
            Token = token,
            Name = request.Name,
            ValidFrom = request.ValidFrom,
            ValidTo = request.ValidTo,
            MaxUses = request.MaxUses,
            CurrentUses = 0,
            TargetShift = request.TargetShift,
            AllowedMealTypes = string.Join(',', requestedTypes),
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.EntityAccessLinks.Add(link);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return ToDto(link);
    }

    /// <summary>
    /// Lists all access links for a contract entity.
    /// </summary>
    public async Task<List<AccessLinkDto>> ListLinksAsync(Guid entityId, CancellationToken ct)
    {
        var links = await _db.EntityAccessLinks
            .AsNoTracking()
            .Where(l => l.ContractEntityId == entityId)
            .OrderByDescending(l => l.CreatedAt)
            .ToListAsync(ct);

        return links.Select(ToDto).ToList();
    }

    /// <summary>
    /// Validates and uses an access link (increments usage counter).
    /// Returns the entity ID if valid.
    /// </summary>
    public async Task<(bool IsValid, Guid? EntityId, string? Error)> ValidateLinkAsync(string token, CancellationToken ct)
    {
        var link = await _db.EntityAccessLinks
            .FirstOrDefaultAsync(l => l.Token == token, ct);

        if (link is null)
            return (false, null, "Invalid link.");

        if (!link.IsActive)
            return (false, null, "Link is no longer active.");

        var now = DateTimeOffset.UtcNow;
        if (now < link.ValidFrom)
            return (false, null, "Link is not yet active.");

        if (now > link.ValidTo)
            return (false, null, "Link has expired.");

        if (link.MaxUses.HasValue && link.CurrentUses >= link.MaxUses.Value)
            return (false, null, "Link has reached maximum usage.");

        return (true, link.ContractEntityId, null);
    }

    public async Task<List<string>> GetAllowedMealTypesAsync(string token, CancellationToken ct)
    {
        var link = await _db.EntityAccessLinks.AsNoTracking()
            .Where(candidate => candidate.Token == token)
            .Select(candidate => new { candidate.TenantId, candidate.AllowedMealTypes })
            .FirstOrDefaultAsync(ct);
        if (link is null || string.IsNullOrWhiteSpace(link.AllowedMealTypes))
            return [];

        var activeMealTypes = await _mealTypes.GetActiveCodesAsync(link.TenantId, ct);
        return link.AllowedMealTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(MealTypeCatalogService.NormalizeCode)
                .OfType<string>()
                .Where(code => activeMealTypes.Contains(code, StringComparer.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToList();
    }

    /// <summary>
    /// Deactivates an access link.
    /// </summary>
    public async Task<bool> DeactivateLinkAsync(Guid linkId, CancellationToken ct)
    {
        var link = await _db.EntityAccessLinks.FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null) return false;

        link.IsActive = false;
        link.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return true;
    }

    private static string GenerateSecureToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');
    }

    private static AccessLinkDto ToDto(EntityAccessLink l) => new(
        l.Id, l.ContractEntityId, l.Token, l.Name,
        l.ValidFrom, l.ValidTo, l.MaxUses, l.CurrentUses,
        l.TargetShift, l.AllowedMealTypes, l.IsActive,
        $"/meal-portal?token={l.Token}",
        l.CreatedAt
    );
}

/// <summary>
/// Manages the credit ledger for contract entities — deposits,
/// top-ups, consumption debits, invoice settlements, refunds.
/// </summary>
public class CreditLedgerService
{
    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;
    private readonly MealBookingFinanceService _financeService;

    public CreditLedgerService(
        AppDbContext db,
        TenantSessionCommandInterceptor sessionInterceptor,
        MealBookingFinanceService financeService)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
        _financeService = financeService;
    }

    // DTOs
    public record LedgerEntryDto(
        Guid Id, Guid ContractEntityId, string TransactionType,
        decimal Amount, string Currency, decimal RunningBalance,
        string? ReferenceType, Guid? ReferenceId,
        Guid? JournalEntryId, string? PaymentMethod,
        string? Description, string InitiatedBy, DateTimeOffset CreatedAt
    );

    public record DepositRequest(decimal Amount, string? Description, string PaymentMethod = "collection");
    public record TopUpRequest(decimal Amount, string? Description);

    /// <summary>
    /// Lists ledger entries for a contract entity.
    /// </summary>
    public async Task<List<LedgerEntryDto>> ListEntriesAsync(Guid entityId, int limit = 100, CancellationToken ct = default)
    {
        var entries = await _db.CreditLedger
            .AsNoTracking()
            .Where(e => e.ContractEntityId == entityId)
            .OrderByDescending(e => e.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);

        return entries.Select(e => new LedgerEntryDto(
            e.Id, e.ContractEntityId, e.TransactionType,
            e.Amount, e.Currency, e.RunningBalance,
            e.ReferenceType, e.ReferenceId,
            e.JournalEntryId, e.PaymentMethod,
            e.Description, e.InitiatedBy, e.CreatedAt
        )).ToList();
    }

    /// <summary>
    /// Deposits funds into a contract entity's credit balance (prepaid).
    /// </summary>
    public async Task<LedgerEntryDto> DepositAsync(Guid entityId, DepositRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0 || decimal.Round(request.Amount, 4) != request.Amount)
            throw new InvalidOperationException("Deposit amount must be positive and use no more than four decimal places.");
        if (!string.Equals(request.PaymentMethod, "collection", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Meal credit deposits must be recorded through the tenant's Collection account.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {_db.CurrentTenantId} AND id = {entityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Contract entity not found.");
        if (entity.BillingMode != BillingMode.Prepaid)
            throw new InvalidOperationException("Only prepaid contract entities can receive meal credit deposits.");

        var entry = new CreditLedgerEntry
        {
            Id = Guid.NewGuid(),
            ContractEntityId = entityId,
            TenantId = entity.TenantId,
            TransactionType = "DEPOSIT",
            Amount = request.Amount,
            Currency = entity.Currency,
            Description = request.Description ?? "Meal credit deposit",
            InitiatedBy = "ADMIN",
            PaymentMethod = "collection",
            CreatedAt = DateTimeOffset.UtcNow
        };
        var financeResult = await _financeService.PostDepositAsync(entity, entry.Id, request.Amount, ct);
        if (!financeResult.Success)
            throw new InvalidOperationException(financeResult.Error);

        entity.CreditBalance += request.Amount;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        entry.RunningBalance = entity.CreditBalance;
        entry.JournalEntryId = financeResult.Id;
        _db.CreditLedger.Add(entry);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        await transaction.CommitAsync(ct);

        return new LedgerEntryDto(
            entry.Id, entry.ContractEntityId, entry.TransactionType,
            entry.Amount, entry.Currency, entry.RunningBalance,
            entry.ReferenceType, entry.ReferenceId,
            entry.JournalEntryId, entry.PaymentMethod,
            entry.Description, entry.InitiatedBy, entry.CreatedAt
        );
    }

    public async Task<LedgerEntryDto> DepositVerifiedTopUpAsync(
        Guid entityId, Guid topUpPaymentId, decimal amount, string currency, CancellationToken ct)
    {
        if (amount <= 0 || decimal.Round(amount, 4) != amount)
            throw new InvalidOperationException("Top-up amount must be positive and use no more than four decimal places.");

        var tenantId = _db.CurrentTenantId;
        if (tenantId == Guid.Empty)
            throw new InvalidOperationException("Tenant context is required to credit a top-up.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {tenantId} AND id = {entityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Contract entity not found.");
        if (entity.BillingMode != BillingMode.Prepaid)
            throw new InvalidOperationException("Only prepaid contract entities can receive credit top-ups.");
        if (!string.Equals(entity.Currency, currency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Top-up currency does not match the contract entity.");

        var existing = await _db.CreditLedger.AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.TenantId == tenantId
                && entry.ContractEntityId == entityId
                && entry.ReferenceType == "CREDIT_TOP_UP_PAYMENT"
                && entry.ReferenceId == topUpPaymentId, ct);
        if (existing is not null)
        {
            await transaction.CommitAsync(ct);
            return ToDto(existing);
        }

        var entryId = Guid.NewGuid();
        var financeResult = await _financeService.PostDepositAsync(entity, entryId, amount, ct);
        if (!financeResult.Success)
            throw new InvalidOperationException(financeResult.Error);

        entity.CreditBalance += amount;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        var entry = new CreditLedgerEntry
        {
            Id = entryId,
            ContractEntityId = entityId,
            TenantId = tenantId,
            TransactionType = "DEPOSIT",
            Amount = amount,
            Currency = entity.Currency,
            RunningBalance = entity.CreditBalance,
            ReferenceType = "CREDIT_TOP_UP_PAYMENT",
            ReferenceId = topUpPaymentId,
            JournalEntryId = financeResult.Id,
            Description = "Verified online credit top-up",
            InitiatedBy = "ENTITY_ADMIN",
            PaymentMethod = "collection",
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.CreditLedger.Add(entry);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        await transaction.CommitAsync(ct);

        return ToDto(entry);
    }

    /// <summary>
    /// Gets the current credit balance for a contract entity.
    /// </summary>
    public async Task<decimal> GetBalanceAsync(Guid entityId, CancellationToken ct)
    {
        var entity = await _db.ContractEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == entityId, ct);

        return entity?.CreditBalance ?? 0;
    }

    private static LedgerEntryDto ToDto(CreditLedgerEntry entry) => new(
        entry.Id, entry.ContractEntityId, entry.TransactionType,
        entry.Amount, entry.Currency, entry.RunningBalance,
        entry.ReferenceType, entry.ReferenceId,
        entry.JournalEntryId, entry.PaymentMethod,
        entry.Description, entry.InitiatedBy, entry.CreatedAt);
}
