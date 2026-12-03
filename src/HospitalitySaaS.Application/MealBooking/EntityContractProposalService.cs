using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.MealBooking;

public sealed record EntityContractProposalDto(
    Guid Id, Guid ContractEntityId,
    ContractMealPlanService.SaveContractMealPlanRequest Terms,
    string Status, string? ReviewNote,
    DateTimeOffset CreatedAt, DateTimeOffset? ReviewedAt);

public sealed record ReviewEntityContractProposalRequest(bool Approve, string? Note);

public sealed class EntityContractProposalService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly AppDbContext _db;
    private readonly ContractEntityService _entities;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public EntityContractProposalService(
        AppDbContext db,
        ContractEntityService entities,
        TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _entities = entities;
        _sessionInterceptor = sessionInterceptor;
    }

    public async Task<EntityContractProposalDto> SubmitAsync(
        Guid tenantId, Guid entityId,
        ContractMealPlanService.SaveContractMealPlanRequest terms,
        CancellationToken ct)
    {
        var entity = await _db.ContractEntities.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId
                && candidate.Id == entityId, ct)
            ?? throw new InvalidOperationException("Contract entity not found.");
        var validationError = Validate(terms, entity.EntityType, entity.Currency);
        if (validationError is not null)
            throw new InvalidOperationException(validationError);

        if (await _db.EntityContractProposals.AnyAsync(proposal =>
                proposal.TenantId == tenantId
                && proposal.ContractEntityId == entityId
                && proposal.Status == "PENDING", ct))
            throw new InvalidOperationException("A custom contract proposal is already awaiting tenant review.");

        var normalizedTerms = terms with { IsActive = true };
        var proposal = new EntityContractProposal
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContractEntityId = entityId,
            TermsJson = JsonSerializer.Serialize(normalizedTerms, JsonOptions),
            Status = "PENDING",
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.EntityContractProposals.Add(proposal);
        try
        {
            await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "idx_entity_contract_proposals_one_pending_per_entity"
            })
        {
            throw new InvalidOperationException(
                "A custom contract proposal is already awaiting tenant review.", exception);
        }
        return ToDto(proposal, normalizedTerms);
    }

    public async Task<IReadOnlyList<EntityContractProposalDto>> ListForTenantAsync(
        Guid tenantId, Guid entityId, CancellationToken ct)
    {
        var proposals = await _db.EntityContractProposals.AsNoTracking()
            .Where(proposal => proposal.TenantId == tenantId
                && proposal.ContractEntityId == entityId)
            .OrderByDescending(proposal => proposal.CreatedAt)
            .ToListAsync(ct);
        return proposals.Select(proposal => ToDto(proposal, Deserialize(proposal.TermsJson))).ToList();
    }

    public async Task<EntityContractProposalDto?> ReviewAsync(
        Guid tenantId, Guid entityId, Guid proposalId,
        ReviewEntityContractProposalRequest request, Guid? reviewerId, CancellationToken ct)
    {
        if (request.Note?.Length > 1000)
            throw new InvalidOperationException("Review notes cannot exceed 1000 characters.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var proposal = await _db.EntityContractProposals
            .FromSqlInterpolated($"""
                SELECT * FROM entity_contract_proposals
                WHERE tenant_id = {tenantId}
                  AND contract_entity_id = {entityId}
                  AND id = {proposalId}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(ct);
        if (proposal is null)
            return null;
        if (proposal.Status != "PENDING")
            throw new InvalidOperationException("This contract proposal has already been reviewed.");

        var terms = Deserialize(proposal.TermsJson);
        if (request.Approve)
        {
            var applied = await _entities.ApplyCustomTermsAsync(tenantId, entityId, terms, ct);
            if (applied is null)
                return null;
            proposal.Status = "APPROVED";
        }
        else
        {
            proposal.Status = "REJECTED";
        }

        proposal.ReviewNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        proposal.ReviewedByUserId = reviewerId;
        proposal.ReviewedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        await transaction.CommitAsync(ct);
        return ToDto(proposal, terms);
    }

    public static string? Validate(
        ContractMealPlanService.SaveContractMealPlanRequest terms,
        ContractEntityType entityType,
        string entityCurrency)
    {
        var validationError = ContractMealPlanService.Validate(terms);
        if (validationError is not null)
            return validationError;
        if (ContractMealPlanService.TryParseBillingMode(terms.BillingMode, out var proposedBillingMode)
            && proposedBillingMode == BillingMode.PayAsYouEat)
            return "Pay As You Eat settings can only be changed by the tenant.";
        if (!Enum.TryParse<ContractEntityType>(terms.EntityType, true, out var proposedEntityType)
            || proposedEntityType != entityType)
            return "A custom contract proposal must match this entity's type.";
        if (!string.Equals(terms.Currency.Trim(), entityCurrency, StringComparison.OrdinalIgnoreCase))
            return "Currency changes require tenant support and cannot be proposed here.";
        return null;
    }

    private static ContractMealPlanService.SaveContractMealPlanRequest Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ContractMealPlanService.SaveContractMealPlanRequest>(json, JsonOptions)
                ?? throw new InvalidOperationException("The saved contract proposal has no terms.");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("The saved contract proposal terms are invalid.", exception);
        }
    }

    private static EntityContractProposalDto ToDto(
        EntityContractProposal proposal,
        ContractMealPlanService.SaveContractMealPlanRequest terms) =>
        new(proposal.Id, proposal.ContractEntityId, terms, proposal.Status,
            proposal.ReviewNote, proposal.CreatedAt, proposal.ReviewedAt);
}
