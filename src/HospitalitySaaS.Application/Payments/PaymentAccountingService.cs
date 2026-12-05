using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payments;

public sealed record PaymentAccountMappingDto(
    Guid Id,
    Guid CollectionAssetAccountId,
    Guid CollectionCounterAccountId,
    Guid PayoutAssetAccountId,
    Guid PayoutCounterAccountId,
    Guid RefundAccountId,
    Guid ProviderFeeExpenseAccountId,
    Guid? SalesRevenueAccountId,
    Guid? SalesTaxLiabilityAccountId,
    Guid? TipsPayableAccountId,
    Guid? SalesDiscountAccountId,
    Guid? InventoryAssetAccountId,
    Guid? CostOfGoodsSoldAccountId,
    Guid? CashTenderAccountId,
    Guid? BankTenderAccountId,
    Guid? ReservationDepositLiabilityAccountId,
    Guid? GiftCardLiabilityAccountId,
    DateTimeOffset UpdatedAt);

public sealed record UpdatePaymentAccountMappingRequest(
    Guid CollectionAssetAccountId,
    Guid CollectionCounterAccountId,
    Guid PayoutAssetAccountId,
    Guid PayoutCounterAccountId,
    Guid RefundAccountId,
    Guid ProviderFeeExpenseAccountId,
    Guid? SalesRevenueAccountId = null,
    Guid? SalesTaxLiabilityAccountId = null,
    Guid? TipsPayableAccountId = null,
    Guid? SalesDiscountAccountId = null,
    Guid? InventoryAssetAccountId = null,
    Guid? CostOfGoodsSoldAccountId = null,
    Guid? CashTenderAccountId = null,
    Guid? BankTenderAccountId = null,
    Guid? ReservationDepositLiabilityAccountId = null,
    Guid? GiftCardLiabilityAccountId = null);

public sealed record MealBookingAccountingMappingDto(
    Guid? CollectionAccountId,
    Guid? PrepaidLiabilityAccountId,
    Guid? ReceivableAccountId,
    Guid? MealRevenueAccountId,
    DateTimeOffset? UpdatedAt);

public sealed record UpdateMealBookingAccountingMappingRequest(
    Guid? CollectionAccountId,
    Guid? PrepaidLiabilityAccountId,
    Guid? ReceivableAccountId,
    Guid? MealRevenueAccountId);

public sealed record PaymentAccountingReconciliationResult(
    int JournalsCreated,
    IReadOnlyList<string> Errors);

