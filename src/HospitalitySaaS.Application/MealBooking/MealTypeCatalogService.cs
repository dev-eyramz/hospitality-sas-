using System.Text.RegularExpressions;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

public sealed class MealTypeCatalogService
{
    private static readonly (string Code, string Name)[] InitialTypes =
    [
        ("BREAKFAST", "Breakfast"),
        ("LUNCH", "Lunch"),
        ("DINNER", "Dinner"),
        ("SNACK", "Snack")
    ];

    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public MealTypeCatalogService(AppDbContext db, TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
    }

    public record MealTypeDto(Guid Id, string Code, string DisplayName, int SortOrder, bool IsActive);
    public record CreateMealTypeRequest(string DisplayName, int SortOrder = 0);
    public record UpdateMealTypeRequest(string DisplayName, int SortOrder, bool IsActive);

    public async Task<List<MealTypeDto>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        if (!await _db.MealTypeOptions.AnyAsync(option => option.TenantId == tenantId, ct))
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({tenantId.ToString()}, 0))", ct);
            if (!await _db.MealTypeOptions.AnyAsync(option => option.TenantId == tenantId, ct))
            {
                var now = DateTimeOffset.UtcNow;
                _db.MealTypeOptions.AddRange(InitialTypes.Select((type, index) => new MealTypeOption
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    Code = type.Code,
                    DisplayName = type.Name,
                    SortOrder = (index + 1) * 10,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                }));
                await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
            }
            await transaction.CommitAsync(ct);
        }

        return await _db.MealTypeOptions.AsNoTracking()
            .Where(option => option.TenantId == tenantId)
            .OrderBy(option => option.SortOrder)
            .ThenBy(option => option.DisplayName)
            .Select(option => new MealTypeDto(option.Id, option.Code, option.DisplayName, option.SortOrder, option.IsActive))
            .ToListAsync(ct);
    }

    public async Task<MealTypeDto> CreateAsync(Guid tenantId, CreateMealTypeRequest request, CancellationToken ct)
    {
        var displayName = NormalizeDisplayName(request.DisplayName);
        var code = GenerateCode(displayName);
        if (await _db.MealTypeOptions.AnyAsync(option => option.TenantId == tenantId && option.Code == code, ct))
            throw new InvalidOperationException($"A meal type with code {code} already exists.");

        var now = DateTimeOffset.UtcNow;
        var option = new MealTypeOption
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = code,
            DisplayName = displayName,
            SortOrder = request.SortOrder,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.MealTypeOptions.Add(option);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return ToDto(option);
    }

    public async Task<MealTypeDto?> UpdateAsync(Guid tenantId, Guid id, UpdateMealTypeRequest request, CancellationToken ct)
    {
        var option = await _db.MealTypeOptions
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId && candidate.Id == id, ct);
        if (option is null)
            return null;

        var displayName = NormalizeDisplayName(request.DisplayName);
        if (option.IsActive && !request.IsActive
            && !await _db.MealTypeOptions.AnyAsync(candidate =>
                candidate.TenantId == tenantId && candidate.Id != id && candidate.IsActive, ct))
            throw new InvalidOperationException("At least one meal type must remain active.");

        option.DisplayName = displayName;
        option.SortOrder = request.SortOrder;
        option.IsActive = request.IsActive;
        option.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return ToDto(option);
    }

    public Task<bool> IsActiveAsync(Guid tenantId, string? code, CancellationToken ct)
    {
        var normalizedCode = NormalizeCode(code);
        return normalizedCode is null
            ? Task.FromResult(false)
            : _db.MealTypeOptions.AnyAsync(option =>
                option.TenantId == tenantId && option.Code == normalizedCode && option.IsActive, ct);
    }

    public Task<List<string>> GetActiveCodesAsync(Guid tenantId, CancellationToken ct) =>
        GetActiveCodesFromCatalogAsync(tenantId, ct);

    private async Task<List<string>> GetActiveCodesFromCatalogAsync(Guid tenantId, CancellationToken ct)
    {
        await ListAsync(tenantId, ct);
        return await _db.MealTypeOptions.AsNoTracking()
            .Where(option => option.TenantId == tenantId && option.IsActive)
            .Select(option => option.Code)
            .ToListAsync(ct);
    }

    public static string? NormalizeCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();

    private static string NormalizeDisplayName(string? value)
    {
        var displayName = value?.Trim();
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 80)
            throw new InvalidOperationException("Meal type name must contain 1 to 80 characters.");
        _ = GenerateCode(displayName);
        return displayName;
    }

    public static string GenerateCode(string displayName)
    {
        var code = Regex.Replace(displayName.ToUpperInvariant(), "[^A-Z0-9]+", "_").Trim('_');
        if (code.Length == 0)
            throw new InvalidOperationException("Meal type name must contain at least one letter or number.");
        if (code.Length > 40)
            throw new InvalidOperationException("Meal type name generates a code longer than 40 characters.");
        return code;
    }

    private static MealTypeDto ToDto(MealTypeOption option) =>
        new(option.Id, option.Code, option.DisplayName, option.SortOrder, option.IsActive);
}
