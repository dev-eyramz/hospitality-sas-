using System.Globalization;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Api.Storefront;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public sealed record CatalogImportPreviewRequest(
    string ImportType, string FileName, Guid? VenueId, List<Dictionary<string, string?>> Rows);

public sealed record CatalogImportRowPreview(
    int RowNumber, string Action, string[] Errors, Dictionary<string, string?> Values);

public sealed record CatalogImportPreviewDto(
    Guid BatchId, string ImportType, string FileName, int TotalRows, int ValidRows, int ErrorRows,
    IReadOnlyList<CatalogImportRowPreview> Rows);

[ApiController]
[Route("api/v1/catalog-imports")]
[Authorize(Roles = "Owner,Manager")]
public sealed class CatalogImportsController : ControllerBase
{
    private const int MaxRows = 500;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> ImportTypes = new(StringComparer.Ordinal)
    {
        "inventory_items", "inventory_categories", "menu_categories", "menu_items",
        "contract_meal_plans", "meal_plan_schedules"
    };

    private readonly AppDbContext _db;
    private readonly TenantStorageQuotaService _storageQuota;
    private readonly ITenantContext _tenantContext;
    private readonly PlatformModuleBillingService _billing;
    private readonly InventoryService _inventory;
    private readonly StorefrontChannelSyncService _channelSync;
    private readonly ContractMealPlanService _mealPlans;
    private readonly MealTypeCatalogService _mealTypes;

    public CatalogImportsController(
        AppDbContext db,
        TenantStorageQuotaService storageQuota,
        ITenantContext tenantContext,
        PlatformModuleBillingService billing,
        InventoryService inventory,
        StorefrontChannelSyncService channelSync,
        ContractMealPlanService mealPlans,
        MealTypeCatalogService mealTypes)
    {
        _db = db;
        _storageQuota = storageQuota;
        _tenantContext = tenantContext;
        _billing = billing;
        _inventory = inventory;
        _channelSync = channelSync;
        _mealPlans = mealPlans;
        _mealTypes = mealTypes;
    }

