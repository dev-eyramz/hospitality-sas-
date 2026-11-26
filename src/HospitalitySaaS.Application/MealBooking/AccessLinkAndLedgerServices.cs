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

    public AccessLinkService(AppDbContext db, TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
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
        string AllowedMealTypes = "LUNCH"
    );

    /// <summary>
    /// Creates a new access link for a contract entity.
    /// </summary>
    public async Task<AccessLinkDto> CreateLinkAsync(Guid entityId, CreateLinkRequest request, CancellationToken ct)
    {
        var entity = await _db.ContractEntities.FirstOrDefaultAsync(e => e.Id == entityId, ct)
            ?? throw new InvalidOperationException("Contract entity not found.");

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
            AllowedMealTypes = request.AllowedMealTypes,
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

        // Increment usage
        link.CurrentUses++;
        link.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return (true, link.ContractEntityId, null);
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

    public CreditLedgerService(AppDbContext db, TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
    }

    // DTOs
    public record LedgerEntryDto(
        Guid Id, Guid ContractEntityId, string TransactionType,
        decimal Amount, string Currency, decimal RunningBalance,
        string? ReferenceType, Guid? ReferenceId,
        string? Description, string InitiatedBy, DateTimeOffset CreatedAt
    );

    public record DepositRequest(decimal Amount, string? Description);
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
            e.Description, e.InitiatedBy, e.CreatedAt
        )).ToList();
    }

    /// <summary>
    /// Deposits funds into a contract entity's credit balance (prepaid).
    /// </summary>
    public async Task<LedgerEntryDto> DepositAsync(Guid entityId, DepositRequest request, CancellationToken ct)
    {
        var entity = await _db.ContractEntities.FirstOrDefaultAsync(e => e.Id == entityId, ct)
            ?? throw new InvalidOperationException("Contract entity not found.");

        entity.CreditBalance += request.Amount;
        entity.UpdatedAt = DateTimeOffset.UtcNow;

        var entry = new CreditLedgerEntry
        {
            ContractEntityId = entityId,
            TenantId = entity.TenantId,
            TransactionType = "DEPOSIT",
            Amount = request.Amount,
            Currency = entity.Currency,
            RunningBalance = entity.CreditBalance,
            Description = request.Description ?? "Credit deposit",
            InitiatedBy = "ADMIN",
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.CreditLedger.Add(entry);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return new LedgerEntryDto(
            entry.Id, entry.ContractEntityId, entry.TransactionType,
            entry.Amount, entry.Currency, entry.RunningBalance,
            entry.ReferenceType, entry.ReferenceId,
            entry.Description, entry.InitiatedBy, entry.CreatedAt
        );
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
}
