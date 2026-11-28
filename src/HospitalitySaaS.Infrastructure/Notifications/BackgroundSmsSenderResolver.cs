using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Infrastructure.Notifications;

public interface IBackgroundSmsSenderResolver
{
    Task<ISmsSender> GetSenderAsync(Guid tenantId, CancellationToken ct);
}

public class BackgroundSmsSenderResolver : IBackgroundSmsSenderResolver
{
    private readonly OutboxDbContext _db;
    private readonly DefaultSmsSenderHolder _defaultHolder;

    public BackgroundSmsSenderResolver(OutboxDbContext db, DefaultSmsSenderHolder defaultHolder)
    {
        _db = db;
        _defaultHolder = defaultHolder;
    }

    public async Task<ISmsSender> GetSenderAsync(Guid tenantId, CancellationToken ct)
    {
        var config = await _db.Set<TenantIntegrationConfig>().AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.IntegrationType == "Sms" && c.IsActive)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);

        if (config is null)
            return _defaultHolder.Sender;
        if (!string.Equals(config.Provider, "Twilio", StringComparison.OrdinalIgnoreCase))
            return new UnconfiguredSmsSender();

        using var document = JsonDocument.Parse(config.ConfigJson);
        var root = document.RootElement;
        string Get(string key) => root.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
        var configJson = JsonSerializer.Serialize(new
        {
            accountSid = Get("accountSid"),
            authToken = Get("authToken"),
            fromPhoneNumber = Get("fromPhoneNumber")
        });
        return new ConfigurableTwilioSmsSender(configJson);
    }
}
