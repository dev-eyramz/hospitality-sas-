using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

public class CustomerCampaignOutboxEventSender : IOutboxEventSender
{
    private readonly OutboxDbContext _db;
    private readonly IBackgroundEmailSenderResolver _emailResolver;
    private readonly IBackgroundSmsSenderResolver _smsResolver;
    private readonly ILogger<CustomerCampaignOutboxEventSender> _logger;

    public CustomerCampaignOutboxEventSender(
        OutboxDbContext db,
        IBackgroundEmailSenderResolver emailResolver,
        IBackgroundSmsSenderResolver smsResolver,
        ILogger<CustomerCampaignOutboxEventSender> logger)
    {
        _db = db;
        _emailResolver = emailResolver;
        _smsResolver = smsResolver;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        if (evt.EventType != "CustomerCommunication.CampaignQueued")
            return;

        using var payload = JsonDocument.Parse(evt.Payload);
        if (!payload.RootElement.TryGetProperty("CampaignId", out var campaignIdElement)
            || !campaignIdElement.TryGetGuid(out var campaignId))
            throw new InvalidOperationException("Customer campaign outbox event has no valid CampaignId.");

        var campaign = await _db.CustomerMessageCampaigns
            .FirstOrDefaultAsync(c => c.TenantId == evt.TenantId && c.Id == campaignId, ct);
        if (campaign is null || campaign.Status is "Completed" or "PartiallyFailed" or "Failed")
            return;

        campaign.Status = "Processing";
        await _db.SaveChangesAsync(ct);

        var deliveries = await _db.CustomerMessageDeliveries
            .Where(d => d.TenantId == evt.TenantId && d.CampaignId == campaignId
                && (d.Status == "Pending" || d.Status == "Sending"))
            .OrderBy(d => d.CreatedAt)
            .ToListAsync(ct);
        foreach (var delivery in deliveries)
        {
            delivery.Status = "Sending";
            delivery.AttemptCount++;
            delivery.LastError = null;
            await _db.SaveChangesAsync(ct);

            try
            {
                var consentIsCurrent = await HasCurrentConsentAsync(delivery, evt.TenantId, ct);
                var success = consentIsCurrent && await SendDeliveryAsync(campaign, delivery, evt.TenantId, ct);
                if (success)
                {
                    delivery.Status = "Sent";
                    delivery.SentAt = DateTimeOffset.UtcNow;
                }
                else
                {
                    delivery.Status = "Failed";
                    delivery.LastError = consentIsCurrent
                        ? "The configured provider did not accept the message."
                        : "Consent was withdrawn or contact details changed before delivery.";
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                delivery.Status = "Failed";
                delivery.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                _logger.LogError(ex, "Customer campaign delivery failed for campaign {CampaignId}, channel {Channel}.",
                    campaignId, delivery.Channel);
            }

            await _db.SaveChangesAsync(ct);
        }

        var remaining = await _db.CustomerMessageDeliveries
            .CountAsync(d => d.TenantId == evt.TenantId && d.CampaignId == campaignId
                && (d.Status == "Pending" || d.Status == "Sending"), ct);
        if (remaining > 0)
            throw new InvalidOperationException($"Customer campaign {campaignId} still has {remaining} incomplete deliveries.");

        var failed = await _db.CustomerMessageDeliveries
            .CountAsync(d => d.TenantId == evt.TenantId && d.CampaignId == campaignId && d.Status == "Failed", ct);
        var sent = await _db.CustomerMessageDeliveries
            .CountAsync(d => d.TenantId == evt.TenantId && d.CampaignId == campaignId && d.Status == "Sent", ct);
        campaign.Status = failed == 0 ? "Completed" : sent == 0 ? "Failed" : "PartiallyFailed";
        campaign.CompletedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<bool> HasCurrentConsentAsync(
        CustomerMessageDelivery delivery, Guid tenantId, CancellationToken ct)
    {
        var consentQuery = delivery.RecipientType == "Crm"
            ? _db.CustomerMessageContactStates.FromSqlInterpolated($"""
                SELECT id, tenant_id, email, phone, email_marketing_opt_in, sms_marketing_opt_in,
                       TRUE AS is_active, 'Approved'::text AS status
                FROM customers
                WHERE id = {delivery.RecipientId} AND tenant_id = {tenantId}
                """)
            : _db.CustomerMessageContactStates.FromSqlInterpolated($"""
                SELECT id, tenant_id, email, phone, email_marketing_opt_in, sms_marketing_opt_in,
                       is_active, status
                FROM customer_accounts
                WHERE id = {delivery.RecipientId} AND tenant_id = {tenantId}
                """);
        var current = await consentQuery.AsNoTracking().FirstOrDefaultAsync(ct);
        if (current is null || !current.IsActive || current.Status != "Approved")
            return false;

        var optedIn = delivery.Channel == "Email"
            ? current.EmailMarketingOptIn
            : current.SmsMarketingOptIn;
        var currentDestination = delivery.Channel == "Email" ? current.Email : current.Phone;
        if (!optedIn || string.IsNullOrWhiteSpace(currentDestination))
            return false;

        var normalizedCurrent = delivery.Channel == "Email"
            ? currentDestination.Trim().ToLowerInvariant()
            : new string(currentDestination.Where(char.IsDigit).ToArray());
        var normalizedQueued = delivery.Channel == "Email"
            ? delivery.Destination.Trim().ToLowerInvariant()
            : new string(delivery.Destination.Where(char.IsDigit).ToArray());
        return normalizedCurrent == normalizedQueued;
    }

    private async Task<bool> SendDeliveryAsync(
        CustomerMessageCampaign campaign, CustomerMessageDelivery delivery,
        Guid tenantId, CancellationToken ct)
    {
        if (delivery.Channel == "Email")
        {
            var sender = await _emailResolver.GetSenderAsync(tenantId, ct);
            var result = await sender.SendAsync(delivery.Destination, campaign.Subject, campaign.Body, ct);
            if (!result.Success)
                _logger.LogWarning("Customer campaign email provider failed for campaign {CampaignId}: {Error}",
                    campaign.Id, result.Error);
            return result.Success;
        }

        var smsSender = await _smsResolver.GetSenderAsync(tenantId, ct);
        var smsResult = await smsSender.SendAsync(delivery.Destination, campaign.Body, ct);
        if (!smsResult.Success)
            _logger.LogWarning("Customer campaign SMS provider failed for campaign {CampaignId}: {Error}",
                campaign.Id, smsResult.Error);
        return smsResult.Success;
    }
}
