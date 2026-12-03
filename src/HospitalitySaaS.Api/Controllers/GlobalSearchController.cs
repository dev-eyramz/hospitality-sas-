using HospitalitySaaS.Api.Authorization;
using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public sealed record GlobalSearchResult(string Category, string Title, string Detail, string Url);

[ApiController]
[Route("api/v1/search")]
public sealed class GlobalSearchController : ControllerBase
{
    private const int MaxResultsPerCategory = 5;

    private readonly AppDbContext _db;
    private readonly IAuthorizationService _authorization;
    private readonly PlatformModuleBillingService _billing;

    public GlobalSearchController(
        AppDbContext db,
        IAuthorizationService authorization,
        PlatformModuleBillingService billing)
    {
        _db = db;
        _authorization = authorization;
        _billing = billing;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<GlobalSearchResult>>> Search(
        [FromQuery] string? q,
        CancellationToken ct)
    {
        var term = q?.Trim();
        if (string.IsNullOrEmpty(term) || term.Length < 2)
            return BadRequest(new { error = "Enter at least 2 characters to search." });
        if (term.Length > 100)
            return BadRequest(new { error = "Search text must be 100 characters or fewer." });

        var pattern = $"%{term}%";
        var results = new List<GlobalSearchResult>();
        var entitlements = new Dictionary<string, bool>(StringComparer.Ordinal);

        await AddCategoryAsync(results, entitlements, "Venues", "List", null, async () =>
            await _db.Venues.AsNoTracking()
                .Where(item => EF.Functions.ILike(item.Name, pattern))
                .OrderBy(item => item.Name)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult("Venues", item.Name, item.VenueType.ToString(), "/venues"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "StaffMembers", "List", "staff_hr_access", async () =>
            await _db.StaffMembers.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.FirstName + " " + item.LastName, pattern)
                    || item.Email != null && EF.Functions.ILike(item.Email, pattern)
                    || item.Phone != null && EF.Functions.ILike(item.Phone, pattern))
                .OrderBy(item => item.LastName).ThenBy(item => item.FirstName)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Staff", item.FirstName + " " + item.LastName, item.Email ?? item.Phone ?? item.EmploymentStatus.ToString(), "/staff"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Auth", "ListUsers", "staff_hr_access", async () =>
            await _db.UserAccounts.AsNoTracking()
                .Where(item => EF.Functions.ILike(item.Email, pattern))
                .OrderBy(item => item.Email)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Workspace users", item.Email, item.Role.ToString() + (item.IsActive ? " · Active" : " · Inactive"), "/settings/users"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Customers", "List", "crm_loyalty_giftcards", async () =>
            await _db.Customers.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.FirstName + " " + item.LastName, pattern)
                    || item.Email != null && EF.Functions.ILike(item.Email, pattern)
                    || item.Phone != null && EF.Functions.ILike(item.Phone, pattern))
                .OrderBy(item => item.LastName).ThenBy(item => item.FirstName)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Customers", item.FirstName + " " + item.LastName, item.Email ?? item.Phone ?? "Customer", "/customers"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "MenuItems", "List", "menu_catalog", async () =>
            await _db.MenuItems.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.Name, pattern)
                    || item.Sku != null && EF.Functions.ILike(item.Sku, pattern)
                    || item.Category != null && EF.Functions.ILike(item.Category, pattern))
                .OrderBy(item => item.Name)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Menu items", item.Name, item.Sku ?? item.Category ?? "Menu item", "/menu"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Inventory", "List", "inventory_stock", async () =>
            await _db.InventoryItems.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.Name, pattern)
                    || item.Sku != null && EF.Functions.ILike(item.Sku, pattern))
                .OrderBy(item => item.Name)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Inventory", item.Name, item.Sku ?? item.Unit.ToString(), "/inventory"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Orders", "List", "pos_orders", async () =>
        {
            var orders = _db.Orders.AsNoTracking().Where(item =>
                item.CustomerName != null && EF.Functions.ILike(item.CustomerName, pattern)
                || item.CustomerPhone != null && EF.Functions.ILike(item.CustomerPhone, pattern));
            if (int.TryParse(term, out var orderNumber))
                orders = orders.Where(item => item.OrderNumber == orderNumber);

            return await orders.OrderByDescending(item => item.PlacedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Orders", "Order #" + item.OrderNumber, item.CustomerName ?? item.Status.ToString(), "/orders"))
                .ToListAsync(ct);
        }, ct);

        await AddCategoryAsync(results, entitlements, "Payments", "List", "pos_orders", async () =>
        {
            var payments = _db.Payments.AsNoTracking().Where(item =>
                item.ProviderPaymentIntentId != null && EF.Functions.ILike(item.ProviderPaymentIntentId, pattern)
                || EF.Functions.ILike(item.Provider, pattern));
            if (Enum.TryParse<PaymentRecordStatus>(term, true, out var paymentStatus) && Enum.IsDefined(paymentStatus))
                payments = payments.Where(item => item.Status == paymentStatus);

            return await payments.OrderByDescending(item => item.CreatedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Payments", item.ProviderPaymentIntentId ?? item.Provider, $"{item.Status} · {item.Currency} {item.Amount}", "/payments"))
                .ToListAsync(ct);
        }, ct);

        await AddCategoryAsync(results, entitlements, "Reservations", "List", "tables_reservations", async () =>
            await _db.Reservations.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.CustomerName, pattern)
                    || item.CustomerPhone != null && EF.Functions.ILike(item.CustomerPhone, pattern))
                .OrderByDescending(item => item.ReservationTime)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Reservations", item.CustomerName, $"{item.ReservationTime:g} · {item.Status}", "/reservations"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Suppliers", "ListSuppliers", "procurement_suppliers", async () =>
            await _db.Suppliers.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.Name, pattern)
                    || item.ContactName != null && EF.Functions.ILike(item.ContactName, pattern)
                    || item.Email != null && EF.Functions.ILike(item.Email, pattern)
                    || item.Phone != null && EF.Functions.ILike(item.Phone, pattern))
                .OrderBy(item => item.Name)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Suppliers", item.Name, item.ContactName ?? item.Email ?? "Supplier", "/suppliers"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Deliveries", "List", "delivery_fulfillment", async () =>
        {
            var deliveries = _db.Deliveries.AsNoTracking().Where(item =>
                item.DeliveryAddress != null && EF.Functions.ILike(item.DeliveryAddress, pattern)
                || item.DriverNotes != null && EF.Functions.ILike(item.DriverNotes, pattern));
            if (Enum.TryParse<DeliveryStatus>(term, true, out var deliveryStatus) && Enum.IsDefined(deliveryStatus))
                deliveries = deliveries.Where(item => item.Status == deliveryStatus);

            return await deliveries.OrderByDescending(item => item.CreatedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Deliveries", "Delivery " + item.Id, item.Status.ToString(), "/deliveries"))
                .ToListAsync(ct);
        }, ct);

        await AddCategoryAsync(results, entitlements, "HotelPms", "ListGuests", "hotel_pms", async () =>
            await _db.HotelGuests.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.FirstName + " " + item.LastName, pattern)
                    || item.Email != null && EF.Functions.ILike(item.Email, pattern)
                    || item.Phone != null && EF.Functions.ILike(item.Phone, pattern))
                .OrderBy(item => item.LastName).ThenBy(item => item.FirstName)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Hotel guests", item.FirstName + " " + item.LastName, item.Email ?? item.Phone ?? "Guest", "/hotel"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Finance", "ListArInvoices", "finance_accounting", async () =>
            await _db.ArInvoices.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.InvoiceNumber, pattern)
                    || item.Memo != null && EF.Functions.ILike(item.Memo, pattern)
                    || EF.Functions.ILike(item.Status, pattern))
                .OrderByDescending(item => item.IssuedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Receivables", item.InvoiceNumber, $"{item.Status} · {item.CurrencyCode} {item.Balance}", "/finance"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Finance", "ListApInvoices", "finance_accounting", async () =>
            await _db.ApInvoices.AsNoTracking()
                .Where(item =>
                    item.InvoiceNumber != null && EF.Functions.ILike(item.InvoiceNumber, pattern)
                    || item.Memo != null && EF.Functions.ILike(item.Memo, pattern)
                    || EF.Functions.ILike(item.Status, pattern))
                .OrderByDescending(item => item.IssuedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Payables", item.InvoiceNumber ?? "Supplier invoice", $"{item.Status} · {item.CurrencyCode} {item.Balance}", "/finance"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "ContractEntities", "List", "corporate_meal_portal", async () =>
            await _db.ContractEntities.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.Name, pattern)
                    || item.AdminEmail != null && EF.Functions.ILike(item.AdminEmail, pattern)
                    || item.AdminPhone != null && EF.Functions.ILike(item.AdminPhone, pattern))
                .OrderBy(item => item.Name)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Group contracts", item.Name, item.AdminEmail ?? item.AdminPhone ?? item.EntityType.ToString(), "/meal-booking"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "StorefrontAdmin", "ListAccounts", "storefront_online_ordering", async () =>
            await _db.CustomerAccounts.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.Email, pattern)
                    || item.Phone != null && EF.Functions.ILike(item.Phone, pattern)
                    || item.FirstName != null && EF.Functions.ILike(item.FirstName, pattern)
                    || item.LastName != null && EF.Functions.ILike(item.LastName, pattern)
                    || item.TeamName != null && EF.Functions.ILike(item.TeamName, pattern)
                    || item.AdminName != null && EF.Functions.ILike(item.AdminName, pattern))
                .OrderBy(item => item.Email)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Storefront accounts", item.TeamName ?? item.AdminName ?? (item.FirstName + " " + item.LastName),
                    $"{item.Status} · {item.Email}", "/storefront/registrations"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Waitlist", "List", "tables_reservations", async () =>
            await _db.WaitlistEntries.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.CustomerName, pattern)
                    || item.CustomerPhone != null && EF.Functions.ILike(item.CustomerPhone, pattern))
                .OrderByDescending(item => item.JoinedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Waitlist", item.CustomerName, $"{item.Status} · party of {item.PartySize}", "/waitlist"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "HotelReservations", "ListReservations", "hotel_pms", async () =>
            await (
                from reservation in _db.HotelReservations.AsNoTracking()
                join guest in _db.HotelGuests.AsNoTracking() on reservation.GuestId equals guest.Id
                where EF.Functions.ILike(guest.FirstName + " " + guest.LastName, pattern)
                    || guest.Email != null && EF.Functions.ILike(guest.Email, pattern)
                    || guest.Phone != null && EF.Functions.ILike(guest.Phone, pattern)
                    || EF.Functions.ILike(reservation.Status, pattern)
                orderby reservation.CheckIn descending
                select new GlobalSearchResult(
                    "Hotel reservations",
                    guest.FirstName + " " + guest.LastName,
                    $"{reservation.Status} · {reservation.CheckIn} to {reservation.CheckOut}",
                    "/hotel"))
                .Take(MaxResultsPerCategory)
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "PurchaseOrders", "ListPurchaseOrders", "procurement_suppliers", async () =>
        {
            var purchaseOrders = _db.PurchaseOrders.AsNoTracking().Where(item =>
                item.Notes != null && EF.Functions.ILike(item.Notes, pattern)
                || item.Supplier != null && EF.Functions.ILike(item.Supplier.Name, pattern));
            if (Enum.TryParse<PurchaseOrderStatus>(term, true, out var purchaseOrderStatus) && Enum.IsDefined(purchaseOrderStatus))
                purchaseOrders = purchaseOrders.Where(item => item.Status == purchaseOrderStatus);

            return await purchaseOrders.OrderByDescending(item => item.CreatedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Purchase orders", item.Supplier != null ? item.Supplier.Name : "Purchase order",
                    $"{item.Status} · {item.TotalCost}", "/suppliers"))
                .ToListAsync(ct);
        }, ct);

        await AddCategoryAsync(results, entitlements, "Kitchen", "ListTickets", "kitchen_kds", async () =>
        {
            var tickets = _db.KitchenTickets.AsNoTracking().Where(item =>
                item.Order != null && item.Order.CustomerName != null
                    && EF.Functions.ILike(item.Order.CustomerName, pattern));
            if (Enum.TryParse<KitchenTicketStatus>(term, true, out var ticketStatus) && Enum.IsDefined(ticketStatus))
                tickets = tickets.Where(item => item.Status == ticketStatus);

            return await tickets.OrderByDescending(item => item.FiredAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Kitchen", item.Order != null ? "Order #" + item.Order.OrderNumber : "Kitchen ticket",
                    item.Status.ToString(), "/kitchen"))
                .ToListAsync(ct);
        }, ct);

        await AddCategoryAsync(results, entitlements, "GiftCards", "List", "crm_loyalty_giftcards", async () =>
            await _db.GiftCards.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.Code, pattern)
                    || item.PurchaserName != null && EF.Functions.ILike(item.PurchaserName, pattern)
                    || item.RecipientName != null && EF.Functions.ILike(item.RecipientName, pattern)
                    || item.PurchaserEmail != null && EF.Functions.ILike(item.PurchaserEmail, pattern)
                    || item.RecipientEmail != null && EF.Functions.ILike(item.RecipientEmail, pattern))
                .OrderByDescending(item => item.CreatedAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Gift cards", item.Code, $"{item.Status} · balance {item.CurrentBalance}", "/gift-cards"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Promotions", "List", "crm_loyalty_giftcards", async () =>
            await _db.Promotions.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.Code, pattern)
                    || item.Description != null && EF.Functions.ILike(item.Description, pattern))
                .OrderBy(item => item.Code)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Promotions", item.Code, item.Description ?? (item.IsActive ? "Active promotion" : "Inactive promotion"), "/promotions"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "Payroll", "ListRuns", "payroll_compliance", async () =>
        {
            var payrollRuns = _db.PayrollRuns.AsNoTracking()
                .Where(item => EF.Functions.ILike(item.CurrencyCode, pattern));
            if (Enum.TryParse<PayrollRunStatus>(term, true, out var payrollStatus) && Enum.IsDefined(payrollStatus))
                payrollRuns = payrollRuns.Where(item => item.Status == payrollStatus);

            return await payrollRuns.OrderByDescending(item => item.PeriodStart)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Payroll", $"Payroll {item.PeriodStart} – {item.PeriodEnd}",
                    $"{item.Status} · {item.CurrencyCode}", "/payroll"))
                .ToListAsync(ct);
        }, ct);

        await AddCategoryAsync(results, entitlements, "AuditLogs", "List", "audit_compliance_logs", async () =>
            await _db.AuditLogs.AsNoTracking()
                .Where(item =>
                    item.TenantId == _db.CurrentTenantId
                    && (EF.Functions.ILike(item.TableName, pattern)
                        || EF.Functions.ILike(item.Operation, pattern)))
                .OrderByDescending(item => item.OccurredAt)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Audit log", item.Operation + " " + item.TableName, item.OccurredAt.ToString(), "/audit-log"))
                .ToListAsync(ct), ct);

        await AddCategoryAsync(results, entitlements, "MealOrders", "List", "corporate_meal_portal", async () =>
            await _db.MealOrders.AsNoTracking()
                .Where(item =>
                    EF.Functions.ILike(item.MenuItemName, pattern)
                    || EF.Functions.ILike(item.MealType, pattern)
                    || EF.Functions.ILike(item.Status, pattern))
                .OrderByDescending(item => item.MealDate)
                .Take(MaxResultsPerCategory)
                .Select(item => new GlobalSearchResult(
                    "Meal orders", item.MenuItemName, $"{item.MealType} · {item.Status} · {item.MealDate}", "/meal-booking"))
                .ToListAsync(ct), ct);

        return Ok(results.OrderBy(result => result.Category).ThenBy(result => result.Title).ToList());
    }

    private async Task AddCategoryAsync(
        List<GlobalSearchResult> results,
        IDictionary<string, bool> entitlements,
        string controller,
        string action,
        string? moduleKey,
        Func<Task<List<GlobalSearchResult>>> search,
        CancellationToken ct)
    {
        if (moduleKey is not null)
        {
            if (!entitlements.TryGetValue(moduleKey, out var entitled))
            {
                entitled = await _billing.HasModuleAccessAsync(_db.CurrentTenantId, moduleKey, ct);
                entitlements[moduleKey] = entitled;
            }
            if (!entitled)
                return;
        }

        var resource = new TenantControllerActionAuthorizationResource(HttpContext, controller, action, "GET");
        var authorized = await _authorization.AuthorizeAsync(
            User, resource, new TenantJobRolePermissionRequirement());
        if (authorized.Succeeded)
            results.AddRange(await search());
    }
}