    [HttpPost("preview")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Preview(CatalogImportPreviewRequest request, CancellationToken ct)
    {
        if (!TryGetTenant(out var tenantId, out var error))
            return BadRequest(new { error });
        if (!ImportTypes.Contains(request.ImportType))
            return BadRequest(new { error = "Choose a supported import type." });
        var fileName = string.IsNullOrWhiteSpace(request.FileName) ? string.Empty : Path.GetFileName(request.FileName);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 200)
            return BadRequest(new { error = "File name must contain 1 to 200 characters." });
        if (request.Rows is null || request.Rows.Count == 0 || request.Rows.Count > MaxRows)
            return BadRequest(new { error = $"Import must contain between 1 and {MaxRows} data rows." });
        if (request.Rows.Any(row => row is null || row.Count == 0 || row.Count > 50
                || row.Any(cell => cell.Key.Length > 80 || cell.Value?.Length > 2000)))
            return BadRequest(new { error = "Each row may contain up to 50 fields, with field names up to 80 and values up to 2000 characters." });
        if (request.Rows.Any(row => row.Keys.Any(string.IsNullOrWhiteSpace)
                || row.Keys.Select(NormalizeKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != row.Count))
            return BadRequest(new { error = "Column headers must be non-empty and unique." });
        var supportedColumns = SupportedColumns(request.ImportType);
        var unsupportedColumns = request.Rows.SelectMany(row => row.Keys)
            .Select(NormalizeKey).Where(key => !supportedColumns.Contains(key))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (unsupportedColumns.Length > 0)
            return BadRequest(new { error = $"Unsupported column(s): {string.Join(", ", unsupportedColumns)}." });

        var access = await EnsureModuleAccessAsync(tenantId, request.ImportType, ct);
        if (access is not null) return Forbid();
        if (NeedsVenue(request.ImportType))
        {
            if (request.VenueId is null || !await _db.Venues.AnyAsync(v => v.Id == request.VenueId, ct))
                return BadRequest(new { error = "Select a venue that belongs to this tenant." });
        }

        var rows = NormalizeRows(request.Rows);
        var previewRows = await ValidateRowsAsync(request.ImportType, request.VenueId, rows, ct);
        var total = previewRows.Count;
        var errors = previewRows.Count(row => row.Errors.Length > 0);
        var batch = new CatalogImportBatch
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            ImportType = request.ImportType,
            FileName = fileName,
            RowsJson = JsonSerializer.Serialize(rows, JsonOptions),
            PreviewJson = JsonSerializer.Serialize(previewRows, JsonOptions),
            TotalRows = total,
            ValidRows = total - errors,
            ErrorRows = errors,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.CatalogImportBatches.Add(batch);
        await _db.SaveChangesAsync(ct);

        return Ok(ToDto(batch, previewRows));
    }

    [HttpPost("{batchId:guid}/apply")]
    public async Task<IActionResult> Apply(Guid batchId, CancellationToken ct)
    {
        if (!TryGetTenant(out var tenantId, out var error))
            return BadRequest(new { error });
        var batch = await _db.CatalogImportBatches.FirstOrDefaultAsync(
            item => item.Id == batchId && item.TenantId == tenantId, ct);
        if (batch is null) return NotFound();
        if (batch.Status != "preview") return Conflict(new { error = "This import has already been applied." });

        var access = await EnsureModuleAccessAsync(tenantId, batch.ImportType, ct);
        if (access is not null) return Forbid();

        var rows = JsonSerializer.Deserialize<List<Dictionary<string, string?>>>(batch.RowsJson, JsonOptions) ?? [];
        var previewRows = await ValidateRowsAsync(batch.ImportType, batch.VenueId, rows, ct);
        if (previewRows.Any(row => row.Errors.Length > 0))
            return Conflict(new { error = "Resolve all preview errors and upload the corrected file before applying." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            if (batch.ImportType == "menu_items")
                await _storageQuota.AcquireTenantWriteLockAsync(tenantId, ct);
            await ApplyRowsAsync(batch, rows, ct);
            batch.Status = "applied";
            batch.AppliedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Ok(new { batch.Id, batch.Status, batch.TotalRows, batch.AppliedAt });
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

    private async Task<string?> EnsureModuleAccessAsync(Guid tenantId, string importType, CancellationToken ct)
    {
        var module = importType.StartsWith("inventory_", StringComparison.Ordinal)
            ? "inventory_stock"
            : importType.StartsWith("menu_", StringComparison.Ordinal)
                ? "menu_catalog"
                : "corporate_meal_portal";
        return await _billing.HasModuleAccessAsync(tenantId, module, ct)
            ? null
            : $"The {module} module is not enabled for this tenant.";
    }

    private async Task<List<CatalogImportRowPreview>> ValidateRowsAsync(
        string importType, Guid? venueId, List<Dictionary<string, string?>> rows, CancellationToken ct)
    {
        var result = new List<CatalogImportRowPreview>(rows.Count);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingCategoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingItemNames = new List<(string Name, string? Sku)>();
        var existingScheduleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeMealTypes = importType == "meal_plan_schedules"
            ? (await _mealTypes.GetActiveCodesAsync(_tenantContext.TenantId ?? Guid.Empty, ct))
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        if (venueId is Guid selectedVenue && importType == "inventory_items")
        {
            var items = await _db.InventoryItems.Where(item => item.VenueId == selectedVenue)
                .Select(item => new { item.Name, item.Sku }).ToListAsync(ct);
            existingItemNames = items.Select(item => (item.Name, item.Sku)).ToList();
            existingSkus = items.Where(item => item.Sku != null).Select(item => item.Sku!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            existingCategoryNames = (await _db.InventoryCategories
                    .Where(category => category.VenueId == selectedVenue)
                    .Select(category => category.Name).ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        else if (venueId is Guid menuVenue && importType == "menu_items")
        {
            var items = await _db.MenuItems.Where(item => item.VenueId == menuVenue)
                .Select(item => new { item.Name, item.Sku }).ToListAsync(ct);
            existingItemNames = items.Select(item => (item.Name, item.Sku)).ToList();
            existingSkus = items.Where(item => item.Sku != null).Select(item => item.Sku!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            existingCategoryNames = (await _db.MenuCategories
                    .Where(category => category.VenueId == menuVenue)
                    .Select(category => category.Name).ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        else if (venueId is Guid categoryVenue && importType is "inventory_categories" or "menu_categories")
        {
            existingCategoryNames = importType == "inventory_categories"
                ? (await _db.InventoryCategories.Where(category => category.VenueId == categoryVenue)
                    .Select(category => category.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : (await _db.MenuCategories.Where(category => category.VenueId == categoryVenue)
                    .Select(category => category.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        else if (importType == "contract_meal_plans")
            existingNames = (await _db.ContractMealPlans.Select(plan => plan.Name).ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        else if (importType == "meal_plan_schedules")
            existingScheduleKeys = (await _db.MealPlanSchedules
                    .Select(schedule => new { schedule.Name, schedule.ValidFrom, schedule.MealType }).ToListAsync(ct))
                .Select(schedule => ScheduleKey(schedule.Name, schedule.ValidFrom,
                    schedule.MealType.ToUpperInvariant()))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var errors = new List<string>();
            var name = Value(row, "name");
            var sku = Value(row, "sku");
            var action = "create";

            switch (importType)
            {
                case "inventory_categories":
                case "menu_categories":
                    if (string.IsNullOrWhiteSpace(name)) errors.Add("Name is required.");
                    else if (!seenKeys.Add(name)) errors.Add("Duplicate category name in this file.");
                    else if (existingCategoryNames.Contains(name))
                        action = importType == "menu_categories" ? "update" : "skip";
                    if (importType == "menu_categories")
                        ValidateInteger(row, "display_order", required: false, minimum: 0, errors);
                    break;
                case "inventory_items":
                    ValidateSkuRow(row, name, sku, seenKeys, existingSkus, errors, ref action);
                    if (!string.IsNullOrWhiteSpace(name) && !seenNames.Add(name))
                        errors.Add("Duplicate inventory item name in this file.");
                    ValidateDecimal(row, "reorder_threshold", required: false, minimum: 0, errors);
                    ValidateDecimal(row, "current_quantity", required: false, minimum: 0, errors);
                    ValidateDecimal(row, "unit_cost", required: false, minimum: 0, errors);
                    ValidateDecimalPrecision(row, "reorder_threshold", 999_999_999.999m, 3, errors);
                    ValidateDecimalPrecision(row, "current_quantity", 999_999_999.999m, 3, errors);
                    ValidateDecimalPrecision(row, "unit_cost", 99_999_999.9999m, 4, errors);
                    if (string.IsNullOrWhiteSpace(Value(row, "unit"))
                        || !Enum.TryParse<StockUnit>(Value(row, "unit"), true, out _))
                        errors.Add("Unit must be Each, G, Kg, Ml, L, Oz, or Lb.");
                    var inventoryCategory = Value(row, "category");
                    if (!string.IsNullOrWhiteSpace(inventoryCategory)
                        && !existingCategoryNames.Contains(inventoryCategory))
                        errors.Add("Category does not exist for this venue; import the category first.");
                    if (!string.IsNullOrWhiteSpace(name)
                        && existingItemNames.Any(item =>
                            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(item.Sku, sku, StringComparison.OrdinalIgnoreCase)))
                        errors.Add("Another inventory item already uses this name; choose a unique name or match its SKU.");
                    break;
                case "menu_items":
                    ValidateSkuRow(row, name, sku, seenKeys, existingSkus, errors, ref action);
                    if (!string.IsNullOrWhiteSpace(name) && !seenNames.Add(name))
                        errors.Add("Duplicate menu item name in this file.");
                    ValidateDecimal(row, "price", required: true, minimum: 0, errors);
                    ValidateDecimalPrecision(row, "price", 99_999_999.99m, 2, errors);
                    var menuCategory = Value(row, "category");
                    if (!string.IsNullOrWhiteSpace(menuCategory)
                        && !existingCategoryNames.Contains(menuCategory))
                        errors.Add("Category does not exist for this venue; import the category first.");
                    var imageUrl = Value(row, "image_url");
                    if (!string.IsNullOrWhiteSpace(imageUrl)
                        && (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var imageUri)
                            || imageUri.Scheme != Uri.UriSchemeHttps || imageUrl.Length > 500))
                        errors.Add("Image URL must be an HTTPS link of at most 500 characters.");
                    if (!string.IsNullOrWhiteSpace(name)
                        && existingItemNames.Any(item =>
                            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(item.Sku, sku, StringComparison.OrdinalIgnoreCase)))
                        errors.Add("Another menu item already uses this name; choose a unique name or match its SKU.");
                    break;
                case "contract_meal_plans":
                    if (string.IsNullOrWhiteSpace(name)) errors.Add("Name is required.");
                    else if (!seenKeys.Add(name)) errors.Add("Duplicate plan name in this file.");
                    else if (existingNames.Contains(name)) action = "update";
                    ValidateDecimal(row, "credit_limit", required: false, minimum: 0, errors);
                    ValidateDecimal(row, "allowance_amount", required: false, minimum: 0, errors);
                    ValidateDecimalPrecision(row, "credit_limit", 9_999_999_999_999.99m, 2, errors);
                    ValidateDecimalPrecision(row, "allowance_amount", 99_999_999.99m, 2, errors);
                    ValidateInteger(row, "cutoff_hours_before", required: true, minimum: 0, errors);
                    ValidateInteger(row, "meal_times_per_week", required: false, minimum: 1, errors);
                    ValidateInteger(row, "meal_times_per_month", required: false, minimum: 1, errors);
                    ValidateBoolean(row, "allow_excess_copay", errors);
                    ValidateBoolean(row, "is_active", errors);
                    if (ContractPlanRequest(row) is { } planRequest
                        && ContractMealPlanService.Validate(planRequest) is { } planError)
                        errors.Add(planError);
                    break;
                case "meal_plan_schedules":
                    var mealType = MealTypeCatalogService.NormalizeCode(Value(row, "meal_type"));
                    if (string.IsNullOrWhiteSpace(name)) errors.Add("Name is required.");
                    if (mealType is null)
                        errors.Add("MealType is required.");
                    else if (!activeMealTypes.Contains(mealType))
                        errors.Add("MealType must match an active meal type in the tenant catalog.");
                    if (!DateOnly.TryParseExact(Value(row, "valid_from"), "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out var validFrom)
                        || !DateOnly.TryParseExact(Value(row, "valid_to"), "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out var validTo))
                        errors.Add("ValidFrom and ValidTo must be ISO dates (YYYY-MM-DD).");
                    else if (validTo < validFrom)
                        errors.Add("ValidTo must be on or after ValidFrom.");
                    else if (existingScheduleKeys.Contains(ScheduleKey(name ?? string.Empty, validFrom,
                                 mealType ?? string.Empty)))
                        action = "update";
                    if (string.IsNullOrWhiteSpace(Value(row, "menu_item_name")))
                        errors.Add("Menu item name is required.");
                    if (!TryDecimal(Value(row, "menu_item_price"), out var price))
                        errors.Add("Menu item price must be a valid number.");
                    else if (price < 0)
                        errors.Add("Menu item price cannot be negative.");
                    if (!string.IsNullOrWhiteSpace(Value(row, "active_days"))
                        && !ContractMealPlanService.TryNormalizeDays(Value(row, "active_days"), out _))
                        errors.Add("ActiveDays must contain valid weekday names.");
                    break;
            }

            result.Add(new CatalogImportRowPreview(index + 2, action, errors.ToArray(), row));
        }

        if (importType == "meal_plan_schedules")
        {
            var groups = rows.Select((row, index) => (row, index))
                .Where(entry => !string.IsNullOrWhiteSpace(Value(entry.row, "name"))
                    && DateOnly.TryParseExact(Value(entry.row, "valid_from"), "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                .GroupBy(entry => ScheduleKey(
                    Value(entry.row, "name")!,
                    DateOnly.ParseExact(Value(entry.row, "valid_from")!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    MealTypeCatalogService.NormalizeCode(Value(entry.row, "meal_type")) ?? string.Empty));
            foreach (var group in groups)
            {
                var consistencyFields = new[] { "valid_to", "active_days", "shift_pattern" };
                if (consistencyFields.Any(field => group.Select(entry => Value(entry.row, field) ?? string.Empty)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
                {
                    foreach (var entry in group)
                    {
                        var current = result[entry.index];
                        result[entry.index] = current with
                        {
                            Errors = current.Errors.Append("Rows for the same schedule must share ValidTo, ActiveDays, and ShiftPattern.")
                                .Distinct(StringComparer.Ordinal).ToArray()
                        };
                    }
                }
            }
        }

        return result;
    }

    private async Task ApplyRowsAsync(
        CatalogImportBatch batch,
        List<Dictionary<string, string?>> rows,
        CancellationToken ct)
    {
        var tenantId = batch.TenantId;
        var venueId = batch.VenueId;
        var now = DateTimeOffset.UtcNow;

        if (batch.ImportType == "inventory_categories")
        {
            foreach (var row in rows)
                if (!await _db.InventoryCategories.AnyAsync(category =>
                        category.VenueId == venueId && category.Name.ToLower() == Value(row, "name")!.ToLower(), ct))
                    _db.InventoryCategories.Add(new InventoryCategory
                    {
                        Id = Guid.NewGuid(), TenantId = tenantId, VenueId = venueId!.Value,
                        Name = Value(row, "name")!.Trim(), CreatedAt = now
                    });
            return;
        }

        if (batch.ImportType == "menu_categories")
        {
            foreach (var row in rows)
            {
                var existing = await _db.MenuCategories.FirstOrDefaultAsync(category =>
                    category.VenueId == venueId && category.Name.ToLower() == Value(row, "name")!.ToLower(), ct);
                var displayOrder = IntegerValue(row, "display_order", existing?.DisplayOrder ?? 0);
                if (existing is null)
                    _db.MenuCategories.Add(new MenuCategory
                    {
                        Id = Guid.NewGuid(), TenantId = tenantId, VenueId = venueId!.Value,
                        Name = Value(row, "name")!.Trim(), DisplayOrder = displayOrder, CreatedAt = now
                    });
                else
                    existing.DisplayOrder = displayOrder;
            }
            return;
        }

        if (batch.ImportType == "inventory_items")
        {
            foreach (var row in rows)
            {
                var sku = Value(row, "sku")!.Trim();
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    candidate => candidate.VenueId == venueId && candidate.Sku != null
                        && candidate.Sku.ToLower() == sku.ToLower(), ct);
                var quantityProvided = !string.IsNullOrWhiteSpace(Value(row, "current_quantity"));
                var categoryId = item?.InventoryCategoryId;
                if (row.ContainsKey("category"))
                {
                    var categoryName = Value(row, "category");
                    categoryId = categoryName is null ? null : await _db.InventoryCategories
                        .Where(category => category.VenueId == venueId && category.Name.ToLower() == categoryName.ToLower())
                        .Select(category => (Guid?)category.Id).FirstOrDefaultAsync(ct);
                }
                if (item is null)
                {
                    item = new InventoryItem
                    {
                        Id = Guid.NewGuid(), TenantId = tenantId, VenueId = venueId!.Value,
                        Name = Value(row, "name")!.Trim(), Sku = sku,
                        Unit = Enum.Parse<StockUnit>(Value(row, "unit")!, true),
                        ReorderThreshold = DecimalValue(row, "reorder_threshold", 0),
                        UnitCost = TryDecimal(Value(row, "unit_cost"), out var unitCost) ? unitCost : null,
                        InventoryCategoryId = categoryId, CreatedAt = now
                    };
                    _db.InventoryItems.Add(item);
                    await _db.SaveChangesAsync(ct);
                }
                else
                {
                    item.Name = Value(row, "name")!.Trim();
                    item.Unit = Enum.Parse<StockUnit>(Value(row, "unit")!, true);
                    item.ReorderThreshold = DecimalValue(row, "reorder_threshold", item.ReorderThreshold);
                    if (TryDecimal(Value(row, "unit_cost"), out var unitCost)) item.UnitCost = unitCost;
                    item.InventoryCategoryId = categoryId;
                    item.IsActive = true;
                    await _db.SaveChangesAsync(ct);
                }

                var initialQuantity = quantityProvided ? DecimalValue(row, "current_quantity", 0) : item.CurrentQuantity;
                var delta = initialQuantity - item.CurrentQuantity;
                if (delta != 0)
                {
                    var movement = await _inventory.AdjustAsync(item.Id,
                        delta > 0 ? StockMovementType.Received : StockMovementType.Adjusted,
                        delta, $"Catalog import {batch.Id}", ct);
                    if (!movement.Success) throw new InvalidOperationException(movement.Error);
                    item.CurrentQuantity = initialQuantity;
                }
            }
            return;
        }

        if (batch.ImportType == "menu_items")
        {
            var categories = await _db.MenuCategories.Where(category => category.VenueId == venueId).ToListAsync(ct);
            foreach (var row in rows)
            {
                var sku = Value(row, "sku")!.Trim();
                var item = await _db.MenuItems.FirstOrDefaultAsync(candidate =>
                    candidate.VenueId == venueId && candidate.Sku != null && candidate.Sku.ToLower() == sku.ToLower(), ct);
                var categoryName = row.ContainsKey("category") ? Value(row, "category") : item?.Category;
                var categoryId = row.ContainsKey("category")
                    ? categories.FirstOrDefault(category =>
                        string.Equals(category.Name, categoryName, StringComparison.OrdinalIgnoreCase))?.Id
                    : item?.MenuCategoryId;
                var imageUrl = Value(row, "image_url");
                if (item is null)
                {
                    item = new MenuItem
                    {
                        Id = Guid.NewGuid(), TenantId = tenantId, VenueId = venueId!.Value,
                        Name = Value(row, "name")!.Trim(), Sku = sku,
                        Description = Value(row, "description"), Category = categoryName, PhotoUrl = imageUrl,
                        MenuCategoryId = categoryId, Price = DecimalValue(row, "price", 0),
                        IsActive = true, IsAvailable = true, CreatedAt = now
                    };
                    _db.MenuItems.Add(item);
                }
                else
                {
                    item.Name = Value(row, "name")!.Trim();
                    if (row.ContainsKey("description")) item.Description = Value(row, "description");
                    item.Category = categoryName;
                    item.MenuCategoryId = categoryId;
                    item.Price = DecimalValue(row, "price", item.Price);
                    if (!string.IsNullOrWhiteSpace(imageUrl)) item.PhotoUrl = imageUrl;
                    item.IsActive = true;
                }
                await _channelSync.StageMenuItemChangeAsync(item, "upsert", ct);
            }
            return;
        }

        if (batch.ImportType == "contract_meal_plans")
        {
            foreach (var row in rows)
            {
                var request = ContractPlanRequest(row)!;
                var existing = await _db.ContractMealPlans.FirstOrDefaultAsync(plan =>
                    plan.Name.ToLower() == request.Name.Trim().ToLower(), ct);
                if (existing is null)
                    await _mealPlans.CreateAsync(tenantId, request, ct);
                else
                    await _mealPlans.UpdateAsync(tenantId, existing.Id, request, ct);
            }
            return;
        }

        if (batch.ImportType == "meal_plan_schedules")
        {
            var grouped = rows.GroupBy(row => ScheduleKey(
                Value(row, "name")!.Trim(),
                DateOnly.Parse(Value(row, "valid_from")!, CultureInfo.InvariantCulture),
                MealTypeCatalogService.NormalizeCode(Value(row, "meal_type"))!));
            foreach (var group in grouped)
            {
                var first = group.First();
                var name = Value(first, "name")!.Trim();
                var validFrom = DateOnly.Parse(Value(first, "valid_from")!, CultureInfo.InvariantCulture);
                var validTo = DateOnly.Parse(Value(first, "valid_to")!, CultureInfo.InvariantCulture);
                var mealType = MealTypeCatalogService.NormalizeCode(Value(first, "meal_type"))!;
                var items = group.Where(row => !string.IsNullOrWhiteSpace(Value(row, "menu_item_name")))
                    .Select(row => new ScheduleMenuItem
                    {
                        Name = Value(row, "menu_item_name")!.Trim(),
                        Price = DecimalValue(row, "menu_item_price", 0),
                        Description = Value(row, "menu_item_description")
                    }).ToList();
                var existing = await _db.MealPlanSchedules.FirstOrDefaultAsync(schedule =>
                    schedule.Name.ToLower() == name.ToLower() && schedule.ValidFrom == validFrom
                    && schedule.MealType.ToUpper() == mealType, ct);
                if (existing is null)
                    _db.MealPlanSchedules.Add(new MealPlanSchedule
                    {
                        Id = Guid.NewGuid(), TenantId = tenantId, Name = name,
                        ValidFrom = validFrom, ValidTo = validTo,
                        ActiveDays = NormalizeScheduleDays(Value(first, "active_days")),
                        MealType = mealType,
                        ShiftPattern = Value(first, "shift_pattern"),
                        MenuItems = items, Status = "DRAFT", CreatedAt = now, UpdatedAt = now
                    });
                else
                {
                    existing.ValidTo = validTo;
                    existing.ActiveDays = NormalizeScheduleDays(Value(first, "active_days") ?? existing.ActiveDays);
                    existing.MealType = mealType;
                    existing.ShiftPattern = Value(first, "shift_pattern");
                    existing.MenuItems = items;
                    existing.Status = "DRAFT";
                    existing.UpdatedAt = now;
                }
            }
        }

    }

    private static CatalogImportPreviewDto ToDto(
        CatalogImportBatch batch, IReadOnlyList<CatalogImportRowPreview> rows) =>
        new(batch.Id, batch.ImportType, batch.FileName, batch.TotalRows, batch.ValidRows, batch.ErrorRows, rows);

    private bool TryGetTenant(out Guid tenantId, out string? error)
    {
        tenantId = _tenantContext.TenantId ?? Guid.Empty;
        error = tenantId == Guid.Empty ? "No tenant resolved for this request." : null;
        return error is null;
    }

    private static bool NeedsVenue(string importType) =>
        importType.StartsWith("inventory_", StringComparison.Ordinal)
        || importType.StartsWith("menu_", StringComparison.Ordinal);

    private static List<Dictionary<string, string?>> NormalizeRows(
        IEnumerable<Dictionary<string, string?>> rows) =>
        rows.Select(row => row.ToDictionary(
            cell => NormalizeKey(cell.Key), cell => string.IsNullOrWhiteSpace(cell.Value) ? null : cell.Value.Trim(),
            StringComparer.OrdinalIgnoreCase)).ToList();

    private static string NormalizeKey(string value) =>
        NormalizeHeader(value);

    private static string NormalizeHeader(string value)
    {
        var result = new StringBuilder();
        var previous = '\0';
        foreach (var character in value.Trim())
        {
            if (char.IsWhiteSpace(character) || character is '-' or '_')
            {
                if (result.Length > 0 && result[^1] != '_') result.Append('_');
            }
            else
            {
                if (char.IsUpper(character) && (char.IsLower(previous) || char.IsDigit(previous))
                    && result.Length > 0 && result[^1] != '_')
                    result.Append('_');
                result.Append(char.ToLowerInvariant(character));
            }
            previous = character;
        }
        return result.ToString().Trim('_');
    }

    private static string ScheduleKey(string name, DateOnly validFrom, string mealType) =>
        $"{name.Trim().ToLowerInvariant()}|{validFrom:yyyy-MM-dd}|{mealType.ToUpperInvariant()}";

    private static string? Value(Dictionary<string, string?> row, string key) =>
        row.TryGetValue(key, out var value) ? value : null;

    private static void ValidateSkuRow(
        Dictionary<string, string?> row, string? name, string? sku,
        HashSet<string> seen, HashSet<string> existing, List<string> errors, ref string action)
    {
        if (string.IsNullOrWhiteSpace(name)) errors.Add("Name is required.");
        if (string.IsNullOrWhiteSpace(sku)) errors.Add("SKU is required; assign one before confirming this row.");
        else if (sku.Length > 100) errors.Add("SKU cannot exceed 100 characters.");
        else if (!seen.Add(sku)) errors.Add("Duplicate SKU in this file.");
        else if (existing.Contains(sku)) action = "update";
    }

    private static void ValidateDecimal(
        Dictionary<string, string?> row, string key, bool required, decimal minimum, List<string> errors)
    {
        var value = Value(row, key);
        if (string.IsNullOrWhiteSpace(value))
        {
            if (required) errors.Add($"{key} is required.");
            return;
        }
        if (!TryDecimal(value, out var parsed) || parsed < minimum)
            errors.Add($"{key} must be a number greater than or equal to {minimum}.");
    }

    private static void ValidateDecimalPrecision(
        Dictionary<string, string?> row, string key, decimal maximum, int decimalPlaces, List<string> errors)
    {
        var value = Value(row, key);
        if (string.IsNullOrWhiteSpace(value) || !TryDecimal(value, out var parsed)) return;
        if (parsed > maximum || decimal.Round(parsed, decimalPlaces) != parsed)
            errors.Add($"{key} supports a maximum of {decimalPlaces} decimal places and value {maximum}.");
    }

    private static void ValidateInteger(
        Dictionary<string, string?> row, string key, bool required, int minimum, List<string> errors)
    {
        var value = Value(row, key);
        if (string.IsNullOrWhiteSpace(value))
        {
            if (required) errors.Add($"{key} is required.");
            return;
        }
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed < minimum)
            errors.Add($"{key} must be a whole number greater than or equal to {minimum}.");
    }

    private static void ValidateBoolean(Dictionary<string, string?> row, string key, List<string> errors)
    {
        var value = Value(row, key);
        if (!string.IsNullOrWhiteSpace(value) && !bool.TryParse(value, out _))
            errors.Add($"{key} must be true or false.");
    }

    private static string NormalizeScheduleDays(string? days) =>
        string.IsNullOrWhiteSpace(days)
            ? "MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY"
            : ContractMealPlanService.TryNormalizeDays(days, out var normalized) ? normalized : days;

    private static bool TryDecimal(string? value, out decimal result) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out result);

    private static decimal DecimalValue(Dictionary<string, string?> row, string key, decimal fallback) =>
        TryDecimal(Value(row, key), out var value) ? value : fallback;

    private static int IntegerValue(Dictionary<string, string?> row, string key, int fallback) =>
        int.TryParse(Value(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static HashSet<string> SupportedColumns(string importType) => importType switch
    {
        "inventory_items" => ["sku", "name", "unit", "current_quantity", "reorder_threshold", "unit_cost", "category"],
        "inventory_categories" => ["name"],
        "menu_categories" => ["name", "display_order"],
        "menu_items" => ["sku", "name", "description", "category", "price", "image_url"],
        "contract_meal_plans" => [
            "name", "description", "entity_type", "billing_mode", "credit_limit", "currency",
            "allowance_amount", "allowance_period", "allow_excess_copay", "cutoff_hours_before",
            "meal_times_per_week", "meal_times_per_month", "active_days", "is_active"
        ],
        "meal_plan_schedules" => [
            "name", "valid_from", "valid_to", "active_days", "meal_type", "shift_pattern",
            "menu_item_name", "menu_item_price", "menu_item_description"
        ],
        _ => []
    };

    private static ContractMealPlanService.SaveContractMealPlanRequest? ContractPlanRequest(
        Dictionary<string, string?> row)
    {
        if (string.IsNullOrWhiteSpace(Value(row, "name"))) return null;
        return new ContractMealPlanService.SaveContractMealPlanRequest(
            Value(row, "name")!.Trim(), Value(row, "description"),
            Value(row, "entity_type") ?? "Corporate", Value(row, "billing_mode") ?? "Prepaid",
            DecimalValue(row, "credit_limit", 0), Value(row, "currency") ?? string.Empty,
            DecimalValue(row, "allowance_amount", 0), Value(row, "allowance_period"),
            bool.TryParse(Value(row, "allow_excess_copay"), out var allowExcess) && allowExcess,
            TryNullableInt(Value(row, "cutoff_hours_before")) ?? -1,
            TryNullableInt(Value(row, "meal_times_per_week")),
            TryNullableInt(Value(row, "meal_times_per_month")),
            Value(row, "active_days") ?? string.Empty,
            !bool.TryParse(Value(row, "is_active"), out var active) || active);
    }

    private static int? TryNullableInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
}
