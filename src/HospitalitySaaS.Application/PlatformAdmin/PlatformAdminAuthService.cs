using System.Data;
using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record BootstrapRequest(string Email, string Password, string BootstrapToken);
public record BootstrapResult(bool Success, string? Error, Guid? AdminId);

public record PlatformAdminLoginRequest(string Email, string Password);
public record PlatformAdminSessionInfo(Guid AdminId, string Email, string Role, DateTimeOffset ExpiresAt);
public record PlatformAdminLoginResult(bool Success, string? Error, string? SessionToken, PlatformAdminSessionInfo? Session);

/// <summary>
/// Issues opaque, fixed-lifetime platform-admin sessions. Only a hash
/// of the session token is stored; the raw value is returned to the API
/// so it can be set as an HttpOnly cookie.
/// </summary>
public class PlatformAdminAuthService
{
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
    private readonly AppDbContext _db;
    private readonly IConfiguration _config;
    private readonly PlatformAdminAuditLogger _auditLogger;
    // BCrypt password hashing (user-requested switch from ASP.NET Identity PasswordHasher).

    public PlatformAdminAuthService(AppDbContext db, IConfiguration config, PlatformAdminAuditLogger auditLogger)
    {
        _db = db;
        _config = config;
        _auditLogger = auditLogger;
    }

    /// <summary>
    /// Works exactly once, while platform_admins is empty, and only
    /// when the operator-supplied secret is configured out of band as
    /// PlatformAdmin__BootstrapToken.
    /// </summary>
    public async Task<BootstrapResult> BootstrapAsync(BootstrapRequest request, CancellationToken ct)
    {
        var configuredToken = _config["PlatformAdmin:BootstrapToken"];
        if (string.IsNullOrWhiteSpace(configuredToken) || configuredToken.Length < 32 ||
            string.IsNullOrWhiteSpace(request.BootstrapToken) ||
            !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(configuredToken)),
                SHA256.HashData(Encoding.UTF8.GetBytes(request.BootstrapToken))))
            return new BootstrapResult(false, "Platform admin bootstrap is unavailable or the token is invalid.", null);

        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var anyAdminExists = await _db.PlatformAdmins.AsNoTracking().AnyAsync(ct);
        if (anyAdminExists)
            return new BootstrapResult(false, "A platform admin already exists. Ask an existing admin to create your account.", null);

        var admin = new HospitalitySaaS.Domain.Entities.PlatformAdmin
        {
            Id = Guid.NewGuid(),
            Email = request.Email,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        _db.PlatformAdmins.Add(admin);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        // Self-attributed — there is no other actor for the very
        // first platform admin to exist. Every PlatformAdmin created
        // after this one goes through PlatformAdminManagementService.CreateAsync
        // instead, attributed to whichever already-authenticated admin
        // created it.
        await _auditLogger.LogAsync(admin.Id, "platform_admins", admin.Id, "INSERT", tenantId: null,
            newData: new { admin.Id, admin.Email, Bootstrap = true }, ct);

        return new BootstrapResult(true, null, admin.Id);
    }

    public async Task<PlatformAdminLoginResult> LoginAsync(PlatformAdminLoginRequest request, CancellationToken ct)
    {
        var admin = await _db.PlatformAdmins.FirstOrDefaultAsync(a => a.Email == request.Email && a.IsActive, ct);

        // Same generic-error-either-way rationale as AuthService.LoginAsync.
        const string genericError = "Invalid email or password.";
        if (admin is null)
            return new PlatformAdminLoginResult(false, genericError, null, null);

        if (!BCrypt.Net.BCrypt.Verify(request.Password, admin.PasswordHash))
            return new PlatformAdminLoginResult(false, genericError, null, null);

        if (BCrypt.Net.BCrypt.PasswordNeedsRehash(admin.PasswordHash, 12))
            admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        var now = DateTimeOffset.UtcNow;
        var sessionExpiresAt = now + SessionLifetime;
        admin.LastLoginAt = now;
        var (sessionToken, sessionEntity) = CreateSessionToken(admin.Id, sessionExpiresAt);
        _db.PlatformAdminRefreshTokens.Add(sessionEntity);
        await _db.SaveChangesAsync(ct);

        return new PlatformAdminLoginResult(
            true,
            null,
            sessionToken,
            new PlatformAdminSessionInfo(admin.Id, admin.Email, PlatformAdminRoles.Normalize(admin.Role), sessionExpiresAt));
    }

    public async Task LogoutAsync(string rawSessionToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawSessionToken)
            || !rawSessionToken.StartsWith("pa1.", StringComparison.Ordinal))
            return;

        var tokenHash = HashToken(rawSessionToken);
        var existing = await _db.PlatformAdminRefreshTokens
            .FirstOrDefaultAsync(token => token.TokenHash == tokenHash, ct);
        if (existing is not null && existing.RevokedAt is null)
        {
            existing.RevokedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<PlatformAdminSessionInfo?> ValidateSessionAsync(string rawSessionToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawSessionToken)
            || !rawSessionToken.StartsWith("pa1.", StringComparison.Ordinal))
            return null;

        var tokenHash = HashToken(rawSessionToken);
        var session = await _db.PlatformAdminRefreshTokens
            .AsNoTracking()
            .FirstOrDefaultAsync(token => token.TokenHash == tokenHash, ct);
        if (session is null)
            return null;
        if (session.RevokedAt is not null || session.ExpiresAt <= DateTimeOffset.UtcNow)
            return null;

        var admin = await _db.PlatformAdmins
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == session.PlatformAdminId && candidate.IsActive, ct);
        return admin is null
            ? null
            : new PlatformAdminSessionInfo(admin.Id, admin.Email, PlatformAdminRoles.Normalize(admin.Role), session.ExpiresAt);
    }

    private static (string RawToken, PlatformAdminRefreshToken Entity) CreateSessionToken(
        Guid platformAdminId,
        DateTimeOffset expiresAt)
    {
        var rawToken = $"pa1.{GenerateUrlSafeToken()}";
        return (rawToken, new PlatformAdminRefreshToken
        {
            Id = Guid.NewGuid(),
            PlatformAdminId = platformAdminId,
            TokenHash = HashToken(rawToken),
            ExpiresAt = expiresAt,
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    private static string GenerateUrlSafeToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
