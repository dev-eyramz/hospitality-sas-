using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

public sealed record EntityCreditTopUpRequest(
    decimal Amount, PaymentCollectionDetails? CollectionDetails);

public sealed record EntityCreditTopUpResult(
    Guid Id, string Status, string? ClientSecret, string? RedirectHtml, string? Error,
    bool AccountingPending = false, string? AccountingWarning = null);

public sealed record EntityCreditTopUpDto(
    Guid Id, decimal Amount, string Currency, string Status, string? FailureReason,
    DateTimeOffset CreatedAt, DateTimeOffset? SucceededAt, bool AccountingPending);

public sealed class EntityCreditTopUpService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly EntityAdminPortalService _portal;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly CreditLedgerService _ledger;
    private readonly PaymentAccountingService? _paymentAccountingService;

    public EntityCreditTopUpService(
        AppDbContext db,
        ITenantContext tenantContext,
        EntityAdminPortalService portal,
        IPaymentGatewayFactory gatewayFactory,
        CreditLedgerService ledger,
        PaymentAccountingService? paymentAccountingService = null)
    {
        _db = db;
        _tenantContext = tenantContext;
        _portal = portal;
        _gatewayFactory = gatewayFactory;
        _ledger = ledger;
        _paymentAccountingService = paymentAccountingService;
    }

    public async Task<IReadOnlyList<PaymentPartner>?> GetCollectionPartnersAsync(
        string linkToken, string sessionToken, CancellationToken ct)
    {
        var session = await _portal.AuthenticateAsync(linkToken, sessionToken, ct);
        if (session is null)
            return null;

        return await GetCollectionPartnersAsync(session.TenantId, ct);
    }

    public async Task<IReadOnlyList<PaymentPartner>?> GetCollectionPartnersForTenantAsync(
        Guid entityId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return null;
        var entityExists = await _db.ContractEntities.AsNoTracking().AnyAsync(entity =>
            entity.TenantId == tenantId
            && entity.Id == entityId
            && entity.Status == "ACTIVE"
            && (entity.BillingMode == BillingMode.Prepaid
                || entity.BillingMode == BillingMode.PayAsYouEat), ct);
        return entityExists ? await GetCollectionPartnersAsync(tenantId, ct) : null;
    }

    private async Task<IReadOnlyList<PaymentPartner>> GetCollectionPartnersAsync(
        Guid tenantId, CancellationToken ct)
    {
        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var partners = await gateway.GetPartnersAsync("GH0233", forPayout: false, ct);
        return partners.Where(partner =>
            partner.AccountType.Equals("momo", StringComparison.OrdinalIgnoreCase)
            || partner.AccountType.Equals("card", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<IReadOnlyList<EntityCreditTopUpDto>?> ListAsync(
        string linkToken, string sessionToken, CancellationToken ct)
    {
        var session = await _portal.AuthenticateAsync(linkToken, sessionToken, ct);
        if (session is null)
            return null;

        return await _db.EntityCreditTopUpPayments.AsNoTracking()
            .Where(payment => payment.TenantId == session.TenantId
                && payment.ContractEntityId == session.ContractEntityId)
            .OrderByDescending(payment => payment.CreatedAt)
            .Select(payment => new EntityCreditTopUpDto(
                payment.Id, payment.Amount, payment.Currency, payment.Status,
                payment.FailureReason, payment.CreatedAt, payment.SucceededAt,
                payment.Status == "SUCCEEDED" && _db.CreditLedger.Any(entry =>
                    entry.TenantId == payment.TenantId
                    && entry.ReferenceType == "CREDIT_TOP_UP_PAYMENT"
                    && entry.ReferenceId == payment.Id
                    && entry.JournalEntryId == null)))
            .ToListAsync(ct);
    }

    public async Task<EntityCreditTopUpResult> InitiateAsync(
        string linkToken, string sessionToken, EntityCreditTopUpRequest request, CancellationToken ct)
    {
        var session = await _portal.AuthenticateAsync(linkToken, sessionToken, ct);
        if (session is null)
            return new(Guid.Empty, "FAILED", null, null, "Verify your identity before starting a top-up.");
        var entity = await _db.ContractEntities.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.TenantId == session.TenantId
                && candidate.Id == session.ContractEntityId
                && candidate.Status == "ACTIVE", ct);
        if (entity is null)
            return new(Guid.Empty, "FAILED", null, null, "This entity dashboard is unavailable.");
        return await InitiateForEntityAsync(entity, request, ct);
    }

    public async Task<EntityCreditTopUpResult> InitiateForTenantAsync(
        Guid entityId, EntityCreditTopUpRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new(Guid.Empty, "FAILED", null, null, "Tenant context is required to start a top-up.");
        var entity = await _db.ContractEntities.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                && candidate.Id == entityId
                && candidate.Status == "ACTIVE", ct);
        if (entity is null)
            return new(Guid.Empty, "FAILED", null, null, "Contract entity not found.");
        return await InitiateForEntityAsync(entity, request, ct);
    }

    private async Task<EntityCreditTopUpResult> InitiateForEntityAsync(
        ContractEntity entity, EntityCreditTopUpRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0 || decimal.Round(request.Amount, 4) != request.Amount)
            return new(Guid.Empty, "FAILED", null, null, "Top-up amount must be positive and use no more than four decimal places.");
        if (entity.BillingMode is not (BillingMode.Prepaid or BillingMode.PayAsYouEat))
            return new(Guid.Empty, "FAILED", null, null, "Only prepaid or pay-as-you-eat contracts can collect meal payments.");
        if (request.CollectionDetails is null)
            return new(Guid.Empty, "FAILED", null, null, "Choose a card or mobile-money payment method.");
        if (_paymentAccountingService is not null)
        {
            var accountingError = await _paymentAccountingService.ValidateMealCreditTopUpSetupAsync(entity.Currency, ct);
            if (accountingError is not null)
                return new(Guid.Empty, "FAILED", null, null, accountingError);
        }

        var gateway = await _gatewayFactory.GetGatewayAsync(entity.TenantId, ct);
        var topUp = new EntityCreditTopUpPayment
        {
            Id = Guid.NewGuid(),
            TenantId = entity.TenantId,
            ContractEntityId = entity.Id,
            Provider = gateway.GetType().Name.Replace("PaymentGateway", string.Empty),
            Amount = request.Amount,
            Currency = entity.Currency,
            Status = "PENDING",
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.EntityCreditTopUpPayments.Add(topUp);
        await _db.SaveChangesAsync(ct);

        PaymentIntentResult intent;
        var partner = (await gateway.GetPartnersAsync("GH0233", forPayout: false, ct))
            .FirstOrDefault(item => item.Code == request.CollectionDetails.PartnerCode
                && (item.AccountType.Equals("momo", StringComparison.OrdinalIgnoreCase)
                    || item.AccountType.Equals("card", StringComparison.OrdinalIgnoreCase)));
        if (partner is null)
            return await FailAsync(topUp, "Choose an active card or mobile-money collection provider.", ct);

        var transactionId = topUp.Id.ToString("N");
        if (gateway is EganowPaymentGateway)
        {
            var details = request.CollectionDetails;
            intent = await gateway.CreatePaymentIntentAsync(
                topUp.Amount,
                topUp.Currency,
                topUp.TenantId,
                topUp.Id,
                new EganowCollectionDetails(
                    details.PartnerCode, details.AccountNumber, details.AccountName,
                    details.Narration, details.ExpiryDateMonth, details.ExpiryDateYear,
                    details.Cvv, transactionId, Email: details.Email),
                ct);
        }
        else
        {
            var details = request.CollectionDetails with { TransactionId = transactionId };
            intent = await gateway.CreatePaymentIntentAsync(
                topUp.Amount, topUp.Currency, topUp.TenantId, topUp.Id, details, ct);
        }

        if (!intent.Success || string.IsNullOrWhiteSpace(intent.ProviderPaymentIntentId))
            return await FailAsync(
                topUp, intent.Error ?? "The payment provider did not return a transaction reference.", ct);

        topUp.ProviderPaymentIntentId = intent.ProviderPaymentIntentId;
        var isSucceeded = string.Equals(intent.Status, "successful", StringComparison.OrdinalIgnoreCase);
        string? accountingWarning = null;
        if (isSucceeded)
        {
            var ledgerEntry = await _ledger.DepositVerifiedTopUpAsync(
                topUp.ContractEntityId, topUp.Id, topUp.Amount, topUp.Currency, ct);
            topUp.Status = "SUCCEEDED";
            topUp.SucceededAt = DateTimeOffset.UtcNow;
            if (_paymentAccountingService is not null)
            {
                var journal = await _paymentAccountingService.CreateMealCreditLedgerJournalAsync(ledgerEntry.Id, ct);
                if (!journal.Success)
                    accountingWarning = journal.Error;
            }
        }
        await _db.SaveChangesAsync(ct);

        var accountingPending = topUp.Status == "SUCCEEDED"
            && await _db.CreditLedger.AnyAsync(entry => entry.TenantId == topUp.TenantId
                && entry.ReferenceType == "CREDIT_TOP_UP_PAYMENT"
                && entry.ReferenceId == topUp.Id
                && entry.JournalEntryId == null, ct);
        return new(topUp.Id, topUp.Status, intent.ClientSecret, intent.RedirectHtml,
            topUp.FailureReason, accountingPending, accountingWarning);
    }

    public async Task<EntityCreditTopUpDto?> RefreshAsync(
        string linkToken, string sessionToken, Guid topUpId, CancellationToken ct)
    {
        var session = await _portal.AuthenticateAsync(linkToken, sessionToken, ct);
        if (session is null)
            return null;
        return await RefreshAsync(session.TenantId, session.ContractEntityId, topUpId, ct);
    }

    public async Task<EntityCreditTopUpDto?> RefreshForTenantAsync(
        Guid entityId, Guid topUpId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return null;
        return await RefreshAsync(tenantId, entityId, topUpId, ct);
    }

    private async Task<EntityCreditTopUpDto?> RefreshAsync(
        Guid tenantId, Guid entityId, Guid topUpId, CancellationToken ct)
    {
        var topUp = await _db.EntityCreditTopUpPayments.FirstOrDefaultAsync(payment =>
            payment.TenantId == tenantId
            && payment.ContractEntityId == entityId
            && payment.Id == topUpId, ct);
        if (topUp is null)
            return null;
        if (topUp.Status == "PENDING" && !string.IsNullOrWhiteSpace(topUp.ProviderPaymentIntentId))
        {
            var gateway = await ResolveGatewayAsync(tenantId, topUp.Provider, ct);
            var providerStatus = await gateway.CheckTransactionStatusAsync(topUp.ProviderPaymentIntentId, ct);
            if (providerStatus is not null && providerStatus.Status != PaymentCheckStatus.Pending)
                await ApplyVerifiedStatusAsync(
                    topUp.TenantId, topUp.Id, topUp.ProviderPaymentIntentId,
                    providerStatus.Status, providerStatus.FailureReason, ct);

            topUp = await _db.EntityCreditTopUpPayments.AsNoTracking()
                .FirstAsync(payment => payment.TenantId == tenantId && payment.Id == topUpId, ct);
        }
        return await ToDtoAsync(topUp, ct);
    }

    public async Task<bool> HandleWebhookAsync(PaymentWebhookEvent webhookEvent, CancellationToken ct)
    {
        var topUp = await _db.EntityCreditTopUpPayments.AsNoTracking()
            .FirstOrDefaultAsync(payment => payment.TenantId == webhookEvent.TenantId
                && payment.Id == webhookEvent.OrderId
                && payment.ProviderPaymentIntentId == webhookEvent.ProviderPaymentIntentId, ct);
        if (topUp is null)
            return false;
        if (webhookEvent.Type == WebhookEventType.Unknown)
            return true;

        await ApplyVerifiedStatusAsync(
            topUp.TenantId,
            topUp.Id,
            topUp.ProviderPaymentIntentId!,
            webhookEvent.Type == WebhookEventType.PaymentSucceeded
                ? PaymentCheckStatus.Succeeded
                : PaymentCheckStatus.Failed,
            webhookEvent.FailureReason,
            ct);
        return true;
    }

    public async Task<bool> TryHandlePluggableWebhookAsync(
        Guid tenantId, PaymentGatewayProvider provider,
        IPaymentGateway gateway, PaymentWebhookEvent webhookEvent, CancellationToken ct)
    {
        var providerName = provider.ToString();
        var topUp = await _db.EntityCreditTopUpPayments.AsNoTracking()
            .FirstOrDefaultAsync(payment => payment.TenantId == tenantId
                && payment.Provider == providerName
                && payment.ProviderPaymentIntentId == webhookEvent.ProviderPaymentIntentId, ct);
        if (topUp is null)
            return false;
        if (webhookEvent.Type == WebhookEventType.Unknown)
            return true;

        var status = await gateway.CheckTransactionStatusAsync(topUp.ProviderPaymentIntentId!, ct);
        if (status is null || status.Status == PaymentCheckStatus.Pending)
            return true;
        await ApplyVerifiedStatusAsync(
            topUp.TenantId, topUp.Id, topUp.ProviderPaymentIntentId!,
            status.Status, status.FailureReason ?? webhookEvent.FailureReason, ct);
        return true;
    }

    private async Task ApplyVerifiedStatusAsync(
        Guid tenantId, Guid topUpId, string providerReference,
        PaymentCheckStatus status, string? failureReason, CancellationToken ct)
    {
        var topUp = await _db.EntityCreditTopUpPayments.FirstOrDefaultAsync(payment =>
            payment.TenantId == tenantId && payment.Id == topUpId
            && payment.ProviderPaymentIntentId == providerReference, ct);
        if (topUp is null || topUp.Status != "PENDING")
            return;

        if (status == PaymentCheckStatus.Succeeded)
        {
            var ledgerEntry = await _ledger.DepositVerifiedTopUpAsync(
                topUp.ContractEntityId, topUp.Id, topUp.Amount, topUp.Currency, ct);
            topUp.Status = "SUCCEEDED";
            topUp.SucceededAt = DateTimeOffset.UtcNow;
            topUp.FailureReason = null;
            if (_paymentAccountingService is not null)
                await _paymentAccountingService.CreateMealCreditLedgerJournalAsync(ledgerEntry.Id, ct);
        }
        else if (status == PaymentCheckStatus.Failed)
        {
            topUp.Status = "FAILED";
            topUp.FailureReason = failureReason;
        }
        await _db.SaveChangesAsync(ct);
    }

    private async Task<IPaymentGateway> ResolveGatewayAsync(
        Guid tenantId, string providerName, CancellationToken ct)
    {
        if (Enum.TryParse<PaymentGatewayProvider>(providerName, true, out var provider))
            return await _gatewayFactory.GetPluggableGatewayAsync(tenantId, provider, ct)
                ?? throw new InvalidOperationException($"The configured {provider} collection provider is unavailable.");
        return await _gatewayFactory.GetGatewayAsync(tenantId, ct);
    }

    private async Task<EntityCreditTopUpResult> FailAsync(
        EntityCreditTopUpPayment topUp, string error, CancellationToken ct)
    {
        topUp.Status = "FAILED";
        topUp.FailureReason = error;
        await _db.SaveChangesAsync(ct);
        return new(topUp.Id, topUp.Status, null, null, error);
    }

    private async Task<EntityCreditTopUpDto> ToDtoAsync(EntityCreditTopUpPayment payment, CancellationToken ct) => new(
        payment.Id, payment.Amount, payment.Currency, payment.Status,
        payment.FailureReason, payment.CreatedAt, payment.SucceededAt,
        payment.Status == "SUCCEEDED" && await _db.CreditLedger.AnyAsync(entry =>
            entry.TenantId == payment.TenantId
            && entry.ReferenceType == "CREDIT_TOP_UP_PAYMENT"
            && entry.ReferenceId == payment.Id
            && entry.JournalEntryId == null, ct));
}