public sealed class PaymentAccountingService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly FinanceService _financeService;

    public PaymentAccountingService(
        AppDbContext db,
        ITenantContext tenantContext,
        FinanceService financeService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _financeService = financeService;
    }

    public async Task<PaymentAccountMappingDto?> GetMappingAsync(CancellationToken ct)
    {
        var mapping = await _db.TenantPaymentAccountMappings.AsNoTracking().FirstOrDefaultAsync(ct);
        return mapping is null ? null : ToDto(mapping);
    }

    public async Task<(bool Success, string? Error, PaymentAccountMappingDto? Mapping)> UpdateMappingAsync(
        UpdatePaymentAccountMappingRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return (false, "No tenant resolved for this request.", null);

        (Guid Id, Func<ChartOfAccount, bool> IsValid)[] requirements =
        {
            (Id: request.CollectionAssetAccountId, IsValid: (ChartOfAccount account) => account.AccountType == "Asset" && account.NormalBalance == "Debit"),
            (Id: request.CollectionCounterAccountId, IsValid: (ChartOfAccount account) =>
                account.AccountType == "Asset" && account.NormalBalance == "Debit"
                || (account.AccountType is "Liability" or "Revenue") && account.NormalBalance == "Credit"),
            (Id: request.PayoutAssetAccountId, IsValid: (ChartOfAccount account) => account.AccountType == "Asset" && account.NormalBalance == "Debit"),
            (Id: request.PayoutCounterAccountId, IsValid: (ChartOfAccount account) =>
                account.AccountType == "Expense" && account.NormalBalance == "Debit"
                || (account.AccountType == "Liability" && account.NormalBalance == "Credit")),
            (Id: request.RefundAccountId, IsValid: (ChartOfAccount account) =>
                account.AccountType == "Expense" && account.NormalBalance == "Debit"
                || account.AccountType == "Revenue" && account.NormalBalance == "Credit"),
            (Id: request.ProviderFeeExpenseAccountId, IsValid: (ChartOfAccount account) => account.AccountType == "Expense" && account.NormalBalance == "Debit")
        };
        (Guid? Id, Func<ChartOfAccount, bool> IsValid)[] orderRequirements =
        {
            (request.SalesRevenueAccountId, account => account.AccountType == "Revenue" && account.NormalBalance == "Credit"),
            (request.SalesTaxLiabilityAccountId, account => account.AccountType == "Liability" && account.NormalBalance == "Credit"),
            (request.TipsPayableAccountId, account => account.AccountType == "Liability" && account.NormalBalance == "Credit"),
            (request.SalesDiscountAccountId, account => account.AccountType == "Revenue" && account.NormalBalance == "Credit"),
            (request.InventoryAssetAccountId, account => account.AccountType == "Asset" && account.NormalBalance == "Debit"),
            (request.CostOfGoodsSoldAccountId, account => account.AccountType == "Expense" && account.NormalBalance == "Debit"),
            (request.CashTenderAccountId, account => account.AccountType == "Asset" && account.NormalBalance == "Debit"),
            (request.BankTenderAccountId, account => account.AccountType == "Asset" && account.NormalBalance == "Debit"),
            (request.ReservationDepositLiabilityAccountId, account => account.AccountType == "Liability" && account.NormalBalance == "Credit"),
            (request.GiftCardLiabilityAccountId, account => account.AccountType == "Liability" && account.NormalBalance == "Credit")
        };
        if (requirements.Any(item => item.Id == Guid.Empty)
            || request.CollectionAssetAccountId == request.PayoutAssetAccountId)
            return (false, "Select distinct Collection and Payout asset accounts and complete every transaction mapping.", null);
        if (orderRequirements.Any(item => item.Id == Guid.Empty))
            return (false, "Order finance mappings cannot contain empty account IDs.", null);

        var accountIds = requirements.Select(item => item.Id)
            .Concat(orderRequirements.Where(item => item.Id.HasValue).Select(item => item.Id!.Value))
            .Distinct().ToList();
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => accountIds.Contains(account.Id) && account.IsActive && account.VenueId == null)
            .ToDictionaryAsync(account => account.Id, ct);
        if (requirements.Any(requirement => !accounts.TryGetValue(requirement.Id, out var account)
                || !requirement.IsValid(account))
            || orderRequirements.Any(requirement => requirement.Id is Guid id
                && (!accounts.TryGetValue(id, out var account) || !requirement.IsValid(account))))
            return (false, "Mappings must use active tenant-wide chart accounts with the required account types and normal balances.", null);

        var mapping = await _db.TenantPaymentAccountMappings.FirstOrDefaultAsync(ct);
        if (mapping is null)
        {
            mapping = new TenantPaymentAccountMapping { TenantId = tenantId };
            _db.TenantPaymentAccountMappings.Add(mapping);
        }

        mapping.CollectionAssetAccountId = request.CollectionAssetAccountId;
        mapping.CollectionCounterAccountId = request.CollectionCounterAccountId;
        mapping.PayoutAssetAccountId = request.PayoutAssetAccountId;
        mapping.PayoutCounterAccountId = request.PayoutCounterAccountId;
        mapping.RefundAccountId = request.RefundAccountId;
        mapping.ProviderFeeExpenseAccountId = request.ProviderFeeExpenseAccountId;
        mapping.SalesRevenueAccountId = request.SalesRevenueAccountId;
        mapping.SalesTaxLiabilityAccountId = request.SalesTaxLiabilityAccountId;
        mapping.TipsPayableAccountId = request.TipsPayableAccountId;
        mapping.SalesDiscountAccountId = request.SalesDiscountAccountId;
        mapping.InventoryAssetAccountId = request.InventoryAssetAccountId;
        mapping.CostOfGoodsSoldAccountId = request.CostOfGoodsSoldAccountId;
        mapping.CashTenderAccountId = request.CashTenderAccountId;
        mapping.BankTenderAccountId = request.BankTenderAccountId;
        mapping.ReservationDepositLiabilityAccountId = request.ReservationDepositLiabilityAccountId;
        mapping.GiftCardLiabilityAccountId = request.GiftCardLiabilityAccountId;
        mapping.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null, ToDto(mapping));
    }

    public async Task<MealBookingAccountingMappingDto> GetMealBookingMappingAsync(CancellationToken ct)
    {
        var settings = await _db.MealBookingFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        return settings is null
            ? new MealBookingAccountingMappingDto(null, null, null, null, null)
            : new MealBookingAccountingMappingDto(
                settings.CollectionAccountId,
                settings.PrepaidLiabilityAccountId,
                settings.ReceivableAccountId,
                settings.MealRevenueAccountId,
                settings.UpdatedAt);
    }

    public async Task<(bool Success, string? Error, MealBookingAccountingMappingDto? Mapping)> UpdateMealBookingMappingAsync(
        UpdateMealBookingAccountingMappingRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return (false, "No tenant resolved for this request.", null);

        var ids = new[]
        {
            request.CollectionAccountId,
            request.PrepaidLiabilityAccountId,
            request.ReceivableAccountId,
            request.MealRevenueAccountId
        };
        if (ids.Any(id => id is null) || ids.Any(id => id == Guid.Empty))
            return (false, "Select a collection, prepaid liability, receivable, and meal revenue account.", null);

        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => ids.Contains(account.Id) && account.IsActive && account.VenueId == null)
            .ToDictionaryAsync(account => account.Id, ct);
        var valid = accounts.Count == ids.Length
            && accounts[request.CollectionAccountId!.Value].AccountType == "Asset"
            && accounts[request.CollectionAccountId.Value].NormalBalance == "Debit"
            && accounts[request.PrepaidLiabilityAccountId!.Value].AccountType == "Liability"
            && accounts[request.PrepaidLiabilityAccountId.Value].NormalBalance == "Credit"
            && accounts[request.ReceivableAccountId!.Value].AccountType == "Asset"
            && accounts[request.ReceivableAccountId.Value].NormalBalance == "Debit"
            && accounts[request.MealRevenueAccountId!.Value].AccountType == "Revenue"
            && accounts[request.MealRevenueAccountId.Value].NormalBalance == "Credit";
        if (!valid)
            return (false, "Meal booking mappings must use active tenant-wide accounts with the required types and normal balances.", null);

        var settings = await _db.MealBookingFinanceSettings.FirstOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = new MealBookingFinanceSettings { TenantId = tenantId };
            _db.MealBookingFinanceSettings.Add(settings);
        }

        settings.CollectionAccountId = request.CollectionAccountId;
        settings.PrepaidLiabilityAccountId = request.PrepaidLiabilityAccountId;
        settings.ReceivableAccountId = request.ReceivableAccountId;
        settings.MealRevenueAccountId = request.MealRevenueAccountId;
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        if (settings.CreatedAt == default)
            settings.CreatedAt = settings.UpdatedAt;
        await _db.SaveChangesAsync(ct);
        return (true, null, await GetMealBookingMappingAsync(ct));
    }

    public async Task<FinanceOperationResult> CreateOperationalJournalAsync(
        Guid sourceId,
        string kind,
        DateOnly journalDate,
        Guid? venueId,
        string description,
        IReadOnlyList<JournalLineRequest> lines,
        CancellationToken ct)
    {
        var journal = await _financeService.CreateJournalDraftAsync(
            new CreateJournalDraftRequest(
                IdempotencyKey(sourceId, kind),
                journalDate,
                venueId,
                description,
                lines,
                sourceId),
            ct);
        if (!journal.Success || journal.Id is null)
            return journal;

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        return settings?.VerifiedPaymentPostingMode == "DraftForReview"
            ? journal
            : await _financeService.PostJournalAsync(journal.Id.Value, ct);
    }

    public async Task<FinanceOperationResult> CreateCollectionDraftAsync(
        Payment payment,
        Guid? venueId,
        CancellationToken ct)
    {
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(payment.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        return await CreateDraftAsync(
            payment.Id,
            "collection",
            payment.Amount,
            mapping.Mapping!.CollectionAssetAccountId,
            mapping.Mapping.CollectionCounterAccountId,
            debitFirst: true,
            $"Eganow collection {payment.ProviderPaymentIntentId}",
            venueId,
            DateOnly.FromDateTime((payment.SucceededAt ?? payment.CreatedAt).UtcDateTime),
            ct);
    }

    public async Task<FinanceOperationResult> CreateOrderPaymentJournalAsync(
        Payment payment,
        CancellationToken ct)
    {
        var storedPayment = await _db.Payments.FirstOrDefaultAsync(item => item.Id == payment.Id, ct);
        if (storedPayment is null)
            return new FinanceOperationResult(false, "Payment record not found for accounting.");
        if (storedPayment.JournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);

        var legacyCollectionKey = IdempotencyKey(payment.Id, "collection");
        if (await _db.JournalEntries.AsNoTracking()
                .AnyAsync(entry => entry.IdempotencyKey == legacyCollectionKey, ct))
            return new FinanceOperationResult(false,
                "A legacy collection journal already exists for this payment. Review it in Finance before creating the itemized order journal.");

        var order = await _db.Orders.AsNoTracking()
            .Include(item => item.LineItems)
            .FirstOrDefaultAsync(item => item.Id == payment.OrderId, ct);
        if (order is null)
            return new FinanceOperationResult(false, "The paid order could not be found for accounting.");

        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var accounts = mapping.Mapping!;
        if (accounts.SalesRevenueAccountId is not Guid revenueAccountId
            || accounts.SalesTaxLiabilityAccountId is not Guid taxAccountId
            || accounts.TipsPayableAccountId is not Guid tipsAccountId
            || accounts.SalesDiscountAccountId is not Guid discountAccountId
            || accounts.InventoryAssetAccountId is not Guid inventoryAccountId
            || accounts.CostOfGoodsSoldAccountId is not Guid cogsAccountId)
            return new FinanceOperationResult(false, "Configure all order revenue, tax, tips, discount, inventory, and cost-of-goods-sold accounts before posting paid orders.");

        var currencyError = await ValidateBaseCurrencyAsync(payment.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var paymentMethod = (payment.PaymentMethod ?? order.PaymentMethod ?? "mobile_money").Trim().ToLowerInvariant();
        var tenderAccountId = paymentMethod switch
        {
            "cash" when accounts.CashTenderAccountId is Guid cashAccountId => cashAccountId,
            "bank" or "bank_transfer" when accounts.BankTenderAccountId is Guid bankAccountId => bankAccountId,
            "cash" => Guid.Empty,
            "bank" or "bank_transfer" => Guid.Empty,
            "card" or "mobile_money" => accounts.CollectionAssetAccountId,
            _ => Guid.Empty
        };
        if (tenderAccountId == Guid.Empty)
            return new FinanceOperationResult(false, $"Configure a tender asset account for payment method '{paymentMethod}'.");

        var subtotal = order.Subtotal;
        var tax = order.Tax;
        var tip = order.TipAmount;
        var discount = order.DiscountAmount;
        var split = payment.OrderSplitId is Guid splitId
            ? await _db.OrderSplits.AsNoTracking()
                .Include(item => item.LineAllocations)
                .FirstOrDefaultAsync(item => item.Id == splitId && item.OrderId == order.Id, ct)
            : null;
        if (payment.OrderSplitId is not null && split is null)
            return new FinanceOperationResult(false, "The payment split could not be found for accounting.");
        if (split is not null)
        {
            subtotal = split.Subtotal;
            tax = split.Tax;
            tip = split.TipAmount;
            discount = subtotal + tax + tip - split.Total;
        }

        if (discount < 0 || decimal.Round(subtotal + tax + tip - discount, 2) != payment.Amount)
            return new FinanceOperationResult(false, "The paid amount does not reconcile to the order's sales, tax, tips, and discount totals.");

        var lines = new List<JournalLineRequest>
        {
            new(tenderAccountId, payment.Amount, 0m, $"Order {order.OrderNumber} payment"),
        };
        if (discount > 0)
            lines.Add(new JournalLineRequest(discountAccountId, discount, 0m, "Order discount"));
        if (subtotal > 0)
            lines.Add(new JournalLineRequest(revenueAccountId, 0m, subtotal, "Order sales revenue"));
        if (tax > 0)
            lines.Add(new JournalLineRequest(taxAccountId, 0m, tax, "Order sales tax payable"));
        if (tip > 0)
            lines.Add(new JournalLineRequest(tipsAccountId, 0m, tip, "Order tips payable"));

        var cogs = await CalculateOrderCostAsync(order.LineItems, split, order.Total, ct);
        if (!cogs.Success)
            return new FinanceOperationResult(false, cogs.Error);
        if (cogs.Amount > 0)
        {
            lines.Add(new JournalLineRequest(cogsAccountId, cogs.Amount, 0m, "Order cost of goods sold"));
            lines.Add(new JournalLineRequest(inventoryAccountId, 0m, cogs.Amount, "Inventory consumed by order"));
        }

        var date = DateOnly.FromDateTime((payment.SucceededAt ?? payment.CreatedAt).UtcDateTime);
        var journal = await _financeService.CreateOrderPaymentJournalDraftAsync(
            new CreateJournalDraftRequest(
                IdempotencyKey(payment.Id, "order_payment"),
                date,
                order.VenueId,
                $"Paid order {order.OrderNumber}",
                lines,
                payment.Id),
            ct);
        if (!journal.Success || journal.Id is null)
            return journal;

        storedPayment.JournalEntryId = journal.Id.Value;
        await _db.SaveChangesAsync(ct);
        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        return settings?.VerifiedPaymentPostingMode == "DraftForReview"
            ? journal
            : await _financeService.PostJournalAsync(journal.Id.Value, ct);
    }

    private async Task<(bool Success, string? Error, decimal Amount)> CalculateOrderCostAsync(
        IEnumerable<OrderLineItem> lines,
        OrderSplit? split,
        decimal orderTotal,
        CancellationToken ct)
    {
        var saleLines = lines.Where(item => !item.IsVoided).ToList();
        var missingSnapshotMenuIds = saleLines
            .Where(item => string.IsNullOrWhiteSpace(item.RecipeSnapshot))
            .Select(item => item.MenuItemId)
            .Distinct()
            .ToList();
        var fallbackRecipes = missingSnapshotMenuIds.Count == 0
            ? new Dictionary<Guid, List<RecipeIngredientSnapshot>>()
            : await _db.Set<MenuItemIngredient>().AsNoTracking()
                .Where(item => missingSnapshotMenuIds.Contains(item.MenuItemId))
                .GroupBy(item => item.MenuItemId)
                .ToDictionaryAsync(
                    group => group.Key,
                    group => group.Select(item => new RecipeIngredientSnapshot(
                        item.InventoryItemId, item.QuantityRequired)).ToList(),
                    ct);
        var recipeByLine = new Dictionary<Guid, List<RecipeIngredientSnapshot>>();
        foreach (var line in saleLines)
        {
            if (string.IsNullOrWhiteSpace(line.RecipeSnapshot))
            {
                recipeByLine[line.Id] = fallbackRecipes.GetValueOrDefault(line.MenuItemId) ?? [];
                continue;
            }

            try
            {
                recipeByLine[line.Id] = JsonSerializer.Deserialize<List<RecipeIngredientSnapshot>>(line.RecipeSnapshot) ?? [];
            }
            catch (JsonException)
            {
                return (false, $"Order line {line.Id} has an invalid recipe snapshot; cost of goods sold was not posted.", 0m);
            }
        }

        var ingredientIds = recipeByLine.Values.SelectMany(items => items)
            .Select(item => item.InventoryItemId).Distinct().ToList();
        if (ingredientIds.Count == 0)
            return (true, null, 0m);

        var costs = await _db.InventoryItems.AsNoTracking()
            .Where(item => ingredientIds.Contains(item.Id))
            .Select(item => new { item.Id, item.UnitCost })
            .ToDictionaryAsync(item => item.Id, item => item.UnitCost, ct);
        if (costs.Count != ingredientIds.Count || costs.Any(item => item.Value is null))
            return (false, "Every recipe ingredient needs a unit cost before Finance can post order cost of goods sold.", 0m);

        decimal amount = 0;
        var allocations = split?.LineAllocations.ToDictionary(item => item.OrderLineItemId, item => item.QuantityAllocated);
        var useProportionalSplit = split is not null && allocations!.Count == 0;
        var ratio = useProportionalSplit && orderTotal > 0 ? split!.Total / orderTotal : 1m;
        foreach (var line in saleLines)
        {
            var quantity = split is not null && !useProportionalSplit
                ? allocations!.GetValueOrDefault(line.Id)
                : line.Quantity;
            amount += recipeByLine[line.Id].Sum(ingredient =>
                ingredient.QuantityRequired * quantity * costs[ingredient.InventoryItemId]!.Value);
        }

        amount = decimal.Round(amount * ratio, 4);
        return (true, null, amount);
    }

    private sealed record RecipeIngredientSnapshot(Guid InventoryItemId, decimal QuantityRequired);

    public async Task<FinanceOperationResult> CreateRefundDraftAsync(Payment payment, Guid? venueId, CancellationToken ct)
    {
        var storedPayment = await _db.Payments.FirstOrDefaultAsync(item => item.Id == payment.Id, ct);
        if (storedPayment is null)
            return new FinanceOperationResult(false, "Payment record not found for refund accounting.");
        if (storedPayment.RefundJournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);
        if (await _db.JournalEntries.AsNoTracking()
                .AnyAsync(entry => entry.IdempotencyKey == IdempotencyKey(payment.Id, "refund"), ct))
            return new FinanceOperationResult(false,
                "A legacy refund journal already exists for this payment. Review it in Finance before creating the itemized refund journal.");

        var order = await _db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == payment.OrderId, ct);
        if (order is null)
            return new FinanceOperationResult(false, "The refunded order could not be found for accounting.");

        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(payment.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var accounts = mapping.Mapping!;
        if (accounts.SalesRevenueAccountId is not Guid revenueAccountId
            || accounts.SalesTaxLiabilityAccountId is not Guid taxAccountId
            || accounts.TipsPayableAccountId is not Guid tipsAccountId
            || accounts.SalesDiscountAccountId is not Guid discountAccountId)
            return new FinanceOperationResult(false, "Configure order revenue, tax, tips, and discount accounts before posting refunds.");

        var subtotal = order.Subtotal;
        var tax = order.Tax;
        var tip = order.TipAmount;
        var discount = order.DiscountAmount;
        if (payment.OrderSplitId is Guid splitId)
        {
            var split = await _db.OrderSplits.AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == splitId && item.OrderId == order.Id, ct);
            if (split is null)
                return new FinanceOperationResult(false, "The refunded payment split could not be found for accounting.");
            subtotal = split.Subtotal;
            tax = split.Tax;
            tip = split.TipAmount;
            discount = subtotal + tax + tip - split.Total;
        }

        if (discount < 0 || decimal.Round(subtotal + tax + tip - discount, 2) != payment.Amount)
            return new FinanceOperationResult(false, "The refunded amount does not reconcile to the order's sales, tax, tips, and discount totals.");

        var paymentMethod = (storedPayment.RefundPaymentMethod ?? payment.PaymentMethod ?? order.PaymentMethod ?? "mobile_money").Trim().ToLowerInvariant();
        var refundAssetAccountId = paymentMethod switch
        {
            "provider" => accounts.PayoutAssetAccountId,
            "cash" when accounts.CashTenderAccountId is Guid cashAccountId => cashAccountId,
            "bank" or "bank_transfer" when accounts.BankTenderAccountId is Guid bankAccountId => bankAccountId,
            "mobile_money" or "card" => accounts.PayoutAssetAccountId,
            _ => Guid.Empty
        };
        if (refundAssetAccountId == Guid.Empty)
            return new FinanceOperationResult(false, $"Configure the refund asset account for payment method '{paymentMethod}'.");

        var lines = new List<JournalLineRequest>();
        if (subtotal > 0)
            lines.Add(new JournalLineRequest(revenueAccountId, subtotal, 0m, "Reverse order sales revenue"));
        if (tax > 0)
            lines.Add(new JournalLineRequest(taxAccountId, tax, 0m, "Reverse order sales tax payable"));
        if (tip > 0)
            lines.Add(new JournalLineRequest(tipsAccountId, tip, 0m, "Reverse order tips payable"));
        if (discount > 0)
            lines.Add(new JournalLineRequest(discountAccountId, 0m, discount, "Reverse order discount"));
        lines.Add(new JournalLineRequest(refundAssetAccountId, 0m, payment.Amount, "Refund customer payment"));

        var journal = await CreateOperationalJournalAsync(
            payment.Id,
            "order_refund",
            DateOnly.FromDateTime((payment.RefundedAt ?? DateTimeOffset.UtcNow).UtcDateTime),
            order.VenueId,
            $"Refund order {order.OrderNumber}",
            lines,
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            storedPayment.RefundJournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<FinanceOperationResult> CreateTableReservationDepositJournalAsync(
        Guid attemptId,
        CancellationToken ct)
    {
        var attempt = await _db.BookingPaymentAttempts
            .FirstOrDefaultAsync(item => item.Id == attemptId, ct);
        if (attempt is null || attempt.BookingType != BookingPaymentType.TableReservation)
            return new FinanceOperationResult(false, "Table-reservation payment attempt not found.");
        if (attempt.JournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);

        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        if (mapping.Mapping!.ReservationDepositLiabilityAccountId is not Guid liabilityAccountId)
            return new FinanceOperationResult(false, "Configure the reservation deposit liability account before collecting table-reservation deposits.");
        var currencyError = await ValidateBaseCurrencyAsync(attempt.CurrencyCode, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var journal = await CreateOperationalJournalAsync(
            attempt.Id,
            "table_reservation_deposit",
            DateOnly.FromDateTime((attempt.SucceededAt ?? attempt.CreatedAt).UtcDateTime),
            attempt.VenueId,
            $"Table reservation deposit {attempt.ReservationId}",
            [
                new JournalLineRequest(mapping.Mapping.CollectionAssetAccountId, attempt.Amount, 0m, "Reservation deposit received"),
                new JournalLineRequest(liabilityAccountId, 0m, attempt.Amount, "Reservation deposit liability")
            ],
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            attempt.JournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<string?> ValidateTableReservationDepositSetupAsync(string currency, CancellationToken ct)
    {
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return mapping.Error;
        if (mapping.Mapping!.ReservationDepositLiabilityAccountId is null
            || mapping.Mapping.SalesRevenueAccountId is null)
            return "Configure reservation deposit liability and sales revenue accounts before accepting booking deposits.";
        var currencyError = await ValidateBaseCurrencyAsync(currency, ct);
        if (currencyError is not null)
            return currencyError;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await _db.AccountingPeriods.AsNoTracking()
                .AnyAsync(period => period.PeriodStart <= today && period.PeriodEnd >= today && period.Status == "Open", ct)
            ? null
            : "Create or reopen an accounting period covering today before accepting booking deposits.";
    }

    public async Task<string?> ValidateGiftCardTransactionSetupAsync(
        string currency,
        GiftCardTransactionType transactionType,
        string? paymentMethod,
        CancellationToken ct)
    {
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return mapping.Error;
        var accounts = mapping.Mapping!;
        if (accounts.GiftCardLiabilityAccountId is null)
            return "Configure the gift-card liability account before processing gift cards.";
        var tenderAccountId = paymentMethod?.Trim().ToLowerInvariant() switch
        {
            "cash" => accounts.CashTenderAccountId,
            "bank" or "bank_transfer" => accounts.BankTenderAccountId,
            _ => null
        };
        if (transactionType is GiftCardTransactionType.Purchase or GiftCardTransactionType.Refund
            && tenderAccountId is null)
            return $"Configure the cash or bank tender account for gift-card payment method '{paymentMethod}'.";
        if (transactionType == GiftCardTransactionType.Redemption && accounts.SalesRevenueAccountId is null)
            return "Configure the sales revenue account before redeeming gift cards.";
        var currencyError = await ValidateBaseCurrencyAsync(currency, ct);
        if (currencyError is not null)
            return currencyError;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await _db.AccountingPeriods.AsNoTracking()
                .AnyAsync(period => period.PeriodStart <= today && period.PeriodEnd >= today && period.Status == "Open", ct)
            ? null
            : "Create or reopen an accounting period covering today before processing gift cards.";
    }

    public async Task<string?> ValidateMealCreditTopUpSetupAsync(string currency, CancellationToken ct)
    {
        var settings = await _db.MealBookingFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings?.CollectionAccountId is null || settings.PrepaidLiabilityAccountId is null)
            return "Configure meal collection and prepaid liability accounts before accepting credit top-ups.";
        var currencyError = await ValidateBaseCurrencyAsync(currency, ct);
        if (currencyError is not null)
            return currencyError;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await _db.AccountingPeriods.AsNoTracking()
                .AnyAsync(period => period.PeriodStart <= today && period.PeriodEnd >= today && period.Status == "Open", ct)
            ? null
            : "Create or reopen an accounting period covering today before accepting meal credit top-ups.";
    }

    public async Task<FinanceOperationResult> CreateTableReservationNoShowFeeJournalAsync(
        Guid attemptId,
        CancellationToken ct)
    {
        var attempt = await _db.BookingPaymentAttempts
            .FirstOrDefaultAsync(item => item.Id == attemptId, ct);
        if (attempt is null || attempt.BookingType != BookingPaymentType.TableReservation)
            return new FinanceOperationResult(false, "Table-reservation payment attempt not found.");
        var feeAmount = decimal.Round(Math.Max(0m, attempt.Amount - attempt.RefundAmount), 2);
        if (feeAmount <= 0m)
            return new FinanceOperationResult(true, null, AlreadyApplied: true);
        if (attempt.NoShowFeeJournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);

        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        if (mapping.Mapping!.ReservationDepositLiabilityAccountId is not Guid liabilityAccountId
            || mapping.Mapping.SalesRevenueAccountId is not Guid revenueAccountId)
            return new FinanceOperationResult(false, "Configure reservation deposit liability and sales revenue accounts before recognizing no-show fees.");
        var currencyError = await ValidateBaseCurrencyAsync(attempt.CurrencyCode, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var journal = await CreateOperationalJournalAsync(
            attempt.Id,
            "table_reservation_no_show_fee",
            DateOnly.FromDateTime((attempt.UpdatedAt).UtcDateTime),
            attempt.VenueId,
            $"Reservation no-show fee {attempt.ReservationId}",
            [
                new JournalLineRequest(liabilityAccountId, feeAmount, 0m, "Recognize earned no-show fee"),
                new JournalLineRequest(revenueAccountId, 0m, feeAmount, "Reservation no-show fee revenue")
            ],
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            attempt.NoShowFeeJournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<FinanceOperationResult> CreateTableReservationCompletionJournalAsync(
        Guid attemptId,
        CancellationToken ct)
    {
        var attempt = await _db.BookingPaymentAttempts
            .FirstOrDefaultAsync(item => item.Id == attemptId, ct);
        if (attempt is null || attempt.BookingType != BookingPaymentType.TableReservation)
            return new FinanceOperationResult(false, "Table-reservation payment attempt not found.");
        if (attempt.SettlementJournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);

        var reservationCompleted = await _db.Reservations.AsNoTracking().AnyAsync(reservation =>
            reservation.Id == attempt.ReservationId
            && reservation.TenantId == attempt.TenantId
            && reservation.Status == ReservationStatus.Completed, ct);
        if (!reservationCompleted)
            return new FinanceOperationResult(false, "Only completed table reservations can release their deposit liability.");

        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        if (mapping.Mapping!.ReservationDepositLiabilityAccountId is not Guid liabilityAccountId
            || mapping.Mapping.SalesRevenueAccountId is not Guid revenueAccountId)
            return new FinanceOperationResult(false, "Configure reservation deposit liability and sales revenue accounts before completing reservations.");
        var currencyError = await ValidateBaseCurrencyAsync(attempt.CurrencyCode, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var journal = await CreateOperationalJournalAsync(
            attempt.Id,
            "table_reservation_completed",
            DateOnly.FromDateTime(DateTime.UtcNow),
            attempt.VenueId,
            $"Completed table reservation deposit {attempt.ReservationId}",
            [
                new JournalLineRequest(liabilityAccountId, attempt.Amount, 0m, "Release completed reservation deposit liability"),
                new JournalLineRequest(revenueAccountId, 0m, attempt.Amount, "Recognize completed reservation deposit as revenue")
            ],
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            attempt.SettlementJournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<FinanceOperationResult> CreateTableReservationRefundJournalAsync(
        Guid attemptId,
        string refundMethod,
        decimal refundAmount,
        string journalKind,
        CancellationToken ct)
    {
        var attempt = await _db.BookingPaymentAttempts
            .FirstOrDefaultAsync(item => item.Id == attemptId, ct);
        if (attempt is null || attempt.BookingType != BookingPaymentType.TableReservation)
            return new FinanceOperationResult(false, "Table-reservation payment attempt not found.");
        if (attempt.RefundJournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);
        if (refundAmount < 0 || decimal.Round(refundAmount, 2) != refundAmount)
            return new FinanceOperationResult(false, "Refund amount cannot be negative and must use no more than two decimal places.");

        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        if (mapping.Mapping!.ReservationDepositLiabilityAccountId is not Guid liabilityAccountId)
            return new FinanceOperationResult(false, "Configure the reservation deposit liability account before reconciling booking refunds.");
        var currencyError = await ValidateBaseCurrencyAsync(attempt.CurrencyCode, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var lowerMethod = refundMethod.Trim().ToLowerInvariant();
        var refundAssetAccountId = lowerMethod switch
        {
            "provider" => mapping.Mapping.PayoutAssetAccountId,
            "cash" when mapping.Mapping.CashTenderAccountId is Guid cashAccountId => cashAccountId,
            "bank" or "bank_transfer" when mapping.Mapping.BankTenderAccountId is Guid bankAccountId => bankAccountId,
            _ => Guid.Empty
        };
        if (refundAssetAccountId == Guid.Empty)
            return new FinanceOperationResult(false, $"Configure the refund asset account for payment method '{lowerMethod}'.");

        var feeAmount = lowerMethod == "provider"
            || (journalKind == "table_reservation_manual_refund" && attempt.NoShowFeeJournalEntryId is null)
            ? decimal.Round(Math.Max(0m, attempt.Amount - refundAmount), 2)
            : 0m;
        if (refundAmount + feeAmount <= 0m)
            return new FinanceOperationResult(false, "The booking refund journal has no amount to reconcile.");
        if (feeAmount > 0 && mapping.Mapping.SalesRevenueAccountId is null)
            return new FinanceOperationResult(false, "Configure the sales revenue account before recognizing a retained no-show fee.");

        var lines = new List<JournalLineRequest>
        {
            new(liabilityAccountId, refundAmount + feeAmount, 0m, "Release reservation deposit liability")
        };
        if (refundAmount > 0m)
            lines.Add(new JournalLineRequest(refundAssetAccountId, 0m, refundAmount, "Refund reservation deposit"));
        if (feeAmount > 0)
            lines.Add(new JournalLineRequest(mapping.Mapping.SalesRevenueAccountId!.Value, 0m, feeAmount, "Retained reservation no-show fee"));

        var journal = await CreateOperationalJournalAsync(
            attempt.Id,
            journalKind,
            DateOnly.FromDateTime(DateTime.UtcNow),
            attempt.VenueId,
            $"Reservation deposit refund {attempt.ReservationId}",
            lines,
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            attempt.RefundJournalEntryId = journalId;
            if (feeAmount > 0m)
                attempt.NoShowFeeJournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<FinanceOperationResult> CreateGiftCardTransactionJournalAsync(
        Guid transactionId,
        CancellationToken ct)
    {
        var giftCardTransaction = await _db.GiftCardTransactions
            .FirstOrDefaultAsync(item => item.Id == transactionId, ct);
        if (giftCardTransaction is null)
            return new FinanceOperationResult(false, "Gift-card transaction not found.");
        if (giftCardTransaction.JournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);
        if (giftCardTransaction.Type == GiftCardTransactionType.Redemption
            && giftCardTransaction.ReferenceOrderId is not null)
            return new FinanceOperationResult(
                false,
                "Order-linked gift-card redemption cannot post revenue independently. Reconcile it through an order tender integration.");

        var giftCard = await _db.GiftCards.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == giftCardTransaction.GiftCardId, ct);
        if (giftCard is null)
            return new FinanceOperationResult(false, "Gift card not found for accounting.");
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        if (mapping.Mapping!.GiftCardLiabilityAccountId is not Guid liabilityAccountId)
            return new FinanceOperationResult(false, "Configure the gift-card liability account before issuing or redeeming gift cards.");
        var venueCurrency = await _db.Venues.AsNoTracking()
            .Where(item => item.Id == giftCard.VenueId)
            .Select(item => item.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        var currency = venueCurrency ?? await _db.Tenants.AsNoTracking()
            .Where(item => item.Id == giftCard.TenantId)
            .Select(item => item.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(currency))
            return new FinanceOperationResult(false, "A tenant or venue currency must be configured for gift-card accounting.");
        var currencyError = await ValidateBaseCurrencyAsync(currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var amount = Math.Abs(giftCardTransaction.Amount);
        if (amount <= 0 || decimal.Round(amount, 4) != amount)
            return new FinanceOperationResult(false, "Gift-card transaction amount cannot be represented in the Finance ledger precision.");

        Guid debitAccountId;
        Guid creditAccountId;
        switch (giftCardTransaction.Type)
        {
            case GiftCardTransactionType.Purchase:
                debitAccountId = ResolveManualTenderAccount(mapping.Mapping, giftCardTransaction.PaymentMethod);
                creditAccountId = liabilityAccountId;
                break;
            case GiftCardTransactionType.Redemption:
                if (mapping.Mapping.SalesRevenueAccountId is not Guid revenueAccountId)
                    return new FinanceOperationResult(false, "Configure the sales revenue account before redeeming gift cards.");
                debitAccountId = liabilityAccountId;
                creditAccountId = revenueAccountId;
                break;
            case GiftCardTransactionType.Refund:
                debitAccountId = liabilityAccountId;
                creditAccountId = ResolveManualTenderAccount(mapping.Mapping, giftCardTransaction.PaymentMethod);
                break;
            default:
                return new FinanceOperationResult(false, "Gift-card adjustments require an explicit Finance journal and cannot be auto-reconciled.");
        }

        if (debitAccountId == Guid.Empty || creditAccountId == Guid.Empty)
            return new FinanceOperationResult(false, $"Configure the manual tender account for gift-card payment method '{giftCardTransaction.PaymentMethod}'.");

        var journal = await CreateOperationalJournalAsync(
            giftCardTransaction.Id,
            $"gift_card_{giftCardTransaction.Type.ToString().ToLowerInvariant()}",
            DateOnly.FromDateTime(giftCardTransaction.CreatedAt.UtcDateTime),
            giftCard.VenueId,
            $"Gift card {giftCardTransaction.Type.ToString().ToLowerInvariant()} {giftCard.Code}",
            [
                new JournalLineRequest(debitAccountId, amount, 0m, $"Gift card {giftCardTransaction.Type}"),
                new JournalLineRequest(creditAccountId, 0m, amount, $"Gift card {giftCardTransaction.Type}")
            ],
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            giftCardTransaction.JournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    private static Guid ResolveManualTenderAccount(TenantPaymentAccountMapping mapping, string? method) =>
        method?.Trim().ToLowerInvariant() switch
        {
            "cash" => mapping.CashTenderAccountId ?? Guid.Empty,
            "bank" or "bank_transfer" => mapping.BankTenderAccountId ?? Guid.Empty,
            _ => Guid.Empty
        };

    public async Task<FinanceOperationResult> CreateMealCreditLedgerJournalAsync(
        Guid ledgerEntryId,
        CancellationToken ct)
    {
        var entry = await _db.CreditLedger.FirstOrDefaultAsync(item => item.Id == ledgerEntryId, ct);
        if (entry is null)
            return new FinanceOperationResult(false, "Meal credit ledger entry not found.");
        if (entry.JournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);
        if (entry.ReferenceType != "CREDIT_TOP_UP_PAYMENT" || entry.TransactionType != "DEPOSIT")
            return new FinanceOperationResult(false, "Only verified meal-credit top-ups are eligible for automatic accounting.");

        var settings = await _db.MealBookingFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings?.CollectionAccountId is not Guid collectionAccountId
            || settings.PrepaidLiabilityAccountId is not Guid liabilityAccountId)
            return new FinanceOperationResult(false, "Configure meal collection and prepaid liability accounts before accepting credit top-ups.");
        var currencyError = await ValidateBaseCurrencyAsync(entry.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var journal = await CreateOperationalJournalAsync(
            entry.Id,
            "meal_credit_top_up",
            DateOnly.FromDateTime(entry.CreatedAt.UtcDateTime),
            null,
            "Verified group meal credit top-up",
            [
                new JournalLineRequest(collectionAccountId, entry.Amount, 0m, "Meal credit collection"),
                new JournalLineRequest(liabilityAccountId, 0m, entry.Amount, "Prepaid meal-credit liability")
            ],
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            entry.JournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<FinanceOperationResult> CreateMealOrderServiceJournalAsync(
        Guid mealOrderId,
        CancellationToken ct)
    {
        var order = await _db.MealOrders.FirstOrDefaultAsync(item => item.Id == mealOrderId, ct);
        if (order is null || order.Status != "SERVED")
            return new FinanceOperationResult(false, "Only served group meal orders can be recognized in Finance.");
        if (order.JournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);

        var entity = await _db.ContractEntities.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == order.ContractEntityId && item.TenantId == order.TenantId, ct);
        if (entity is null)
            return new FinanceOperationResult(false, "Group meal contract entity not found for accounting.");
        var settings = await _db.MealBookingFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings?.MealRevenueAccountId is not Guid revenueAccountId)
            return new FinanceOperationResult(false, "Configure the meal revenue account before recognizing served group meals.");
        var debitAccountId = entity.BillingMode == BillingMode.Prepaid
            ? settings.PrepaidLiabilityAccountId
            : settings.ReceivableAccountId;
        if (debitAccountId is not Guid debitId)
            return new FinanceOperationResult(false, entity.BillingMode == BillingMode.Prepaid
                ? "Configure the prepaid meal liability account before recognizing served meals."
                : "Configure the meal receivable account before recognizing served meals.");
        var currencyError = await ValidateBaseCurrencyAsync(entity.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var journal = await CreateOperationalJournalAsync(
            order.Id,
            "meal_order_service",
            DateOnly.FromDateTime((order.ServedAt ?? DateTimeOffset.UtcNow).UtcDateTime),
            null,
            $"Served group meal order {order.Id}",
            [
                new JournalLineRequest(debitId, order.TotalPrice, 0m,
                    entity.BillingMode == BillingMode.Prepaid ? "Consume prepaid meal credit" : "Group meal receivable"),
                new JournalLineRequest(revenueAccountId, 0m, order.TotalPrice, "Group meal revenue")
            ],
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            order.JournalEntryId = journalId;
            var consumptionEntry = await _db.CreditLedger
                .FirstOrDefaultAsync(item => item.ReferenceType == "ORDER"
                    && item.ReferenceId == order.Id
                    && item.TransactionType == "CONSUMPTION", ct);
            if (consumptionEntry is not null)
                consumptionEntry.JournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<FinanceOperationResult> CreateMealInvoicePaymentJournalAsync(
        Guid invoiceId,
        CancellationToken ct)
    {
        var invoice = await _db.EntityInvoices.FirstOrDefaultAsync(item => item.Id == invoiceId, ct);
        if (invoice is null || invoice.Status != "PAID")
            return new FinanceOperationResult(false, "Only paid group meal invoices can be reconciled to Finance.");
        if (invoice.JournalEntryId is Guid existingJournalId)
            return new FinanceOperationResult(true, null, existingJournalId, AlreadyApplied: true);
        var settings = await _db.MealBookingFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings?.CollectionAccountId is not Guid collectionAccountId
            || settings.ReceivableAccountId is not Guid receivableAccountId)
            return new FinanceOperationResult(false, "Configure meal collection and receivable accounts before reconciling invoice payments.");
        var currencyError = await ValidateBaseCurrencyAsync(invoice.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        var journal = await CreateOperationalJournalAsync(
            invoice.Id,
            "meal_invoice_payment",
            DateOnly.FromDateTime((invoice.PaidAt ?? DateTimeOffset.UtcNow).UtcDateTime),
            null,
            $"Payment for group meal invoice {invoice.InvoiceNumber}",
            [
                new JournalLineRequest(collectionAccountId, invoice.Amount, 0m, "Group meal invoice collection"),
                new JournalLineRequest(receivableAccountId, 0m, invoice.Amount, "Settle group meal receivable")
            ],
            ct);
        if (journal.Success && journal.Id is Guid journalId)
        {
            invoice.JournalEntryId = journalId;
            await _db.SaveChangesAsync(ct);
        }
        return journal;
    }

    public async Task<FinanceOperationResult> CreatePayoutDraftAsync(Guid payoutId, CancellationToken ct)
    {
        var payout = await _db.Set<TenantPaymentPayout>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == payoutId, ct);
        if (payout is null || payout.Status != "successful")
            return new FinanceOperationResult(false, "Only a successful payout can be reconciled to a draft journal.");
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(payout.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        return await CreateDraftAsync(
            payout.Id,
            "payout",
            payout.Amount,
            mapping.Mapping!.PayoutCounterAccountId,
            mapping.Mapping.PayoutAssetAccountId,
            debitFirst: true,
            $"Eganow payout {payout.TransactionId}",
            payout.VenueId,
            DateOnly.FromDateTime((payout.CompletedAt ?? payout.CreatedAt).UtcDateTime),
            ct);
    }

    public async Task<FinanceOperationResult> CreateTransferDraftAsync(Guid transferId, CancellationToken ct)
    {
        var transfer = await _db.TenantAccountTransfers.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == transferId, ct);
        if (transfer is null || transfer.Status != "completed")
            return new FinanceOperationResult(false, "Only a completed internal transfer can be reconciled to a draft journal.");
        var mapping = await GetRequiredMappingAsync(ct);
        if (mapping.Error is not null)
            return new FinanceOperationResult(false, mapping.Error);
        var currencyError = await ValidateBaseCurrencyAsync(transfer.Currency, ct);
        if (currencyError is not null)
            return new FinanceOperationResult(false, currencyError);

        return await CreateDraftAsync(
            transfer.Id,
            "internal_transfer",
            transfer.Amount,
            mapping.Mapping!.PayoutAssetAccountId,
            mapping.Mapping.CollectionAssetAccountId,
            debitFirst: true,
            "Eganow internal transfer: Collection to Payout",
            null,
            DateOnly.FromDateTime((transfer.CompletedAt ?? transfer.CreatedAt).UtcDateTime),
            ct);
    }

    public async Task<PaymentAccountingReconciliationResult> ReconcileCompletedTransactionsAsync(CancellationToken ct)
    {
        var errors = new List<string>();
        var draftsCreated = 0;
        var payments = await _db.Payments.AsNoTracking()
            .Where(payment =>
                (payment.Status == PaymentRecordStatus.Succeeded || payment.Status == PaymentRecordStatus.Refunded)
                && (payment.JournalEntryId == null
                    || (payment.Status == PaymentRecordStatus.Refunded && payment.RefundJournalEntryId == null)))
            .OrderBy(payment => payment.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        foreach (var payment in payments)
        {
            var collectionJournal = await CreateOrderPaymentJournalAsync(payment, ct);
            TrackResult(collectionJournal, $"Payment {payment.Id}", errors, ref draftsCreated);
            if (payment.Status == PaymentRecordStatus.Refunded)
            {
                var venueId = await _db.Orders.AsNoTracking()
                    .Where(order => order.Id == payment.OrderId)
                    .Select(order => (Guid?)order.VenueId)
                    .FirstOrDefaultAsync(ct);
                var refundDraft = await CreateRefundDraftAsync(payment, venueId, ct);
                TrackResult(refundDraft, $"Refund {payment.Id}", errors, ref draftsCreated);
            }
        }

        var payouts = await _db.Set<TenantPaymentPayout>().AsNoTracking()
            .Where(item => item.Status == "successful")
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .ToListAsync(ct);
        foreach (var payout in payouts)
        {
            var result = await CreatePayoutDraftAsync(payout.Id, ct);
            TrackResult(result, $"Payout {payout.Id}", errors, ref draftsCreated);
        }

        var transfers = await _db.TenantAccountTransfers.AsNoTracking()
            .Where(item => item.Status == "completed")
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .ToListAsync(ct);
        foreach (var transfer in transfers)
        {
            var result = await CreateTransferDraftAsync(transfer.Id, ct);
            TrackResult(result, $"Transfer {transfer.Id}", errors, ref draftsCreated);
        }

        var bookingAttempts = await _db.BookingPaymentAttempts.AsNoTracking()
            .Where(item => item.BookingType == BookingPaymentType.TableReservation
                && ((item.Status == BookingPaymentAttemptStatus.Succeeded && item.JournalEntryId == null)
                    || (item.Status == BookingPaymentAttemptStatus.Refunded
                        && (item.JournalEntryId == null || item.RefundJournalEntryId == null))
                    || (item.Status == BookingPaymentAttemptStatus.ManualRefundDue
                        && (item.JournalEntryId == null
                            || item.Amount > item.RefundAmount && item.NoShowFeeJournalEntryId == null))))
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .Select(item => item.Id)
            .ToListAsync(ct);
        foreach (var attemptId in bookingAttempts)
        {
            var deposit = await CreateTableReservationDepositJournalAsync(attemptId, ct);
            TrackResult(deposit, $"Table booking deposit {attemptId}", errors, ref draftsCreated);
            var attempt = await _db.BookingPaymentAttempts.AsNoTracking()
                .FirstAsync(item => item.Id == attemptId, ct);
            if (attempt.Status == BookingPaymentAttemptStatus.Refunded)
            {
                var refund = await CreateTableReservationRefundJournalAsync(
                    attemptId, "provider", attempt.RefundAmount, "table_reservation_refund", ct);
                TrackResult(refund, $"Table booking refund {attemptId}", errors, ref draftsCreated);
            }
            else if (attempt.Status == BookingPaymentAttemptStatus.ManualRefundDue)
            {
                var fee = await CreateTableReservationNoShowFeeJournalAsync(attemptId, ct);
                TrackResult(fee, $"Table booking no-show fee {attemptId}", errors, ref draftsCreated);
            }
        }

        var completedReservationAttempts = await _db.BookingPaymentAttempts.AsNoTracking()
            .Where(item => item.BookingType == BookingPaymentType.TableReservation
                && item.Status == BookingPaymentAttemptStatus.Succeeded
                && item.SettlementJournalEntryId == null
                && _db.Reservations.Any(reservation => reservation.Id == item.ReservationId
                    && reservation.Status == ReservationStatus.Completed))
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .Select(item => item.Id)
            .ToListAsync(ct);
        foreach (var attemptId in completedReservationAttempts)
        {
            var result = await CreateTableReservationCompletionJournalAsync(attemptId, ct);
            TrackResult(result, $"Completed table booking deposit {attemptId}", errors, ref draftsCreated);
        }

        var giftCardTransactions = await _db.GiftCardTransactions.AsNoTracking()
            .Where(item => item.JournalEntryId == null)
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .Select(item => item.Id)
            .ToListAsync(ct);
        foreach (var transactionId in giftCardTransactions)
        {
            var result = await CreateGiftCardTransactionJournalAsync(transactionId, ct);
            TrackResult(result, $"Gift card transaction {transactionId}", errors, ref draftsCreated);
        }

        var mealTopUps = await _db.CreditLedger.AsNoTracking()
            .Where(item => item.JournalEntryId == null
                && item.TransactionType == "DEPOSIT"
                && item.ReferenceType == "CREDIT_TOP_UP_PAYMENT")
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .Select(item => item.Id)
            .ToListAsync(ct);
        foreach (var ledgerEntryId in mealTopUps)
        {
            var result = await CreateMealCreditLedgerJournalAsync(ledgerEntryId, ct);
            TrackResult(result, $"Meal credit top-up {ledgerEntryId}", errors, ref draftsCreated);
        }

        var servedMealOrders = await _db.MealOrders.AsNoTracking()
            .Where(item => item.Status == "SERVED" && item.JournalEntryId == null)
            .OrderBy(item => item.ServedAt)
            .Take(100)
            .Select(item => item.Id)
            .ToListAsync(ct);
        foreach (var mealOrderId in servedMealOrders)
        {
            var result = await CreateMealOrderServiceJournalAsync(mealOrderId, ct);
            TrackResult(result, $"Served meal order {mealOrderId}", errors, ref draftsCreated);
        }

        var paidMealInvoices = await _db.EntityInvoices.AsNoTracking()
            .Where(item => item.Status == "PAID" && item.JournalEntryId == null)
            .OrderBy(item => item.PaidAt)
            .Take(100)
            .Select(item => item.Id)
            .ToListAsync(ct);
        foreach (var invoiceId in paidMealInvoices)
        {
            var result = await CreateMealInvoicePaymentJournalAsync(invoiceId, ct);
            TrackResult(result, $"Meal invoice payment {invoiceId}", errors, ref draftsCreated);
        }

        return new PaymentAccountingReconciliationResult(draftsCreated, errors);
    }

    private async Task<(TenantPaymentAccountMapping? Mapping, string? Error)> GetRequiredMappingAsync(CancellationToken ct)
    {
        var mapping = await _db.TenantPaymentAccountMappings.AsNoTracking().FirstOrDefaultAsync(ct);
        return mapping is null
            ? (null, "Configure payment account mappings before reconciling transactions to Finance journals.")
            : (mapping, null);
    }

    private async Task<string?> ValidateBaseCurrencyAsync(string currency, CancellationToken ct)
    {
        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return "Finance settings were not initialized for this tenant.";
        return string.Equals(settings.BaseCurrencyCode, currency, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"Transaction currency {currency} does not match Finance base currency {settings.BaseCurrencyCode}; configure FX accounting before journal reconciliation.";
    }

    private async Task<FinanceOperationResult> CreateDraftAsync(
        Guid sourceId,
        string kind,
        decimal amount,
        Guid debitAccountId,
        Guid creditAccountId,
        bool debitFirst,
        string description,
        Guid? venueId,
        DateOnly journalDate,
        CancellationToken ct)
    {
        if (amount <= 0 || decimal.Round(amount, 4) != amount)
            return new FinanceOperationResult(false, "Transaction amount cannot be represented in the Finance ledger precision.");

        var lines = debitFirst
            ? new[]
            {
                new JournalLineRequest(debitAccountId, amount, 0m, description),
                new JournalLineRequest(creditAccountId, 0m, amount, description)
            }
            : new[]
            {
                new JournalLineRequest(creditAccountId, 0m, amount, description),
                new JournalLineRequest(debitAccountId, amount, 0m, description)
            };
        var journal = await _financeService.CreateEganowJournalDraftAsync(new CreateJournalDraftRequest(
            IdempotencyKey(sourceId, kind),
            journalDate,
            venueId,
            description,
            lines,
            sourceId), kind, ct);
        if (!journal.Success || journal.Id is null)
            return journal;

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings?.VerifiedPaymentPostingMode == "DraftForReview")
            return journal;

        return await _financeService.PostJournalAsync(journal.Id.Value, ct);
    }

    private static Guid IdempotencyKey(Guid sourceId, string kind)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{sourceId:N}:{kind}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static void TrackResult(
        FinanceOperationResult result,
        string transactionName,
        ICollection<string> errors,
        ref int draftsCreated)
    {
        if (!result.Success)
            errors.Add($"{transactionName}: {result.Error}");
        else if (!result.AlreadyApplied)
            draftsCreated++;
    }

    private static PaymentAccountMappingDto ToDto(TenantPaymentAccountMapping mapping) => new(
        mapping.Id,
        mapping.CollectionAssetAccountId,
        mapping.CollectionCounterAccountId,
        mapping.PayoutAssetAccountId,
        mapping.PayoutCounterAccountId,
        mapping.RefundAccountId,
        mapping.ProviderFeeExpenseAccountId,
        mapping.SalesRevenueAccountId,
        mapping.SalesTaxLiabilityAccountId,
        mapping.TipsPayableAccountId,
        mapping.SalesDiscountAccountId,
        mapping.InventoryAssetAccountId,
        mapping.CostOfGoodsSoldAccountId,
        mapping.CashTenderAccountId,
        mapping.BankTenderAccountId,
        mapping.ReservationDepositLiabilityAccountId,
        mapping.GiftCardLiabilityAccountId,
        mapping.UpdatedAt);
}
