using System.Text.Json;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalitySaaS.Infrastructure.OAuth;

/// <summary>
/// Resolves the correct IOAuthProvider (with the correct client
/// credentials) for the current tenant + requested provider name.
/// Same fallback shape as EmailSenderFactory/PaymentGatewayFactory:
/// look for an active tenant_integration_configs row
/// (integration_type='OAuth', provider='Google'|'Apple') first, fall
/// back to the platform-wide default configured in appsettings.json
/// under Oauth:Google / Oauth:Apple when the tenant hasn't configured
/// their own (e.g. a smaller tenant riding on the platform's own
/// Google/Apple app registration rather than running their own).
/// </summary>
public interface IOAuthProviderFactory
{
    Task<IOAuthProvider?> GetProviderAsync(string providerName, CancellationToken ct);
}

public class OAuthProviderFactory : IOAuthProviderFactory
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IConfiguration _config;
    private readonly IServiceProvider _serviceProvider;

    public OAuthProviderFactory(AppDbContext db, ITenantContext tenantContext, IConfiguration config, IServiceProvider serviceProvider)
    {
        _db = db;
        _tenantContext = tenantContext;
        _config = config;
        _serviceProvider = serviceProvider;
    }

    public async Task<IOAuthProvider?> GetProviderAsync(string providerName, CancellationToken ct)
    {
        var normalized = providerName.Trim().ToLowerInvariant() switch
        {
            "google" => "Google",
            "apple" => "Apple",
            _ => null
        };
        if (normalized is null)
            return null;

        var credentials = await ResolveCredentialsAsync(normalized, ct);
        if (credentials is null)
            return null; // not configured at either tenant or platform level

        var httpClientFactory = _serviceProvider.GetRequiredService<IHttpClientFactory>();
        var idTokenValidator = _serviceProvider.GetRequiredService<OidcIdTokenValidator>();

        return normalized switch
        {
            "Google" => new GoogleOAuthProvider(credentials, httpClientFactory, idTokenValidator),
            "Apple" => new AppleOAuthProvider(credentials, httpClientFactory, idTokenValidator),
            _ => null
        };
    }

    private async Task<OAuthClientCredentials?> ResolveCredentialsAsync(string providerName, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not null)
        {
            var tenantConfig = await _db.TenantIntegrationConfigs.AsNoTracking()
                .Where(c => c.TenantId == _tenantContext.TenantId
                    && c.IntegrationType == "OAuth"
                    && c.Provider == providerName
                    && c.IsActive)
                .OrderByDescending(c => c.UpdatedAt)
                .FirstOrDefaultAsync(ct);

            if (tenantConfig is not null)
            {
                var root = JsonDocument.Parse(tenantConfig.ConfigJson).RootElement;
                return new OAuthClientCredentials(
                    ClientId: GetString(root, "clientId") ?? "",
                    ClientSecret: GetString(root, "clientSecret"),
                    AppleTeamId: GetString(root, "appleTeamId"),
                    AppleKeyId: GetString(root, "appleKeyId"),
                    ApplePrivateKeyPem: GetString(root, "applePrivateKeyPem"));
            }
        }

        // Platform-wide default from appsettings — mirrors Program.cs's
        // conditional Stripe/Twilio/Smtp registration pattern.
        var section = _config.GetSection($"Oauth:{providerName}");
        var clientId = section["ClientId"];
        if (string.IsNullOrWhiteSpace(clientId))
            return null;

        return new OAuthClientCredentials(
            ClientId: clientId,
            ClientSecret: section["ClientSecret"],
            AppleTeamId: section["AppleTeamId"],
            AppleKeyId: section["AppleKeyId"],
            ApplePrivateKeyPem: section["ApplePrivateKeyPem"]);
    }

    private static string? GetString(JsonElement root, string property) =>
        root.TryGetProperty(property, out var el) ? el.GetString() : null;
}
