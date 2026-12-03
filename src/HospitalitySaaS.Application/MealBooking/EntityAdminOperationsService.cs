using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

public sealed record EntityAdminContractDto(
    Guid? ContractMealPlanId, string? ContractMealPlanName,
    string EntityType, string BillingMode, string Currency,
    decimal CreditLimit, decimal AllowanceAmount, string? AllowancePeriod,
    bool AllowExcessCopay, int CutoffHoursBefore,
    int? MealTimesPerWeek, int? MealTimesPerMonth, string ActiveDays);

public sealed record CreateOrderingLinkRequest(
    string? Name, DateTimeOffset ValidFrom, DateTimeOffset ValidTo,
    string? TargetShift = null, string? AllowedMealTypes = null);

public sealed class EntityAdminOperationsService
{
    private readonly AppDbContext _db;
    private readonly EntityAdminPortalService _portal;
    private readonly ContractMealPlanService _plans;
    private readonly ContractEntityService _entities;
    private readonly EntityMemberService _members;
    private readonly MealOrderService _orders;
    private readonly AccessLinkService _links;
    private readonly CreditLedgerService _ledger;
    private readonly EntityContractProposalService _contractProposals;

    public EntityAdminOperationsService(
        AppDbContext db,
        EntityAdminPortalService portal,
        ContractMealPlanService plans,
        ContractEntityService entities,
        EntityMemberService members,
        MealOrderService orders,
        AccessLinkService links,
        CreditLedgerService ledger,
        EntityContractProposalService contractProposals)
    {
        _db = db;
        _portal = portal;
        _plans = plans;
        _entities = entities;
        _members = members;
        _orders = orders;
        _links = links;
        _ledger = ledger;
        _contractProposals = contractProposals;
    }

