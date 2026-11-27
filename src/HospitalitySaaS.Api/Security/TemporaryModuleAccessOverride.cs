using System.Security.Claims;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Security;

public static class TemporaryModuleAccessOverride
{
    public static async Task<bool> AppliesToAsync(
        ClaimsPrincipal user,
        Guid tenantId,
        AppDbContext db,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var email = user.FindFirstValue(ClaimTypes.Email)?.Trim();
        if (user.Identity?.IsAuthenticated != true
            || string.Equals(user.FindFirstValue("auth_method"), "api_key", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            || string.IsNullOrWhiteSpace(email))
            return false;

        var configuredEmails = configuration
            .GetSection("ModuleAccessOverrides:TemporaryFullAccessEmails")
            .Get<string[]>();
        if (configuredEmails is null
            || !configuredEmails.Contains(email, StringComparer.OrdinalIgnoreCase))
            return false;

        var normalizedEmail = email.ToLowerInvariant();
        return await db.Set<UserAccount>().AsNoTracking().AnyAsync(account =>
            account.Id == userId
            && account.TenantId == tenantId
            && account.IsActive
            && account.Email.ToLower() == normalizedEmail,
            ct);
    }
}
