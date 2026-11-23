using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Hotel;

public sealed record CreateHotelCorporateAccountRequest(
    string Code,
    string Name,
    string? BillingEmail,
    Guid? CustomerId = null);
public sealed record UpdateHotelGuestProfileRequest(string PreferencesJson, Guid? CorporateAccountId);

public sealed class HotelGuestProfileService
{
    private const int MaximumPreferencesLength = 16_384;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public HotelGuestProfileService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<HotelPmsOperationResult> CreateCorporateAccountAsync(
        CreateHotelCorporateAccountRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Invalid("No tenant resolved for this request.");
        var code = request.Code?.Trim().ToUpperInvariant() ?? string.Empty;
        var name = request.Name?.Trim() ?? string.Empty;
        var email = request.BillingEmail?.Trim();
        if (code.Length is < 1 or > 40 || name.Length is < 1 or > 160 ||
            email?.Length > 254 || email?.Length == 0)
            return Invalid("Corporate account code, name, or billing email is invalid.");
        if (request.CustomerId is Guid customerId &&
            !await _db.Customers.AnyAsync(customer => customer.Id == customerId, ct))
            return Invalid("Select a Finance customer in this tenant for the corporate account.");

        var account = new HotelCorporateAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = code,
            Name = name,
            BillingEmail = email,
            CustomerId = request.CustomerId,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.HotelCorporateAccounts.Add(account);
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(account.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            _db.Entry(account).State = EntityState.Detached;
            return Conflict("A corporate account with this code already exists.");
        }
    }

    public async Task<HotelPmsOperationResult> SetCorporateFinanceCustomerAsync(
        Guid corporateAccountId,
        Guid? customerId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Invalid("No tenant resolved for this request.");
        if (customerId is Guid selectedCustomerId &&
            !await _db.Customers.AnyAsync(customer => customer.Id == selectedCustomerId, ct))
            return Invalid("Select a Finance customer in this tenant.");
        var account = await _db.HotelCorporateAccounts.FirstOrDefaultAsync(
            item => item.Id == corporateAccountId && item.IsActive, ct);
        if (account is null)
            return NotFound("Active corporate account not found.");
        account.CustomerId = customerId;
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(account.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            _db.Entry(account).State = EntityState.Unchanged;
            return Conflict("That Finance customer is already assigned to another corporate account.");
        }
    }

