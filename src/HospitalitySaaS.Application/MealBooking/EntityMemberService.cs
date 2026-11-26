using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

/// <summary>
/// Manages entity members (staff for corporate, family members for family)
/// and their dietary preferences.
/// </summary>
public class EntityMemberService
{
    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public EntityMemberService(AppDbContext db, TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
    }

    // DTOs
    public record MemberDto(
        Guid Id, Guid ContractEntityId, string? ExternalId,
        string FirstName, string LastName, string? Email, string? Phone,
        string? Department, string? ShiftPattern,
        string? Relationship, string? AgeCategory,
        bool IsActive, decimal? PersonalAllowanceAmount, string? PersonalAllowancePeriod,
        string? OrderingToken, DateTimeOffset? TokenExpiresAt,
        PreferencesDto? Preferences, DateTimeOffset CreatedAt
    );

    public record PreferencesDto(
        bool IsVegetarian, bool IsVegan, bool IsHalal,
        string SaltLevel, string PepperLevel,
        bool NoOnions, bool NoGarlic, bool NoDairy, bool NoGluten, bool NoNuts,
        bool ExtraPortion, string? Allergies, string? Notes
    );

    public record CreateMemberRequest(
        string FirstName, string LastName, string? ExternalId,
        string? Email, string? Phone, string? Department, string? ShiftPattern,
        string? Relationship, string? AgeCategory,
        decimal? PersonalAllowanceAmount, string? PersonalAllowancePeriod
    );

    public record UpdateMemberRequest(
        string? FirstName, string? LastName, string? Email, string? Phone,
        string? Department, string? ShiftPattern,
        string? Relationship, string? AgeCategory,
        bool? IsActive, decimal? PersonalAllowanceAmount, string? PersonalAllowancePeriod
    );

    public record UpdatePreferencesRequest(
        bool? IsVegetarian, bool? IsVegan, bool? IsHalal,
        string? SaltLevel, string? PepperLevel,
        bool? NoOnions, bool? NoGarlic, bool? NoDairy, bool? NoGluten, bool? NoNuts,
        bool? ExtraPortion, string? Allergies, string? Notes
    );

    public record BulkImportMemberRequest(
        string FirstName, string LastName, string? ExternalId,
        string? Email, string? Phone, string? Department, string? ShiftPattern
    );

    /// <summary>
    /// Lists all members for a contract entity.
    /// </summary>
    public async Task<List<MemberDto>> ListAsync(Guid entityId, CancellationToken ct)
    {
        var members = await _db.EntityMembers
            .AsNoTracking()
            .Include(m => m.Preferences)
            .Where(m => m.ContractEntityId == entityId)
            .OrderBy(m => m.LastName).ThenBy(m => m.FirstName)
            .ToListAsync(ct);

        return members.Select(ToDto).ToList();
    }

    /// <summary>
    /// Gets a specific member by ID.
    /// </summary>
    public async Task<MemberDto?> GetAsync(Guid id, CancellationToken ct)
    {
        var member = await _db.EntityMembers
            .AsNoTracking()
            .Include(m => m.Preferences)
            .FirstOrDefaultAsync(m => m.Id == id, ct);

        return member is null ? null : ToDto(member);
    }

    /// <summary>
    /// Creates a new member for a contract entity.
    /// </summary>
    public async Task<MemberDto> CreateAsync(Guid entityId, CreateMemberRequest request, CancellationToken ct)
    {
        var entity = await _db.ContractEntities.FirstOrDefaultAsync(e => e.Id == entityId, ct);
        if (entity is null) throw new InvalidOperationException("Contract entity not found.");

        var member = new EntityMember
        {
            ContractEntityId = entityId,
            TenantId = entity.TenantId,
            FirstName = request.FirstName,
            LastName = request.LastName,
            ExternalId = request.ExternalId,
            Email = request.Email,
            Phone = request.Phone,
            Department = request.Department,
            ShiftPattern = request.ShiftPattern,
            Relationship = request.Relationship,
            AgeCategory = request.AgeCategory,
            PersonalAllowanceAmount = request.PersonalAllowanceAmount,
            PersonalAllowancePeriod = request.PersonalAllowancePeriod is not null
                ? Enum.Parse<AllowancePeriod>(request.PersonalAllowancePeriod, ignoreCase: true)
                : null,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.EntityMembers.Add(member);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return ToDto(member);
    }

    /// <summary>
    /// Updates an existing member.
    /// </summary>
    public async Task<MemberDto?> UpdateAsync(Guid id, UpdateMemberRequest request, CancellationToken ct)
    {
        var member = await _db.EntityMembers.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (member is null) return null;

        if (request.FirstName is not null) member.FirstName = request.FirstName;
        if (request.LastName is not null) member.LastName = request.LastName;
        if (request.Email is not null) member.Email = request.Email;
        if (request.Phone is not null) member.Phone = request.Phone;
        if (request.Department is not null) member.Department = request.Department;
        if (request.ShiftPattern is not null) member.ShiftPattern = request.ShiftPattern;
        if (request.Relationship is not null) member.Relationship = request.Relationship;
        if (request.AgeCategory is not null) member.AgeCategory = request.AgeCategory;
        if (request.IsActive.HasValue) member.IsActive = request.IsActive.Value;
        if (request.PersonalAllowanceAmount.HasValue) member.PersonalAllowanceAmount = request.PersonalAllowanceAmount.Value;
        if (request.PersonalAllowancePeriod is not null)
            member.PersonalAllowancePeriod = Enum.Parse<AllowancePeriod>(request.PersonalAllowancePeriod, ignoreCase: true);

        member.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return ToDto(member);
    }

    /// <summary>
    /// Deletes a member.
    /// </summary>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var member = await _db.EntityMembers.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (member is null) return false;

        _db.EntityMembers.Remove(member);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return true;
    }

