using System.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record BootstrapRequest(string Email, string Password, string BootstrapToken);
public record BootstrapResult(bool Success, string? Error, Guid? AdminId);

public record PlatformAdminLoginRequest(string Email, string Password);
public record PlatformAdminLoginResult(bool Success, string? Error, string? Token, DateTimeOffset? ExpiresAt, string? RefreshToken);
public record PlatformAdminRefreshResult(bool Success, string? Error, string? Token, DateTimeOffset? ExpiresAt, string? RefreshToken);

/// <summary>
/// Uses the shared signing key from configuration. Its opaque refresh
/// token rotates on use and has a fixed eight-hour session expiry.
///
/// Issues a DIFFERENT shape of token than AuthService: no "tenant_id"
/// claim (there isn't one), a "token_type"="platform_admin" claim
/// instead, and role "PlatformAdmin". AuthContextMiddleware and the
/// "PlatformAdminOnly" authorization policy (Program.cs) both key off
/// token_type — a platform-admin token cannot pass the tenant
/// cross-check on any tenant-scoped route, and a tenant user's token
/// cannot satisfy PlatformAdminOnly, so the two identity spaces can't
/// be confused for each other even if a token leaks to the wrong
/// place.
/// </summary>
public class PlatformAdminAuthService
{
    private static readonly TimeSpan RefreshSessionLifetime = TimeSpan.FromHours(8);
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
            return new PlatformAdminLoginResult(false, genericError, null, null, null);

        if (!BCrypt.Net.BCrypt.Verify(request.Password, admin.PasswordHash))
            return new PlatformAdminLoginResult(false, genericError, null, null, null);

        if (BCrypt.Net.BCrypt.PasswordNeedsRehash(admin.PasswordHash, 12))
            admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        var now = DateTimeOffset.UtcNow;
        var sessionExpiresAt = now + RefreshSessionLifetime;
        admin.LastLoginAt = now;
        var (token, expiresAt) = IssueToken(admin, sessionExpiresAt);
        var (refreshToken, refreshTokenEntity) = CreateRefreshToken(admin.Id, sessionExpiresAt);
        _db.PlatformAdminRefreshTokens.Add(refreshTokenEntity);
        await _db.SaveChangesAsync(ct);

        return new PlatformAdminLoginResult(true, null, token, expiresAt, refreshToken);
    }

    public async Task<PlatformAdminRefreshResult> RefreshAsync(string rawRefreshToken, CancellationToken ct)
    {
        const string genericError = "Invalid or expired refresh token. Please log in again.";
        var tokenHash = HashToken(rawRefreshToken);
        var existing = await _db.PlatformAdminRefreshTokens
            .FirstOrDefaultAsync(token => token.TokenHash == tokenHash, ct);
        if (existing is null)
            return new PlatformAdminRefreshResult(false, genericError, null, null, null);

        if (existing.RevokedAt is not null)
        {
            await RevokeActiveRefreshTokensAsync(existing.PlatformAdminId, ct);
            return new PlatformAdminRefreshResult(false, genericError, null, null, null);
        }

        var now = DateTimeOffset.UtcNow;
        if (existing.ExpiresAt <= now)
            return new PlatformAdminRefreshResult(false, genericError, null, null, null);

        var admin = await _db.PlatformAdmins
            .FirstOrDefaultAsync(candidate => candidate.Id == existing.PlatformAdminId && candidate.IsActive, ct);
        if (admin is null)
        {
            await RevokeActiveRefreshTokensAsync(existing.PlatformAdminId, ct);
            return new PlatformAdminRefreshResult(false, genericError, null, null, null);
        }

        var (newRefreshToken, replacement) = CreateRefreshToken(admin.Id, existing.ExpiresAt);
        existing.RevokedAt = now;
        existing.ReplacedByTokenId = replacement.Id;
        _db.PlatformAdminRefreshTokens.Add(replacement);
        var (accessToken, accessExpiresAt) = IssueToken(admin, existing.ExpiresAt);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new PlatformAdminRefreshResult(false, genericError, null, null, null);
        }

        return new PlatformAdminRefreshResult(true, null, accessToken, accessExpiresAt, newRefreshToken);
    }

    public async Task LogoutAsync(string rawRefreshToken, CancellationToken ct)
    {
        var tokenHash = HashToken(rawRefreshToken);
        var existing = await _db.PlatformAdminRefreshTokens
            .FirstOrDefaultAsync(token => token.TokenHash == tokenHash, ct);
        if (existing is not null && existing.RevokedAt is null)
        {
            existing.RevokedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
    }

    private async Task RevokeActiveRefreshTokensAsync(Guid platformAdminId, CancellationToken ct)
    {
        var activeTokens = await _db.PlatformAdminRefreshTokens
            .Where(token => token.PlatformAdminId == platformAdminId && token.RevokedAt == null)
            .ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var token in activeTokens)
            token.RevokedAt = now;
        if (activeTokens.Count > 0)
            await _db.SaveChangesAsync(ct);
    }

    private static (string RawToken, PlatformAdminRefreshToken Entity) CreateRefreshToken(
        Guid platformAdminId,
        DateTimeOffset expiresAt)
    {
        var rawToken = GenerateUrlSafeToken();
        return (rawToken, new PlatformAdminRefreshToken
        {
            Id = Guid.NewGuid(),
            PlatformAdminId = platformAdminId,
            TokenHash = HashToken(rawToken),
            ExpiresAt = expiresAt,
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    private (string Token, DateTimeOffset ExpiresAt) IssueToken(
        HospitalitySaaS.Domain.Entities.PlatformAdmin admin,
        DateTimeOffset sessionExpiresAt)
    {
        var signingKey = _config["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");
        var issuer = _config["Jwt:Issuer"] ?? "hospitality-saas";
        var audience = _config["Jwt:Audience"] ?? "hospitality-saas";
        // Deliberately shorter-lived than tenant tokens by default —
        // platform-admin tokens can touch every tenant, so a smaller
        // blast radius per stolen token is worth the extra logins.
        var configuredExpiryMinutes = int.TryParse(_config["Jwt:PlatformAdminExpiryMinutes"], out var m) ? m : 30;
        var expiryMinutes = Math.Clamp(configuredExpiryMinutes, 1, (int)RefreshSessionLifetime.TotalMinutes);

        var proposedExpiry = DateTimeOffset.UtcNow.AddMinutes(expiryMinutes);
        var expiresAt = proposedExpiry < sessionExpiresAt ? proposedExpiry : sessionExpiresAt;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, admin.Id.ToString()),
            new(ClaimTypes.Email, admin.Email),
            new(ClaimTypes.Role, "PlatformAdmin"),
            new("token_type", "platform_admin"),
            new("platform_admin_role", PlatformAdminRoles.Normalize(admin.Role)),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }

    private static string GenerateUrlSafeToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
