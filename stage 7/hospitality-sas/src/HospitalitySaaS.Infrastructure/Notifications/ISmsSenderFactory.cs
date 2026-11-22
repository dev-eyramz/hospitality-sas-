using System.Text.Json;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Resolves the correct ISmsSender for the current tenant based on
/// their active integration config in tenant_integration_configs.
/// Falls back to the platform-wide default (TwilioSmsSender or
/// LoggingSmsSender from Program.cs) when the tenant has no active
/// SMS integration configured.
/// </summary>
public interface ISmsSenderFactory
{
    Task<ISmsSender> GetSenderAsync(CancellationToken ct);
}

public class SmsSenderFactory : ISmsSenderFactory
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IServiceProvider _serviceProvider;

    public SmsSenderFactory(AppDbContext db, ITenantContext tenantContext, IServiceProvider serviceProvider)
    {
        _db = db;
        _tenantContext = tenantContext;
        _serviceProvider = serviceProvider;
    }

    public async Task<ISmsSender> GetSenderAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return _serviceProvider.GetRequiredService<DefaultSmsSenderHolder>().Sender;

        var config = await _db.TenantIntegrationConfigs.AsNoTracking()
            .Where(c => c.TenantId == _tenantContext.TenantId
                && c.IntegrationType == "Sms"
                && c.IsActive)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);

        if (config is null)
            return _serviceProvider.GetRequiredService<DefaultSmsSenderHolder>().Sender;

        return BuildSender(config);
    }

    private static ISmsSender BuildSender(Domain.Entities.TenantIntegrationConfig config)
    {
        // Currently only Twilio is supported as a per-tenant SMS provider.
        // The config_json should contain: accountSid, authToken, fromPhoneNumber.
        // For unknown providers, fall back to logging sender.
        return config.Provider.ToUpperInvariant() switch
        {
            "TWILIO" => new ConfigurableTwilioSmsSender(config.ConfigJson),
            _ => new LoggingSmsSender(Microsoft.Extensions.Logging.Abstractions.NullLogger<LoggingSmsSender>.Instance)
        };
    }
}

/// <summary>
/// Holds the platform-wide default ISmsSender (resolved once at
/// startup from Program.cs's conditional registration). The factory
/// falls back to this when a tenant has no active SMS config.
/// </summary>
public class DefaultSmsSenderHolder
{
    public ISmsSender Sender { get; }
    public DefaultSmsSenderHolder(ISmsSender sender) { Sender = sender; }
}

/// <summary>
/// Twilio SMS sender built from per-tenant config_json rather than
/// appsettings.json. Same Twilio SDK approach as TwilioSmsSender —
/// see that class's doc comment for the verification caveat.
///
/// NOTE: TwilioClient.Init is process-global, so constructing this
/// sender for different tenants in the same process will re-init the
/// global client. This is the same limitation as the existing
/// TwilioSmsSender. For true multi-tenant Twilio, each send would
/// need to use a separate TwilioRestClient instance — a future
/// improvement.
/// </summary>
public class ConfigurableTwilioSmsSender : ISmsSender
{
    private readonly string _accountSid;
    private readonly string _authToken;
    private readonly string _fromNumber;

    public ConfigurableTwilioSmsSender(string configJson)
    {
        var json = JsonDocument.Parse(configJson);
        var root = json.RootElement;
        _accountSid = root.TryGetProperty("accountSid", out var sid) ? sid.GetString() ?? "" : "";
        _authToken = root.TryGetProperty("authToken", out var token) ? token.GetString() ?? "" : "";
        _fromNumber = root.TryGetProperty("fromPhoneNumber", out var fn) ? fn.GetString() ?? "" : "";
    }

    public async Task<SmsSendResult> SendAsync(string toPhoneNumber, string message, CancellationToken ct)
    {
        try
        {
            Twilio.TwilioClient.Init(_accountSid, _authToken);
            await Twilio.Rest.Api.V2010.Account.MessageResource.CreateAsync(
                body: message,
                from: new Twilio.Types.PhoneNumber(_fromNumber),
                to: new Twilio.Types.PhoneNumber(toPhoneNumber));
            return new SmsSendResult(true, null);
        }
        catch (Exception ex)
        {
            return new SmsSendResult(false, ex.Message);
        }
    }
}
