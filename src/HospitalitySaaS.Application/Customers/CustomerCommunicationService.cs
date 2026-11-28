using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Customers;

public sealed record CustomerCommunicationRecipient(
    string SelectionId, string Source, string Name, string? Email, string? Phone,
    bool EmailMarketingOptIn, bool SmsMarketingOptIn);

public sealed record CustomerCampaignRequest(
    string Name, string Subject, string Body, IReadOnlyList<string>? Channels,
    IReadOnlyList<string>? RecipientIds);

public sealed record CustomerCampaignResult(bool Success, string? Error, Guid? CampaignId = null, int QueuedDeliveries = 0);

public class CustomerCommunicationService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public CustomerCommunicationService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<List<CustomerCommunicationRecipient>> ListRecipientsAsync(
        string? search, string? source, CancellationToken ct, int? limit = 500)
    {
        var term = search?.Trim().ToLowerInvariant();
        var sources = ParseSources(source);
        var recipients = new List<CustomerCommunicationRecipient>();

        if (sources.Contains("crm"))
        {
            var query = _db.Customers.AsNoTracking().AsQueryable();
            if (!string.IsNullOrEmpty(term))
                query = query.Where(c => c.FirstName.ToLower().Contains(term)
                    || c.LastName.ToLower().Contains(term)
                    || (c.Email != null && c.Email.ToLower().Contains(term))
                    || (c.Phone != null && c.Phone.Contains(term)));
            IQueryable<Customer> ordered = query.OrderBy(c => c.FirstName).ThenBy(c => c.LastName);
            if (limit.HasValue) ordered = ordered.Take(limit.Value);
            recipients.AddRange(await ordered.Select(c => new CustomerCommunicationRecipient(
                    "crm:" + c.Id, "Crm", c.FirstName + " " + c.LastName, c.Email, c.Phone,
                    c.EmailMarketingOptIn, c.SmsMarketingOptIn))
                .ToListAsync(ct));
        }

        if (sources.Contains("storefront"))
        {
            var query = _db.CustomerAccounts.AsNoTracking()
                .Where(a => a.IsActive && a.Status == CustomerAccountStatus.Approved);
            if (!string.IsNullOrEmpty(term))
                query = query.Where(a =>
                    ((a.FirstName ?? "") + " " + (a.LastName ?? "")).ToLower().Contains(term)
                    || (a.AdminName != null && a.AdminName.ToLower().Contains(term))
                    || a.Email.ToLower().Contains(term)
                    || (a.Phone != null && a.Phone.Contains(term)));
            IQueryable<CustomerAccount> ordered = query.OrderBy(a => a.Email);
            if (limit.HasValue) ordered = ordered.Take(limit.Value);
            recipients.AddRange(await ordered.Select(a => new CustomerCommunicationRecipient(
                    "storefront:" + a.Id, "Storefront",
                    a.FirstName != null ? a.FirstName + " " + (a.LastName ?? "") : a.AdminName ?? a.TeamName ?? a.Email,
                    a.Email, a.Phone, a.EmailMarketingOptIn, a.SmsMarketingOptIn))
                .ToListAsync(ct));
        }

        return recipients;
    }

    public async Task<CustomerCampaignResult> QueueCampaignAsync(
        CustomerCampaignRequest request, Guid? actorId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new(false, "No tenant resolved for this request.");
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120)
            return new(false, "Campaign name is required and must be 120 characters or fewer.");
        if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > 10000)
            return new(false, "Message body is required and must be 10,000 characters or fewer.");
        if (request.Channels is null)
            return new(false, "Select at least one channel.");

        var channels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var channel in request.Channels)
        {
            if (string.IsNullOrWhiteSpace(channel))
                return new(false, "One or more selected channels are invalid.");
            if (channel.Equals("Email", StringComparison.OrdinalIgnoreCase))
                channels.Add("Email");
            else if (channel.Equals("Sms", StringComparison.OrdinalIgnoreCase))
                channels.Add("Sms");
            else
                return new(false, $"Unsupported channel '{channel}'. Choose Email or Sms.");
        }
        if (channels.Count == 0)
            return new(false, "Select at least one channel.");
        if (channels.Contains("Email") && (string.IsNullOrWhiteSpace(request.Subject) || request.Subject.Length > 200))
            return new(false, "Email subject is required and must be 200 characters or fewer.");

        HashSet<string>? selected = null;
        if (request.RecipientIds is not null)
        {
            if (request.RecipientIds.Count == 0)
                return new(false, "Select at least one contact or choose all opted-in contacts.");
            selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in request.RecipientIds)
            {
                if (string.IsNullOrWhiteSpace(value))
                    return new(false, "One or more selected recipient IDs are invalid.");
                var separator = value.IndexOf(':');
                if (separator <= 0 || !Guid.TryParse(value[(separator + 1)..], out _)
                    || value[..separator] is not ("crm" or "storefront"))
                    return new(false, "One or more selected recipient IDs are invalid.");
                selected.Add(value);
            }
        }

        var recipients = await ListRecipientsAsync(null, "all", ct, limit: null);
        if (selected is not null)
            recipients = recipients.Where(r => selected.Contains(r.SelectionId)).ToList();

        var deliveryRows = new List<CustomerMessageDelivery>();
        var seenDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var recipient in recipients)
        {
            foreach (var channel in channels)
            {
                var optedIn = channel == "Email" ? recipient.EmailMarketingOptIn : recipient.SmsMarketingOptIn;
                var destination = channel == "Email" ? recipient.Email : recipient.Phone;
                if (!optedIn || string.IsNullOrWhiteSpace(destination))
                    continue;

                var storedDestination = destination.Trim();
                var normalizedDestination = channel == "Email"
                    ? storedDestination.ToLowerInvariant()
                    : new string(storedDestination.Where(char.IsDigit).ToArray());
                if (channel == "Email" && !System.Net.Mail.MailAddress.TryCreate(storedDestination, out _))
                    continue;
                if (channel == "Sms" && normalizedDestination.Length is < 7 or > 15)
                    continue;
                if (!seenDestinations.Add(channel + ":" + normalizedDestination))
                    continue;

                var separator = recipient.SelectionId.IndexOf(':');
                var recipientId = Guid.Parse(recipient.SelectionId[(separator + 1)..]);
                deliveryRows.Add(new CustomerMessageDelivery
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    Channel = channel,
                    RecipientType = recipient.Source,
                    RecipientId = recipientId,
                    RecipientName = recipient.Name,
                    Destination = storedDestination,
                    Status = "Pending",
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
        }

        if (deliveryRows.Count == 0)
            return new(false, "No selected contacts have explicit opt-in and a valid destination for the chosen channel(s).");

        var campaign = new CustomerMessageCampaign
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = request.Name.Trim(),
            Subject = channels.Contains("Email") ? request.Subject.Trim() : string.Empty,
            Body = request.Body.Trim(),
            Status = "Queued",
            CreatedByUserAccountId = actorId,
            CreatedAt = DateTimeOffset.UtcNow,
            Deliveries = deliveryRows
        };
        foreach (var delivery in deliveryRows)
            delivery.CampaignId = campaign.Id;

        _db.CustomerMessageCampaigns.Add(campaign);
        _db.PublishOutboxEvent(tenantId, "CustomerCommunication.CampaignQueued", new { CampaignId = campaign.Id });
        await _db.SaveChangesAsync(ct);

        return new(true, null, campaign.Id, deliveryRows.Count);
    }

    public async Task<List<object>> ListCampaignsAsync(CancellationToken ct)
    {
        var campaigns = await _db.CustomerMessageCampaigns.AsNoTracking()
            .OrderByDescending(c => c.CreatedAt)
            .Take(50)
            .Select(c => new { c.Id, c.Name, c.Status, c.CreatedAt, c.CompletedAt })
            .ToListAsync(ct);
        var ids = campaigns.Select(c => c.Id).ToList();
        var counts = await _db.CustomerMessageDeliveries.AsNoTracking()
            .Where(d => ids.Contains(d.CampaignId))
            .GroupBy(d => d.CampaignId)
            .Select(g => new
            {
                CampaignId = g.Key,
                Total = g.Count(),
                Sent = g.Count(d => d.Status == "Sent"),
                Failed = g.Count(d => d.Status == "Failed"),
                Pending = g.Count(d => d.Status == "Pending" || d.Status == "Sending")
            })
            .ToDictionaryAsync(c => c.CampaignId, ct);

        return campaigns.Select(c =>
        {
            counts.TryGetValue(c.Id, out var count);
            return (object)new
            {
                c.Id, c.Name, c.Status, c.CreatedAt, c.CompletedAt,
                RecipientCount = count?.Total ?? 0,
                SentCount = count?.Sent ?? 0,
                FailedCount = count?.Failed ?? 0,
                PendingCount = count?.Pending ?? 0
            };
        }).ToList();
    }

    private static HashSet<string> ParseSources(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Equals("all", StringComparison.OrdinalIgnoreCase))
            return new HashSet<string>(["crm", "storefront"], StringComparer.OrdinalIgnoreCase);
        return source.Equals("crm", StringComparison.OrdinalIgnoreCase)
            ? new HashSet<string>(["crm"], StringComparer.OrdinalIgnoreCase)
            : source.Equals("storefront", StringComparison.OrdinalIgnoreCase)
                ? new HashSet<string>(["storefront"], StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}
