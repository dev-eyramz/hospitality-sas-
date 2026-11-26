using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

public sealed class ContractInvoiceService
{
    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public ContractInvoiceService(AppDbContext db, TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
    }

    public sealed record InvoiceLineDto(string Description, int Quantity, decimal UnitPrice, decimal Total);

    public sealed record ContractInvoiceDto(
        Guid Id, string InvoiceNumber, decimal Amount, string Currency,
        DateOnly? PeriodFrom, DateOnly? PeriodTo, string Status, DateOnly? DueDate,
        DateTimeOffset? PaidAt, string? PaymentReference, IReadOnlyList<InvoiceLineDto> LineItems,
        DateTimeOffset CreatedAt);

    public sealed record GenerateInvoiceRequest(DateOnly PeriodFrom, DateOnly PeriodTo, DateOnly DueDate);
    public sealed record MarkInvoicePaidRequest(string PaymentReference);

    public async Task<List<ContractInvoiceDto>> ListAsync(
        Guid tenantId, Guid entityId, CancellationToken ct)
    {
        var invoices = await _db.EntityInvoices.AsNoTracking()
            .Where(invoice => invoice.TenantId == tenantId && invoice.ContractEntityId == entityId)
            .OrderByDescending(invoice => invoice.CreatedAt)
            .ToListAsync(ct);
        return invoices.Select(ToDto).ToList();
    }

    public async Task<ContractInvoiceDto> GenerateAsync(
        Guid tenantId, Guid entityId, GenerateInvoiceRequest request, CancellationToken ct)
    {
        if (request.PeriodFrom > request.PeriodTo)
            throw new InvalidOperationException("Invoice period start must not be after its end.");
        if (request.DueDate < DateOnly.FromDateTime(DateTime.UtcNow))
            throw new InvalidOperationException("Due date cannot be in the past.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {tenantId} AND id = {entityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Contract entity not found.");
        if (entity.BillingMode != BillingMode.Postpaid)
            throw new InvalidOperationException("Invoices can only be generated for Postpaid contracts.");

        var orders = await _db.MealOrders
            .Where(order => order.TenantId == tenantId
                && order.ContractEntityId == entityId
                && order.MealDate >= request.PeriodFrom
                && order.MealDate <= request.PeriodTo
                && order.Status != "CANCELLED"
                && !_db.EntityInvoiceMealOrders.Any(link =>
                    link.TenantId == tenantId && link.MealOrderId == order.Id))
            .OrderBy(order => order.MealDate)
            .ThenBy(order => order.MealType)
            .ThenBy(order => order.MenuItemName)
            .ToListAsync(ct);
        if (orders.Count == 0)
            throw new InvalidOperationException("There are no uninvoiced meal orders in the selected period.");

        var lineItems = BuildInvoiceLines(orders);
        var invoice = new EntityInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ContractEntityId = entityId,
            InvoiceNumber = $"MEAL-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}".ToUpperInvariant(),
            Amount = lineItems.Sum(line => line.Total),
            Currency = entity.Currency,
            PeriodFrom = request.PeriodFrom,
            PeriodTo = request.PeriodTo,
            LineItems = lineItems,
            Status = "PENDING",
            DueDate = request.DueDate,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.EntityInvoices.Add(invoice);
        _db.EntityInvoiceMealOrders.AddRange(orders.Select(order => new EntityInvoiceMealOrder
        {
            TenantId = tenantId,
            InvoiceId = invoice.Id,
            MealOrderId = order.Id
        }));
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        await transaction.CommitAsync(ct);
        return ToDto(invoice);
    }

    public async Task<ContractInvoiceDto?> MarkPaidAsync(
        Guid tenantId, Guid entityId, Guid invoiceId, string paymentReference, CancellationToken ct)
    {
        var reference = paymentReference.Trim();
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 200)
            throw new InvalidOperationException("Payment reference must contain 1 to 200 characters.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var invoice = await _db.EntityInvoices
            .FromSqlInterpolated($"SELECT * FROM entity_invoices WHERE tenant_id = {tenantId} AND contract_entity_id = {entityId} AND id = {invoiceId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (invoice is null)
            return null;
        if (invoice.Status is not ("PENDING" or "OVERDUE"))
            throw new InvalidOperationException("Only pending or overdue invoices can be marked paid.");

        invoice.Status = "PAID";
        invoice.PaymentReference = reference;
        invoice.PaidAt = DateTimeOffset.UtcNow;
        invoice.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        await transaction.CommitAsync(ct);
        return ToDto(invoice);
    }

    public async Task<bool> CancelAsync(
        Guid tenantId, Guid entityId, Guid invoiceId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var invoice = await _db.EntityInvoices
            .FromSqlInterpolated($"SELECT * FROM entity_invoices WHERE tenant_id = {tenantId} AND contract_entity_id = {entityId} AND id = {invoiceId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (invoice is null)
            return false;
        if (invoice.Status is not ("PENDING" or "OVERDUE"))
            throw new InvalidOperationException("Only pending or overdue invoices can be cancelled.");

        var links = await _db.EntityInvoiceMealOrders
            .Where(link => link.TenantId == tenantId && link.InvoiceId == invoiceId)
            .ToListAsync(ct);
        _db.EntityInvoiceMealOrders.RemoveRange(links);
        invoice.Status = "CANCELLED";
        invoice.UpdatedAt = DateTimeOffset.UtcNow;
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public static List<InvoiceLineItem> BuildInvoiceLines(IEnumerable<MealOrder> orders) =>
        orders.GroupBy(order => new { order.MealType, order.MenuItemName, order.UnitPrice })
            .OrderBy(group => group.Key.MealType, StringComparer.Ordinal)
            .ThenBy(group => group.Key.MenuItemName, StringComparer.Ordinal)
            .ThenBy(group => group.Key.UnitPrice)
            .Select(group => new InvoiceLineItem
            {
                Description = $"{group.Key.MealType} - {group.Key.MenuItemName}",
                Quantity = group.Sum(order => order.Quantity),
                UnitPrice = group.Key.UnitPrice,
                Total = group.Sum(order => order.TotalPrice)
            })
            .ToList();

    private static ContractInvoiceDto ToDto(EntityInvoice invoice) => new(
        invoice.Id, invoice.InvoiceNumber, invoice.Amount, invoice.Currency,
        invoice.PeriodFrom, invoice.PeriodTo, invoice.Status, invoice.DueDate,
        invoice.PaidAt, invoice.PaymentReference,
        (invoice.LineItems ?? []).Select(line =>
            new InvoiceLineDto(line.Description, line.Quantity, line.UnitPrice, line.Total)).ToArray(),
        invoice.CreatedAt);
}
