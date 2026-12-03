using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Application.MealBooking;

public sealed record EntityAdminAccessLinkDto(
    Guid Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt);

public sealed record EntityAdminAccessLinkCreation(
    Guid Id, string Token, DateTimeOffset ExpiresAt);

public sealed record EntityAdminPortalInfo(
    string EntityName, string? AdminName, bool HasEmail, bool HasPhone);

public sealed record EntityAdminOtpRequestResult(
    bool Success, string? Error, Guid? ChallengeId, string? Channel, string? Destination);

public sealed record EntityAdminOtpVerificationResult(
    bool Success, string? Error, string? AuthenticationToken);

public sealed record EntityAdminPortalDashboard(
    string EntityName, string? AdminName, string Currency,
    ContractEntityService.DashboardDto Summary);

public sealed record EntityAdminSession(Guid TenantId, Guid ContractEntityId, Guid AccessLinkId);

public sealed class EntityAdminPortalService
{
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromDays(90);
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(15);
    private const int MaxRequestsPerWindow = 3;
    private const int MaxVerificationAttempts = 5;

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly ContractEntityService _entityService;
    private readonly IEmailSenderFactory _emailSenderFactory;
    private readonly ISmsSenderFactory _smsSenderFactory;
    private readonly ILogger<EntityAdminPortalService> _logger;

    public EntityAdminPortalService(
        AppDbContext db,
        ITenantContext tenantContext,
        ContractEntityService entityService,
        IEmailSenderFactory emailSenderFactory,
        ISmsSenderFactory smsSenderFactory,
        ILogger<EntityAdminPortalService> logger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _entityService = entityService;
        _emailSenderFactory = emailSenderFactory;
        _smsSenderFactory = smsSenderFactory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<EntityAdminAccessLinkDto>> ListLinksAsync(
        Guid tenantId, Guid entityId, CancellationToken ct)
    {
        return await _db.EntityAdminAccessLinks.AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.ContractEntityId == entityId)
            .OrderByDescending(link => link.CreatedAt)
            .Select(link => new EntityAdminAccessLinkDto(
                link.Id, link.CreatedAt, link.ExpiresAt, link.RevokedAt))
            .ToListAsync(ct);
    }