    public async Task<HotelPmsOperationResult> UpdateGuestProfileAsync(
        Guid guestId,
        UpdateHotelGuestProfileRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Invalid("No tenant resolved for this request.");
        if (!TryNormalizePreferences(request.PreferencesJson, out var preferences))
            return Invalid("Guest preferences must be a JSON object no larger than 16 KB.");

        var guest = await _db.HotelGuests
            .FromSqlInterpolated($"SELECT * FROM hotel_guests WHERE id = {guestId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (guest is null || guest.MergedIntoGuestId is not null)
            return NotFound("Active guest profile not found.");
        if (request.CorporateAccountId is Guid corporateAccountId &&
            !await _db.HotelCorporateAccounts.AnyAsync(account =>
                account.Id == corporateAccountId && account.IsActive, ct))
            return NotFound("Active corporate account not found in this tenant.");

        guest.PreferencesJson = preferences;
        guest.CorporateAccountId = request.CorporateAccountId;
        guest.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Success(guest.Id);
    }

    public async Task<HotelPmsOperationResult> MergeGuestsAsync(
        Guid sourceGuestId,
        Guid targetGuestId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Invalid("No tenant resolved for this request.");
        if (sourceGuestId == Guid.Empty || targetGuestId == Guid.Empty || sourceGuestId == targetGuestId)
            return Invalid("Choose two different guest profiles to merge.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var lockedGuests = new Dictionary<Guid, HotelGuest>();
        foreach (var guestId in new[] { sourceGuestId, targetGuestId }.Order())
        {
            var guest = await _db.HotelGuests
                .FromSqlInterpolated($"SELECT * FROM hotel_guests WHERE id = {guestId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (guest is not null)
                lockedGuests.Add(guestId, guest);
        }
        if (!lockedGuests.TryGetValue(sourceGuestId, out var source) ||
            !lockedGuests.TryGetValue(targetGuestId, out var target))
            return NotFound("One or both guest profiles were not found in this tenant.");
        if (source.MergedIntoGuestId is not null || target.MergedIntoGuestId is not null)
            return Conflict("Merged guest profiles cannot be merged again.");
        if (await _db.HotelGuests.AnyAsync(
                guest => guest.MergedIntoGuestId == source.Id || guest.MergedIntoGuestId == target.Id, ct))
            return Conflict("Profiles that already own merged duplicates cannot be merged again.");
        if (source.CorporateAccountId is Guid sourceCorporateId &&
            target.CorporateAccountId is Guid targetCorporateId &&
            sourceCorporateId != targetCorporateId)
            return Conflict("Resolve the conflicting corporate accounts before merging these guests.");
        if (!TryMergePreferences(target.PreferencesJson, source.PreferencesJson, out var preferences))
            return Conflict("Resolve conflicting guest preferences before merging these profiles.");

        target.FirstName = PreferExistingRequired(target.FirstName, source.FirstName);
        target.LastName = PreferExistingRequired(target.LastName, source.LastName);
        target.Email = PreferExisting(target.Email, source.Email);
        target.Phone = PreferExisting(target.Phone, source.Phone);
        target.IdentityDocumentType = PreferExisting(target.IdentityDocumentType, source.IdentityDocumentType);
        target.IdentityDocumentLast4 = PreferExisting(target.IdentityDocumentLast4, source.IdentityDocumentLast4);
        target.Nationality = PreferExisting(target.Nationality, source.Nationality);
        target.CorporateAccountId ??= source.CorporateAccountId;
        target.PreferencesJson = preferences;
        target.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.HotelReservations
            .Where(reservation => reservation.GuestId == source.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(reservation => reservation.GuestId, target.Id), ct);
        source.MergedIntoGuestId = target.Id;
        source.MergedAt = DateTimeOffset.UtcNow;
        source.UpdatedAt = source.MergedAt.Value;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(target.Id);
    }

    private static bool TryNormalizePreferences(string? json, out string normalized)
    {
        normalized = "{}";
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumPreferencesLength)
            return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            normalized = document.RootElement.GetRawText();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryMergePreferences(string targetJson, string sourceJson, out string mergedJson)
    {
        mergedJson = targetJson;
        using var targetDocument = JsonDocument.Parse(targetJson);
        using var sourceDocument = JsonDocument.Parse(sourceJson);
        var values = targetDocument.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
        foreach (var property in sourceDocument.RootElement.EnumerateObject())
        {
            if (values.TryGetValue(property.Name, out var existing))
            {
                if (existing.GetRawText() != property.Value.GetRawText())
                    return false;
                continue;
            }
            values.Add(property.Name, property.Value.Clone());
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in values)
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        mergedJson = Encoding.UTF8.GetString(stream.ToArray());
        return mergedJson.Length <= MaximumPreferencesLength;
    }

    private static string PreferExistingRequired(string current, string incoming) =>
        string.IsNullOrWhiteSpace(current) ? incoming : current;

    private static string? PreferExisting(string? current, string? incoming) =>
        string.IsNullOrWhiteSpace(current) ? incoming : current;

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static HotelPmsOperationResult Success(Guid id) =>
        new(true, null, id);

    private static HotelPmsOperationResult Invalid(string message) =>
        new(false, message, Invalid: true);

    private static HotelPmsOperationResult NotFound(string message) =>
        new(false, message, NotFound: true);

    private static HotelPmsOperationResult Conflict(string message) =>
        new(false, message);
}
