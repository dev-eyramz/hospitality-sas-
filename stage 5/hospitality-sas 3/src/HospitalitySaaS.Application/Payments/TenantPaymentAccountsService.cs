using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payments;

/// <summary>
/// Manages tenant payment accounts (Collection + Payout) and internal
/// transfers between them. Eganow uses two separate accounts:
///   - Collection Account: where incoming payments (Card + MOMO) land
///   - Payout Account: where outgoing payments (MOMO + Bank) are debited
/// Before a payout/refund can succeed, funds must be internally
/// transferred from Collection to Payout.
/// </summary>
public class TenantPaymentAccountsService
{
    private readonly AppDbContext _db;
    private readonly IPaymentGatewayFactory _gatewayFactory;

    public TenantPaymentAccountsService(AppDbContext db, IPaymentGatewayFactory gatewayFactory)
    {
        _db = db;
        _gatewayFactory = gatewayFactory;
    }

    // DTOs
    public record PaymentAccountDto(
        Guid Id,
        Guid TenantId,
        string Provider,
        string? CollectionAccountId,
        decimal CollectionBalance,
        string CollectionCurrency,
        string? PayoutAccountId,
        decimal PayoutBalance,
        string PayoutCurrency,
        DateTimeOffset? LastSyncedAt
    );

    public record TransferDto(
        Guid Id,
        decimal Amount,
        string Currency,
        string FromAccountType,
        string ToAccountType,
        string? ProviderReference,
        string Status,
        string? FailureReason,
        string InitiatedBy,
        DateTimeOffset CreatedAt,
        DateTimeOffset? CompletedAt
    );

    public record TransferRequest(decimal Amount, string FromAccountType = "collection", string ToAccountType = "payout");
    public record TransferResult(bool Success, string? Error, TransferDto? Transfer);

    /// <summary>
    /// Gets the tenant's payment accounts (Collection + Payout) with
    /// balances synced from the provider.
    /// </summary>
    public async Task<PaymentAccountDto?> GetAccountAsync(Guid tenantId, CancellationToken ct)
    {
        var account = await _db.TenantPaymentAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

        return account is null ? null : ToDto(account);
    }

    /// <summary>
    /// Syncs the tenant's account balances from the provider and
    /// returns the updated account. Creates the account record if
    /// it doesn't exist yet.
    /// </summary>
    public async Task<PaymentAccountDto?> SyncBalancesAsync(Guid tenantId, CancellationToken ct)
    {
        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var balances = await gateway.GetAccountBalancesAsync(ct);

        if (balances is null)
            return null;

        var account = await _db.TenantPaymentAccounts
            .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

        if (account is null)
        {
            account = new TenantPaymentAccount
            {
                TenantId = tenantId,
                Provider = "eganow",
                CollectionAccountId = balances.CollectionAccountId,
                CollectionBalance = balances.CollectionBalance,
                CollectionCurrency = balances.CollectionCurrency,
                PayoutAccountId = balances.PayoutAccountId,
                PayoutBalance = balances.PayoutBalance,
                PayoutCurrency = balances.PayoutCurrency,
                LastSyncedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _db.TenantPaymentAccounts.Add(account);
        }
        else
        {
            account.CollectionAccountId = balances.CollectionAccountId;
            account.CollectionBalance = balances.CollectionBalance;
            account.CollectionCurrency = balances.CollectionCurrency;
            account.PayoutAccountId = balances.PayoutAccountId;
            account.PayoutBalance = balances.PayoutBalance;
            account.PayoutCurrency = balances.PayoutCurrency;
            account.LastSyncedAt = DateTimeOffset.UtcNow;
            account.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        return ToDto(account);
    }

    /// <summary>
    /// Transfers funds internally from Collection to Payout account.
    /// Required before payouts/refunds can succeed.
    /// </summary>
    public async Task<TransferResult> InternalTransferAsync(Guid tenantId, TransferRequest request, string initiatedBy, CancellationToken ct)
    {
        if (request.Amount <= 0)
            return new TransferResult(false, "Amount must be greater than zero.", null);

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var result = await gateway.InternalTransferAsync(request.Amount, request.FromAccountType, request.ToAccountType, ct);

        var transfer = new TenantAccountTransfer
        {
            TenantId = tenantId,
            Amount = request.Amount,
            Currency = "GHS",
            FromAccountType = request.FromAccountType,
            ToAccountType = request.ToAccountType,
            ProviderReference = result.ProviderReference,
            Status = result.Success ? "completed" : "failed",
            FailureReason = result.Error,
            InitiatedBy = initiatedBy,
            CreatedAt = DateTimeOffset.UtcNow,
            CompletedAt = result.Success ? DateTimeOffset.UtcNow : null,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.TenantAccountTransfers.Add(transfer);

        // Update local balances if transfer succeeded
        if (result.Success)
        {
            var account = await _db.TenantPaymentAccounts
                .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

            if (account is not null)
            {
                if (request.FromAccountType == "collection")
                    account.CollectionBalance -= request.Amount;
                else if (request.FromAccountType == "payout")
                    account.PayoutBalance -= request.Amount;

                if (request.ToAccountType == "collection")
                    account.CollectionBalance += request.Amount;
                else if (request.ToAccountType == "payout")
                    account.PayoutBalance += request.Amount;

                account.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }

        await _db.SaveChangesAsync(ct);
        return new TransferResult(result.Success, result.Error, ToTransferDto(transfer));
    }

    /// <summary>
    /// Lists the tenant's transfer history.
    /// </summary>
    public async Task<List<TransferDto>> ListTransfersAsync(Guid tenantId, int limit = 50, CancellationToken ct = default)
    {
        var transfers = await _db.TenantAccountTransfers
            .AsNoTracking()
            .Where(t => t.TenantId == tenantId)
            .OrderByDescending(t => t.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);

        return transfers.Select(ToTransferDto).ToList();
    }

    /// <summary>
    /// Checks if the tenant has sufficient balance in the Payout
    /// account for a refund/payout. Returns an error message if not.
    /// </summary>
    public async Task<string?> ValidatePayoutBalanceAsync(Guid tenantId, decimal amount, CancellationToken ct)
    {
        var account = await _db.TenantPaymentAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

        if (account is null)
            return "No payment account configured. Please sync balances first.";

        if (account.PayoutBalance < amount)
            return $"Insufficient payout balance. Required: {amount}, Available: {account.PayoutBalance}. Transfer funds from Collection to Payout first.";

        return null;
    }

    private static PaymentAccountDto ToDto(TenantPaymentAccount a) => new(
        a.Id, a.TenantId, a.Provider,
        a.CollectionAccountId, a.CollectionBalance, a.CollectionCurrency,
        a.PayoutAccountId, a.PayoutBalance, a.PayoutCurrency,
        a.LastSyncedAt
    );

    private static TransferDto ToTransferDto(TenantAccountTransfer t) => new(
        t.Id, t.Amount, t.Currency, t.FromAccountType, t.ToAccountType,
        t.ProviderReference, t.Status, t.FailureReason, t.InitiatedBy,
        t.CreatedAt, t.CompletedAt
    );
}