    /// <summary>
    /// Updates member dietary preferences.
    /// </summary>
    public async Task<PreferencesDto?> UpdatePreferencesAsync(Guid memberId, UpdatePreferencesRequest request, CancellationToken ct)
    {
        var prefs = await _db.MemberPreferences.FirstOrDefaultAsync(p => p.MemberId == memberId, ct);

        if (prefs is null)
        {
            prefs = new MemberPreferences
            {
                MemberId = memberId,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _db.MemberPreferences.Add(prefs);
        }

        if (request.IsVegetarian.HasValue) prefs.IsVegetarian = request.IsVegetarian.Value;
        if (request.IsVegan.HasValue) prefs.IsVegan = request.IsVegan.Value;
        if (request.IsHalal.HasValue) prefs.IsHalal = request.IsHalal.Value;
        if (request.SaltLevel is not null) prefs.SaltLevel = request.SaltLevel;
        if (request.PepperLevel is not null) prefs.PepperLevel = request.PepperLevel;
        if (request.NoOnions.HasValue) prefs.NoOnions = request.NoOnions.Value;
        if (request.NoGarlic.HasValue) prefs.NoGarlic = request.NoGarlic.Value;
        if (request.NoDairy.HasValue) prefs.NoDairy = request.NoDairy.Value;
        if (request.NoGluten.HasValue) prefs.NoGluten = request.NoGluten.Value;
        if (request.NoNuts.HasValue) prefs.NoNuts = request.NoNuts.Value;
        if (request.ExtraPortion.HasValue) prefs.ExtraPortion = request.ExtraPortion.Value;
        if (request.Allergies is not null) prefs.Allergies = request.Allergies;
        if (request.Notes is not null) prefs.Notes = request.Notes;

        prefs.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return ToPrefsDto(prefs);
    }

    /// <summary>
    /// Bulk imports members (e.g., from CSV upload).
    /// </summary>
    public async Task<List<MemberDto>> BulkImportAsync(Guid entityId, List<BulkImportMemberRequest> members, CancellationToken ct)
    {
        var entity = await _db.ContractEntities.FirstOrDefaultAsync(e => e.Id == entityId, ct);
        if (entity is null) throw new InvalidOperationException("Contract entity not found.");

        var newMembers = members.Select(m => new EntityMember
        {
            ContractEntityId = entityId,
            TenantId = entity.TenantId,
            FirstName = m.FirstName,
            LastName = m.LastName,
            ExternalId = m.ExternalId,
            Email = m.Email,
            Phone = m.Phone,
            Department = m.Department,
            ShiftPattern = m.ShiftPattern,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        }).ToList();

        _db.EntityMembers.AddRange(newMembers);
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);

        return newMembers.Select(ToDto).ToList();
    }

    private static MemberDto ToDto(EntityMember m) => new(
        m.Id, m.ContractEntityId, m.ExternalId,
        m.FirstName, m.LastName, m.Email, m.Phone,
        m.Department, m.ShiftPattern,
        m.Relationship, m.AgeCategory,
        m.IsActive, m.PersonalAllowanceAmount, m.PersonalAllowancePeriod?.ToString(),
        m.OrderingToken, m.TokenExpiresAt,
        m.Preferences is not null ? ToPrefsDto(m.Preferences) : null,
        m.CreatedAt
    );

    private static PreferencesDto ToPrefsDto(MemberPreferences p) => new(
        p.IsVegetarian, p.IsVegan, p.IsHalal,
        p.SaltLevel, p.PepperLevel,
        p.NoOnions, p.NoGarlic, p.NoDairy, p.NoGluten, p.NoNuts,
        p.ExtraPortion, p.Allergies, p.Notes
    );
}