    public async Task<IReadOnlyList<ContractMealPlanService.ContractMealPlanDto>?> ListPlansAsync(
        string token, string sessionToken, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;

        var entityType = await _db.ContractEntities.AsNoTracking()
            .Where(entity => entity.TenantId == session.TenantId && entity.Id == session.ContractEntityId)
            .Select(entity => entity.EntityType)
            .FirstOrDefaultAsync(ct);
        var plans = await _plans.ListAsync(session.TenantId, ct);
        return plans.Where(plan => plan.IsActive
            && !string.Equals(plan.BillingMode, "PAY_AS_YOU_EAT", StringComparison.OrdinalIgnoreCase)
            && string.Equals(plan.EntityType, entityType.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<EntityAdminContractDto?> ApplyPlanAsync(
        string token, string sessionToken, Guid planId, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;
        var entity = await _entities.ApplyPlanAsync(session.TenantId, session.ContractEntityId, planId, ct);
        return entity is null ? null : ToAdminContract(entity);
    }

    public async Task<EntityContractProposalDto?> SubmitCustomContractProposalAsync(
        string token, string sessionToken,
        ContractMealPlanService.SaveContractMealPlanRequest terms, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        return session is null
            ? null
            : await _contractProposals.SubmitAsync(
                session.TenantId, session.ContractEntityId, terms, ct);
    }

    public async Task<IReadOnlyList<EntityContractProposalDto>?> ListContractProposalsAsync(
        string token, string sessionToken, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        return session is null
            ? null
            : await _contractProposals.ListForTenantAsync(
                session.TenantId, session.ContractEntityId, ct);
    }

    public async Task<EntityAdminContractDto?> GetContractAsync(
        string token, string sessionToken, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;
        var entity = await _entities.GetAsync(session.TenantId, session.ContractEntityId, ct);
        return entity is null ? null : ToAdminContract(entity);
    }

    public async Task<IReadOnlyList<EntityMemberService.MemberDto>?> ListMembersAsync(
        string token, string sessionToken, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        return session is null ? null : await _members.ListAsync(session.ContractEntityId, ct);
    }

    public async Task<EntityMemberService.MemberDto?> CreateMemberAsync(
        string token, string sessionToken, EntityMemberService.CreateMemberRequest request, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;
        return await _members.CreateAsync(session.ContractEntityId, request, ct);
    }

    public async Task<EntityMemberService.MemberDto?> UpdateMemberAsync(
        string token, string sessionToken, Guid memberId,
        EntityMemberService.UpdateMemberRequest request, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null || !await MemberBelongsToEntityAsync(session, memberId, ct))
            return null;
        return await _members.UpdateAsync(memberId, request, ct);
    }

    public async Task<bool?> DeleteMemberAsync(
        string token, string sessionToken, Guid memberId, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;
        if (!await MemberBelongsToEntityAsync(session, memberId, ct))
            return false;
        return await _members.DeleteAsync(memberId, ct);
    }

    public async Task<IReadOnlyList<MealOrderService.MealOrderDto>?> ListOrdersAsync(
        string token, string sessionToken, DateOnly? date, string? status, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        return session is null
            ? null
            : await _orders.ListOrdersAsync(session.ContractEntityId, date, status, ct);
    }

    public async Task<bool?> CancelOrderAsync(
        string token, string sessionToken, Guid orderId, string? reason, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;
        var orderBelongsToEntity = await _db.MealOrders.AsNoTracking()
            .AnyAsync(order => order.TenantId == session.TenantId
                && order.ContractEntityId == session.ContractEntityId
                && order.Id == orderId, ct);
        return orderBelongsToEntity && await _orders.CancelOrderAsync(orderId, reason, ct);
    }

    public async Task<IReadOnlyList<AccessLinkService.AccessLinkDto>?> ListOrderingLinksAsync(
        string token, string sessionToken, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        return session is null ? null : await _links.ListLinksAsync(session.ContractEntityId, ct);
    }

    public async Task<AccessLinkService.AccessLinkDto?> CreateOrderingLinkAsync(
        string token, string sessionToken, CreateOrderingLinkRequest request, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;
        return await _links.CreateLinkAsync(session.ContractEntityId,
            new AccessLinkService.CreateLinkRequest(
                request.Name, request.ValidFrom, request.ValidTo, null,
                request.TargetShift, request.AllowedMealTypes), ct);
    }

    public async Task<bool?> DeactivateOrderingLinkAsync(
        string token, string sessionToken, Guid linkId, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        if (session is null)
            return null;
        var linkBelongsToEntity = await _db.EntityAccessLinks.AsNoTracking()
            .AnyAsync(link => link.TenantId == session.TenantId
                && link.ContractEntityId == session.ContractEntityId
                && link.Id == linkId, ct);
        return linkBelongsToEntity && await _links.DeactivateLinkAsync(linkId, ct);
    }

    public async Task<IReadOnlyList<CreditLedgerService.LedgerEntryDto>?> ListLedgerAsync(
        string token, string sessionToken, CancellationToken ct)
    {
        var session = await AuthenticateAsync(token, sessionToken, ct);
        return session is null ? null : await _ledger.ListEntriesAsync(session.ContractEntityId, ct: ct);
    }

    private Task<EntityAdminSession?> AuthenticateAsync(
        string token, string sessionToken, CancellationToken ct) =>
        _portal.AuthenticateAsync(token, sessionToken, ct);

    private static EntityAdminContractDto ToAdminContract(ContractEntityService.ContractEntityDto entity) =>
        new(
            entity.ContractMealPlanId, entity.ContractMealPlanName,
            entity.EntityType,
            entity.BillingMode == "PREPAID" ? "Prepaid"
                : entity.BillingMode == "POSTPAID" ? "Postpaid" : "PayAsYouEat",
            entity.Currency,
            entity.CreditLimit, entity.AllowanceAmount, entity.AllowancePeriod,
            entity.AllowExcessCopay, entity.CutoffHoursBefore,
            entity.MealTimesPerWeek, entity.MealTimesPerMonth, entity.ActiveDays);

    private async Task<bool> MemberBelongsToEntityAsync(
        EntityAdminSession session, Guid memberId, CancellationToken ct) =>
        await _db.EntityMembers.AsNoTracking()
            .AnyAsync(member => member.TenantId == session.TenantId
                && member.ContractEntityId == session.ContractEntityId
                && member.Id == memberId, ct);
}