    public async Task<EntityAdminAccessLinkCreation?> CreateLinkAsync(
        Guid tenantId, Guid entityId, CancellationToken ct)
    {
        var entityExists = await _db.ContractEntities.AsNoTracking()
            .AnyAsync(entity => entity.TenantId == tenantId
                && entity.Id == entityId
                && entity.Status == "ACTIVE", ct);
        if (!entityExists)
            return null;

        var now = DateTimeOffset.UtcNow;
        var token = GenerateToken();
        var link = new EntityAdminAccessLink
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContractEntityId = entityId,
            TokenHash = HashToken(token),
            CreatedAt = now,
            ExpiresAt = now.Add(LinkLifetime)
        };
        _db.EntityAdminAccessLinks.Add(link);
        await _db.SaveChangesAsync(ct);
        return new EntityAdminAccessLinkCreation(link.Id, token, link.ExpiresAt);
    }

    public async Task<bool> RevokeLinkAsync(
        Guid tenantId, Guid entityId, Guid linkId, CancellationToken ct)
    {
        var link = await _db.EntityAdminAccessLinks
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                && candidate.ContractEntityId == entityId
                && candidate.Id == linkId, ct);
        if (link is null)
            return false;

        if (link.RevokedAt is null)
        {
            link.RevokedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        return true;
    }

    public async Task<EntityAdminPortalInfo?> ValidateLinkAsync(string token, CancellationToken ct)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId is null || string.IsNullOrWhiteSpace(token))
            return null;

        var now = DateTimeOffset.UtcNow;
        var tokenHash = HashToken(token);
        var link = await _db.EntityAdminAccessLinks.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                && candidate.TokenHash == tokenHash
                && candidate.RevokedAt == null
                && candidate.ExpiresAt > now, ct);
        if (link is null)
            return null;

        var entity = await _db.ContractEntities.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                && candidate.Id == link.ContractEntityId
                && candidate.Status == "ACTIVE", ct);
        if (entity is null)
            return null;

        return new EntityAdminPortalInfo(
            entity.Name,
            entity.AdminName,
            !string.IsNullOrWhiteSpace(entity.AdminEmail),
            !string.IsNullOrWhiteSpace(entity.AdminPhone));
    }

    public async Task<EntityAdminOtpRequestResult> RequestCodeAsync(
        string token, string channel, CancellationToken ct)
    {
        channel = channel.Trim().ToLowerInvariant();
        if (channel is not ("email" or "sms"))
            return new(false, "Choose email or text message verification.", null, null, null);
        if (string.IsNullOrWhiteSpace(token))
            return new(false, "This dashboard link is invalid or expired.", null, null, null);

        var tenantId = _tenantContext.TenantId;
        if (tenantId is null)
            return new(false, "Tenant context is required.", null, null, null);

        var now = DateTimeOffset.UtcNow;
        var tokenHash = HashToken(token);
        EntityAdminOtpChallenge challenge;
        string destination;
        string code;
        await using (var transaction = await _db.Database.BeginTransactionAsync(ct))
        {
            var link = await _db.EntityAdminAccessLinks
                .FromSqlInterpolated($"""
                    SELECT * FROM entity_admin_access_links
                    WHERE tenant_id = {tenantId} AND token_hash = {tokenHash}
                    FOR UPDATE
                    """)
                .FirstOrDefaultAsync(ct);
            if (link is null || link.RevokedAt is not null || link.ExpiresAt <= now)
                return new(false, "This dashboard link is invalid, expired, or revoked.", null, null, null);

            var entity = await _db.ContractEntities.AsNoTracking()
                .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                    && candidate.Id == link.ContractEntityId
                    && candidate.Status == "ACTIVE", ct);
            if (entity is null)
                return new(false, "This entity dashboard is unavailable.", null, null, null);

            destination = channel == "email" ? entity.AdminEmail ?? string.Empty : entity.AdminPhone ?? string.Empty;
            if (string.IsNullOrWhiteSpace(destination))
                return new(false, $"No registered {channel} contact is available for this entity admin.", null, null, null);

            var recentRequests = await _db.EntityAdminOtpChallenges.CountAsync(existing =>
                existing.TenantId == tenantId
                && existing.AccessLinkId == link.Id
                && existing.CreatedAt >= now - RequestWindow, ct);
            if (recentRequests >= MaxRequestsPerWindow)
                return new(false, "Too many verification codes were requested. Try again later.", null, null, null);

            var previousChallenges = await _db.EntityAdminOtpChallenges
                .Where(existing => existing.TenantId == tenantId
                    && existing.AccessLinkId == link.Id
                    && existing.VerifiedAt == null
                    && existing.CodeExpiresAt > now)
                .ToListAsync(ct);
            foreach (var previous in previousChallenges)
                previous.CodeExpiresAt = now;

            code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var saltBytes = RandomNumberGenerator.GetBytes(16);
            challenge = new EntityAdminOtpChallenge
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                ContractEntityId = link.ContractEntityId,
                AccessLinkId = link.Id,
                Channel = channel,
                CodeHash = HashCode(code, saltBytes),
                CodeSalt = Convert.ToBase64String(saltBytes),
                CodeExpiresAt = now.Add(CodeLifetime),
                CreatedAt = now
            };
            _db.EntityAdminOtpChallenges.Add(challenge);
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        var message = $"Your entity dashboard verification code is {code}. It expires in 10 minutes.";
        if (channel == "email")
        {
            var sender = await _emailSenderFactory.GetSenderAsync(ct);
            var result = await sender.SendAsync(destination, "Entity dashboard verification code", message, ct);
            if (!result.Success)
            {
                _logger.LogWarning("Could not deliver entity admin email code for tenant {TenantId}: {Error}", tenantId, result.Error);
                await ExpireUndeliveredChallengeAsync(challenge.Id, tenantId.Value, ct);
                return new(false, "Could not deliver the code. Check the tenant's email setup and try again.", null, null, null);
            }
        }
        else
        {
            var sender = await _smsSenderFactory.GetSenderAsync(ct);
            var result = await sender.SendAsync(destination, message, ct);
            if (!result.Success)
            {
                _logger.LogWarning("Could not deliver entity admin SMS code for tenant {TenantId}: {Error}", tenantId, result.Error);
                await ExpireUndeliveredChallengeAsync(challenge.Id, tenantId.Value, ct);
                return new(false, "Could not deliver the code. Check the tenant's SMS setup and try again.", null, null, null);
            }
        }

        return new(true, null, challenge.Id, channel, MaskDestination(destination, channel));
    }

    public async Task<EntityAdminOtpVerificationResult> VerifyCodeAsync(
        Guid challengeId, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != 6 || code.Any(character => !char.IsAsciiDigit(character)))
            return new(false, "Enter the six-digit verification code.", null);

        var tenantId = _tenantContext.TenantId;
        if (tenantId is null)
            return new(false, "Tenant context is required.", null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var challenge = await _db.EntityAdminOtpChallenges
            .FromSqlInterpolated($"""
                SELECT * FROM entity_admin_otp_challenges
                WHERE tenant_id = {tenantId} AND id = {challengeId}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(ct);
        if (challenge is null || challenge.VerifiedAt is not null)
            return new(false, "This verification code is invalid or has already been used.", null);
        if (challenge.CodeExpiresAt <= DateTimeOffset.UtcNow)
            return new(false, "This verification code has expired. Request a new code.", null);
        if (challenge.AttemptCount >= MaxVerificationAttempts)
            return new(false, "Too many incorrect attempts. Request a new code.", null);

        var saltBytes = Convert.FromBase64String(challenge.CodeSalt);
        var submittedHash = Convert.FromHexString(HashCode(code, saltBytes));
        var storedHash = Convert.FromHexString(challenge.CodeHash);
        if (!CryptographicOperations.FixedTimeEquals(submittedHash, storedHash))
        {
            challenge.AttemptCount++;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(false, "The verification code is incorrect.", null);
        }

        var sessionToken = GenerateToken();
        challenge.VerifiedAt = DateTimeOffset.UtcNow;
        challenge.SessionTokenHash = HashToken(sessionToken);
        challenge.SessionTokenExpiresAt = DateTimeOffset.UtcNow.Add(SessionLifetime);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(true, null, sessionToken);
    }

    public async Task<EntityAdminPortalDashboard?> GetDashboardAsync(
        string linkToken, string sessionToken, CancellationToken ct)
    {
        var session = await AuthenticateAsync(linkToken, sessionToken, ct);
        if (session is null)
            return null;

        var entity = await _db.ContractEntities.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.TenantId == session.TenantId
                && candidate.Id == session.ContractEntityId
                && candidate.Status == "ACTIVE", ct);
        if (entity is null)
            return null;

        var summary = await _entityService.GetDashboardAsync(session.TenantId, entity.Id, ct);
        return summary is null
            ? null
            : new EntityAdminPortalDashboard(entity.Name, entity.AdminName, entity.Currency, summary);
    }

    public async Task<EntityAdminSession?> AuthenticateAsync(
        string linkToken, string sessionToken, CancellationToken ct)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId is null || string.IsNullOrWhiteSpace(linkToken) || string.IsNullOrWhiteSpace(sessionToken))
            return null;

        var now = DateTimeOffset.UtcNow;
        var sessionHash = HashToken(sessionToken);
        var authentication = await _db.EntityAdminOtpChallenges.AsNoTracking()
            .Where(challenge => challenge.TenantId == tenantId
                && challenge.SessionTokenHash == sessionHash
                && challenge.VerifiedAt != null
                && challenge.SessionTokenExpiresAt > now)
            .Select(challenge => new { challenge.ContractEntityId, challenge.AccessLinkId })
            .FirstOrDefaultAsync(ct);
        if (authentication is null)
            return null;

        var linkHash = HashToken(linkToken);
        var linkIsValid = await _db.EntityAdminAccessLinks.AsNoTracking()
            .AnyAsync(link => link.TenantId == tenantId
                && link.Id == authentication.AccessLinkId
                && link.ContractEntityId == authentication.ContractEntityId
                && link.TokenHash == linkHash
                && link.RevokedAt == null
                && link.ExpiresAt > now, ct);
        if (!linkIsValid)
            return null;

        var entityIsActive = await _db.ContractEntities.AsNoTracking()
            .AnyAsync(entity => entity.TenantId == tenantId
                && entity.Id == authentication.ContractEntityId
                && entity.Status == "ACTIVE", ct);
        return entityIsActive
            ? new EntityAdminSession(tenantId.Value, authentication.ContractEntityId, authentication.AccessLinkId)
            : null;
    }

    private async Task ExpireUndeliveredChallengeAsync(Guid challengeId, Guid tenantId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await _db.EntityAdminOtpChallenges
            .Where(challenge => challenge.TenantId == tenantId && challenge.Id == challengeId)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(challenge => challenge.CodeExpiresAt, now)
                .SetProperty(challenge => challenge.SessionTokenExpiresAt, now), ct);
    }

    private static string GenerateToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static string HashCode(string code, byte[] salt) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(
            code, salt, 120_000, HashAlgorithmName.SHA256, 32)).ToLowerInvariant();

    private static string MaskDestination(string destination, string channel)
    {
        if (channel == "email")
        {
            var at = destination.IndexOf('@');
            return at <= 1 || at == destination.Length - 1
                ? "***"
                : $"{destination[0]}***{destination[at..]}";
        }

        var digits = new string(destination.Where(char.IsAsciiDigit).ToArray());
        return digits.Length <= 4 ? "****" : $"******{digits[^4..]}";
    }
}
