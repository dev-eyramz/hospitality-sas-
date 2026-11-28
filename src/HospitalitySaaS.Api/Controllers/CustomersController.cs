using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Customers;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateCustomerDto(string FirstName, string LastName, string? Email, string? Phone, string? Tags, string? Notes, bool EmailMarketingOptIn = false, bool SmsMarketingOptIn = false);
public record UpdateCustomerDto(string? FirstName, string? LastName, string? Email, string? Phone, string? Tags, string? Notes, bool? EmailMarketingOptIn = null, bool? SmsMarketingOptIn = null);
public record SubmitFeedbackDto(int Rating, string? Comment, Guid? OrderId);

[ApiController]
[Route("api/v1/customers")]
[RequireModuleEntitlement("crm_loyalty_giftcards")]
public class CustomersController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly CustomerService _service;

    public CustomersController(AppDbContext db, CustomerService service)
    {
        _db = db;
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search, [FromQuery] string? tag, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.Customers.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.ToLower();
            query = query.Where(c =>
                c.FirstName.ToLower().Contains(term) ||
                c.LastName.ToLower().Contains(term) ||
                (c.Email != null && c.Email.ToLower().Contains(term)) ||
                (c.Phone != null && c.Phone.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(tag))
            query = query.Where(c => c.Tags != null && c.Tags.Contains(tag));

        var result = await query
            .OrderByDescending(c => c.UpdatedAt)
            .Select(c => new
            {
                c.Id, c.FirstName, c.LastName, c.Email, c.Phone,
                c.EmailMarketingOptIn, c.EmailMarketingConsentAt, c.EmailMarketingConsentSource,
                c.SmsMarketingOptIn, c.SmsMarketingConsentAt, c.SmsMarketingConsentSource,
                c.Tags, c.LifetimeValue, c.VisitCount, c.Notes,
                c.CreatedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var customer = await _db.Customers.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
            return NotFound();

        // Fetch feedback for this customer
        var feedback = await _db.CustomerFeedbacks.AsNoTracking()
            .Where(f => f.CustomerId == id)
            .OrderByDescending(f => f.CreatedAt)
            .Select(f => new { f.Id, f.Rating, f.Comment, f.OrderId, f.CreatedAt })
            .ToListAsync(ct);

        return Ok(new
        {
            customer.Id, customer.FirstName, customer.LastName, customer.Email,
            customer.Phone, customer.Tags, customer.LifetimeValue, customer.VisitCount,
            customer.EmailMarketingOptIn, customer.EmailMarketingConsentAt, customer.EmailMarketingConsentSource,
            customer.SmsMarketingOptIn, customer.SmsMarketingConsentAt, customer.SmsMarketingConsentSource,
            customer.Notes, customer.CreatedAt, customer.UpdatedAt,
            Feedback = feedback
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateCustomerDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(
            new CreateCustomerRequest(dto.FirstName, dto.LastName, dto.Email, dto.Phone, dto.Tags, dto.Notes, dto.EmailMarketingOptIn, dto.SmsMarketingOptIn), ct);
        return result.Success ? Ok(new { id = result.CustomerId }) : Conflict(new { error = result.Error });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCustomerDto dto, CancellationToken ct)
    {
        var result = await _service.UpdateAsync(id,
            new UpdateCustomerRequest(dto.FirstName, dto.LastName, dto.Email, dto.Phone, dto.Tags, dto.Notes, dto.EmailMarketingOptIn, dto.SmsMarketingOptIn), ct);
        return result.Success ? Ok() : NotFound(new { error = result.Error });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var result = await _service.DeleteAsync(id, ct);
        return result.Success ? Ok() : NotFound(new { error = result.Error });
    }

    [HttpPost("{id:guid}/feedback")]
    public async Task<IActionResult> SubmitFeedback(Guid id, [FromBody] SubmitFeedbackDto dto, CancellationToken ct)
    {
        var result = await _service.SubmitFeedbackAsync(id, dto.Rating, dto.Comment, dto.OrderId, ct);
        return result.Success ? Ok(new { id = result.CustomerId }) : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Closes "Customer tags / segments" — Tags is a free-text
    /// comma-separated field on Customer (see that entity's doc
    /// comment), not a normalized tags table, so "tag management"
    /// here means what it can honestly mean given that model: every
    /// distinct tag currently in use, with how many customers carry
    /// it. There's no separate tag-definition CRUD (create/rename/
    /// delete a tag as its own entity) — a tag only exists by virtue
    /// of being typed onto at least one customer, same as
    /// menu_items.Category before this round's MenuCategoriesController
    /// gave that an optional richer alternative. Building a real
    /// normalized segments table (with saved-segment definitions,
    /// dynamic membership rules, etc.) is a bigger feature than this
    /// endpoint claims to be.
    /// </summary>
    [HttpGet("tags")]
    public async Task<IActionResult> ListTags(CancellationToken ct)
    {
        var tagStrings = await _db.Customers.AsNoTracking()
            .Where(c => c.Tags != null && c.Tags != "")
            .Select(c => c.Tags!)
            .ToListAsync(ct);

        var counts = tagStrings
            .SelectMany(t => t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Tag = g.Key, CustomerCount = g.Count() })
            .OrderByDescending(t => t.CustomerCount);

        return Ok(counts);
    }

    /// <summary>
    /// Closes "Customer order history" — WITH A REAL CAVEAT: Order has
    /// no CustomerId foreign key (only free-text CustomerName/
    /// CustomerPhone — see ReportingService.GetCustomerReportAsync's
    /// doc comment, which flags the same underlying gap). This matches
    /// on Phone, when the customer has one on file. That's a
    /// best-effort join, not a guaranteed one: a customer who orders
    /// under a different phone (borrowed phone, typo at checkout, no
    /// phone given) won't show up here, and this can't detect that
    /// happened. IsApproximateMatch is always true in the response so
    /// no caller can mistake this for an authoritative order history.
    /// </summary>
    [HttpGet("{id:guid}/orders")]
    public async Task<IActionResult> OrderHistory(Guid id, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
            return NotFound();

        if (string.IsNullOrWhiteSpace(customer.Phone))
            return Ok(new { isApproximateMatch = true, matchedBy = (string?)null, orders = Array.Empty<object>() });

        var result = await _db.Set<Domain.Entities.Order>().AsNoTracking()
            .Where(o => o.CustomerPhone == customer.Phone)
            .OrderByDescending(o => o.PlacedAt)
            .Select(o => new { o.Id, o.OrderNumber, o.VenueId, o.Total, o.PaymentStatus, o.PlacedAt })
            .ToPagedResultAsync(page, ct);

        return Ok(new { isApproximateMatch = true, matchedBy = "Phone", orders = result });
    }
}
