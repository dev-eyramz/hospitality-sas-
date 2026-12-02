using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Application.MealBooking;

public sealed record PortalOtpRequestResult(
    bool Success, string? Error, Guid? ChallengeId, string? Channel, string? Destination);

public sealed record PortalOtpVerificationResult(
    bool Success, string? Error, string? AuthenticationToken, Guid? MemberId);

public sealed record PortalAuthenticationContext(
    Guid MemberId, Guid ContractEntityId, Guid AccessLinkId);

public sealed record PortalOrderSubmissionResult(
    bool Success, string? Error, IReadOnlyList<MealOrderService.MealOrderDto>? Orders);

public sealed class MealPortalOtpService
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AuthenticationLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(15);
    private const int MaxRequestsPerWindow = 3;
    private const int MaxVerificationAttempts = 5;

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly AccessLinkService _linkService;
    private readonly MealOrderService _orderService;
    private readonly IEmailSenderFactory _emailSenderFactory;
    private readonly ISmsSenderFactory _smsSenderFactory;
    private readonly ILogger<MealPortalOtpService> _logger;

    public MealPortalOtpService(
        AppDbContext db,
        ITenantContext tenantContext,
        AccessLinkService linkService,
        MealOrderService orderService,
        IEmailSenderFactory emailSenderFactory,
        ISmsSenderFactory smsSenderFactory,
        ILogger<MealPortalOtpService> logger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _linkService = linkService;
        _orderService = orderService;
        _emailSenderFactory = emailSenderFactory;
        _smsSenderFactory = smsSenderFactory;
        _logger = logger;
    }

    public async Task<PortalOtpRequestResult> RequestCodeAsync(
        string linkToken, Guid memberId, string channel, CancellationToken ct)
    {
        channel = channel.Trim().ToLowerInvariant();
        if (channel is not ("email" or "sms"))
            return new(false, "Choose email or SMS verification.", null, null, null);

        var (valid, entityId, linkError) = await _linkService.ValidateLinkAsync(linkToken, ct);
        if (!valid || entityId is null)
            return new(false, linkError ?? "Invalid or expired link.", null, null, null);

        var tenantId = _tenantContext.TenantId;
        if (tenantId is null)
            return new(false, "Tenant context is required.", null, null, null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var member = await _db.EntityMembers
            .FromSqlInterpolated($"""
                SELECT * FROM entity_members
                WHERE tenant_id = {tenantId} AND contract_entity_id = {entityId} AND id = {memberId}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(ct);
        if (member is null || !member.IsActive)
            return new(false, "Member is not active or was not found.", null, null, null);

        var link = await _db.EntityAccessLinks.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Token == linkToken
                && candidate.ContractEntityId == entityId.Value
                && candidate.TenantId == tenantId, ct);
        if (link is null)
            return new(false, "Invalid or expired link.", null, null, null);

        var wasAlreadyUsed = await _db.MealPortalOtpChallenges.AnyAsync(challenge =>
            challenge.AccessLinkId == link.Id
            && challenge.MemberId == member.Id
            && challenge.SubmissionUsedAt != null, ct);
        if (wasAlreadyUsed)
            return new(false, "This member has already submitted an order through this link.", null, null, null);

        var now = DateTimeOffset.UtcNow;
        var recentRequests = await _db.MealPortalOtpChallenges.CountAsync(challenge =>
            challenge.TenantId == tenantId
            && challenge.MemberId == memberId
            && challenge.CreatedAt >= now - RequestWindow, ct);
        if (recentRequests >= MaxRequestsPerWindow)
            return new(false, "Too many verification codes were requested. Try again later.", null, null, null);

        var destination = channel == "email" ? member.Email : member.Phone;
        if (string.IsNullOrWhiteSpace(destination))
            return new(false, $"This member has no registered {channel} address.", null, null, null);

        var staleChallenges = await _db.MealPortalOtpChallenges
            .Where(challenge => challenge.AccessLinkId == link.Id
                && challenge.MemberId == memberId
                && challenge.SubmissionUsedAt == null)
            .ToListAsync(ct);
        foreach (var stale in staleChallenges)
        {
            stale.CodeExpiresAt = now;
            stale.PortalTokenExpiresAt = now;
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var saltBytes = RandomNumberGenerator.GetBytes(16);
        var salt = Convert.ToBase64String(saltBytes);
        var challenge = new MealPortalOtpChallenge
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            ContractEntityId = entityId.Value,
            MemberId = member.Id,
            AccessLinkId = link.Id,
            Channel = channel,
            CodeHash = HashCode(code, saltBytes),
            CodeSalt = salt,
            CodeExpiresAt = now.Add(CodeLifetime),
            CreatedAt = now
        };
        _db.MealPortalOtpChallenges.Add(challenge);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var message = $"Your meal ordering verification code is {code}. It expires in 10 minutes.";
        if (channel == "email")
        {
            var sender = await _emailSenderFactory.GetSenderAsync(ct);
            var result = await sender.SendAsync(destination, "Meal ordering verification code", message, ct);
            if (!result.Success)
            {
                _logger.LogWarning("Could not deliver meal portal email code for tenant {TenantId}: {Error}", tenantId, result.Error);
                await ExpireUndeliveredChallengeAsync(challenge.Id, ct);
                return new(false, "Could not deliver the verification code. Check the tenant's email setup and try again.", null, null, null);
            }
        }
        else
        {
            var sender = await _smsSenderFactory.GetSenderAsync(ct);
            var result = await sender.SendAsync(destination, message, ct);
            if (!result.Success)
            {
                _logger.LogWarning("Could not deliver meal portal SMS code for tenant {TenantId}: {Error}", tenantId, result.Error);
                await ExpireUndeliveredChallengeAsync(challenge.Id, ct);
                return new(false, "Could not deliver the verification code. Check the tenant's SMS setup and try again.", null, null, null);
            }
        }

        return new(true, null, challenge.Id, channel, MaskDestination(destination, channel));
    }

    public async Task<PortalOtpVerificationResult> VerifyCodeAsync(
        Guid challengeId, string code, CancellationToken ct)
    {
        if (code.Length != 6 || code.Any(character => !char.IsAsciiDigit(character)))
            return new(false, "Enter the six-digit verification code.", null, null);

        var tenantId = _tenantContext.TenantId;
        if (tenantId is null)
            return new(false, "Tenant context is required.", null, null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var challenge = await _db.MealPortalOtpChallenges
            .FromSqlInterpolated($"""
                SELECT * FROM meal_portal_otp_challenges
                WHERE tenant_id = {tenantId} AND id = {challengeId}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(ct);
        if (challenge is null || challenge.VerifiedAt is not null)
            return new(false, "This verification code is invalid or has already been used.", null, null);
        if (challenge.CodeExpiresAt <= DateTimeOffset.UtcNow)
            return new(false, "This verification code has expired. Request a new code.", null, null);
        if (challenge.AttemptCount >= MaxVerificationAttempts)
            return new(false, "Too many incorrect attempts. Request a new code.", null, null);

        var saltBytes = Convert.FromBase64String(challenge.CodeSalt);
        var submittedHash = Convert.FromHexString(HashCode(code, saltBytes));
        var storedHash = Convert.FromHexString(challenge.CodeHash);
        if (!CryptographicOperations.FixedTimeEquals(submittedHash, storedHash))
        {
            challenge.AttemptCount++;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(false, "The verification code is incorrect.", null, null);
        }

        var authenticationToken = GenerateToken();
        challenge.VerifiedAt = DateTimeOffset.UtcNow;
        challenge.PortalTokenHash = HashToken(authenticationToken);
        challenge.PortalTokenExpiresAt = DateTimeOffset.UtcNow.Add(AuthenticationLifetime);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(true, null, authenticationToken, challenge.MemberId);
    }

    public async Task<PortalAuthenticationContext?> AuthenticateAsync(string authenticationToken, CancellationToken ct)
    {
        var tokenHash = HashToken(authenticationToken);
        var now = DateTimeOffset.UtcNow;
        return await _db.MealPortalOtpChallenges.AsNoTracking()
            .Where(challenge => challenge.PortalTokenHash == tokenHash
                && challenge.VerifiedAt != null
                && challenge.PortalTokenExpiresAt > now)
            .Select(challenge => new PortalAuthenticationContext(
                challenge.MemberId, challenge.ContractEntityId, challenge.AccessLinkId))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<PortalAuthenticationContext?> AuthenticateForLinkAsync(
        string linkToken, string authenticationToken, CancellationToken ct)
    {
        var context = await AuthenticateAsync(authenticationToken, ct);
        if (context is null)
            return null;

        var now = DateTimeOffset.UtcNow;
        var linkIsValid = await _db.EntityAccessLinks.AsNoTracking()
            .AnyAsync(link => link.Id == context.AccessLinkId
                && link.Token == linkToken
                && link.ContractEntityId == context.ContractEntityId
                && link.IsActive && link.ValidFrom <= now && link.ValidTo >= now, ct);
        return linkIsValid ? context : null;
    }

    public async Task<PortalOrderSubmissionResult> SubmitOrdersAsync(
        string linkToken, string authenticationToken, Guid memberId,
        List<MealOrderService.OrderSelection> selections, CancellationToken ct)
    {
        if (selections.Count is < 1 or > 100)
            return new(false, "Select between 1 and 100 meal items.", null);

        var tenantId = _tenantContext.TenantId;
        if (tenantId is null)
            return new(false, "Tenant context is required.", null);

        var tokenHash = HashToken(authenticationToken);
        var challengeId = await _db.MealPortalOtpChallenges.AsNoTracking()
            .Where(challenge => challenge.TenantId == tenantId
                && challenge.PortalTokenHash == tokenHash)
            .Select(challenge => (Guid?)challenge.Id)
            .FirstOrDefaultAsync(ct);
        if (challengeId is null)
            return new(false, "Verify your identity before submitting the order.", null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var challenge = await _db.MealPortalOtpChallenges
            .FromSqlInterpolated($"""
                SELECT * FROM meal_portal_otp_challenges
                WHERE tenant_id = {tenantId} AND id = {challengeId.Value}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(ct);
        if (challenge is null || challenge.VerifiedAt is null
            || challenge.PortalTokenExpiresAt is not DateTimeOffset tokenExpiresAt
            || tokenExpiresAt <= DateTimeOffset.UtcNow)
            return new(false, "Your verification session has expired. Verify your identity again.", null);
        if (challenge.SubmissionUsedAt is not null)
            return new(false, "This authenticated link has already submitted an order.", null);
        if (challenge.MemberId != memberId)
            return new(false, "The authenticated member does not match the selected member.", null);

        var link = await _db.EntityAccessLinks
            .FromSqlInterpolated($"""
                SELECT * FROM entity_access_links
                WHERE tenant_id = {tenantId} AND id = {challenge.AccessLinkId}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(ct);
        if (link is null || link.Token != linkToken || !IsLinkActive(link, DateTimeOffset.UtcNow))
            return new(false, "This access link is invalid, expired, or inactive.", null);
        if (link.MaxUses.HasValue && link.CurrentUses >= link.MaxUses.Value)
            return new(false, "This access link has reached its maximum number of submissions.", null);

        var memberHasSubmitted = await _db.MealPortalOtpChallenges.AnyAsync(candidate =>
            candidate.AccessLinkId == link.Id && candidate.MemberId == memberId
            && candidate.SubmissionUsedAt != null, ct);
        if (memberHasSubmitted)
            return new(false, "This member has already submitted an order through this link.", null);

        var allowedMealTypes = await _linkService.GetAllowedMealTypesAsync(linkToken, ct);
        foreach (var selection in selections)
        {
            var requestedMealType = MealTypeCatalogService.NormalizeCode(selection.MealType);
            if (requestedMealType is null || !allowedMealTypes.Contains(requestedMealType, StringComparer.Ordinal))
                return new(false, "The access link does not allow one or more selected meal types.", null);
        }

        var orders = await _orderService.BulkPlaceOrdersAsync(
            challenge.ContractEntityId,
            new MealOrderService.BulkPlaceOrderRequest(challenge.MemberId, selections),
            ct);
        var now = DateTimeOffset.UtcNow;
        challenge.SubmissionUsedAt = now;
        link.CurrentUses++;
        link.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(true, null, orders);
    }

    private async Task ExpireUndeliveredChallengeAsync(Guid challengeId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await _db.MealPortalOtpChallenges
            .Where(challenge => challenge.Id == challengeId)
            .ExecuteUpdateAsync(update => update.SetProperty(challenge => challenge.CodeExpiresAt, now), ct);
    }

    private static bool IsLinkActive(EntityAccessLink link, DateTimeOffset now) =>
        link.IsActive && now >= link.ValidFrom && now <= link.ValidTo;

    private static string HashCode(string code, byte[] salt) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(
            code, salt, 120_000, HashAlgorithmName.SHA256, 32));

    private static string GenerateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string MaskDestination(string destination, string channel)
    {
        if (channel == "email")
        {
            var at = destination.IndexOf('@');
            if (at < 0) return "***";
            if (at <= 1) return $"***{destination[at..]}";
            return $"{destination[0]}***{destination[at..]}";
        }

        var visibleDigits = destination.Length <= 2 ? destination : destination[^2..];
        return $"***{visibleDigits}";
    }
}
