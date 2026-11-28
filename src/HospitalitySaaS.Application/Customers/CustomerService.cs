using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Customers;

public record CreateCustomerRequest(string FirstName, string LastName, string? Email, string? Phone, string? Tags, string? Notes, bool EmailMarketingOptIn = false, bool SmsMarketingOptIn = false);
public record UpdateCustomerRequest(string? FirstName, string? LastName, string? Email, string? Phone, string? Tags, string? Notes, bool? EmailMarketingOptIn = null, bool? SmsMarketingOptIn = null);
public record CustomerOperationResult(bool Success, string? Error, Guid? CustomerId = null);

/// <summary>
/// Customer profile management — the CRM backbone. Every loyalty
/// account, gift card purchase, feedback, and order can optionally
/// link back to a customer record for lifetime value tracking.
/// </summary>
public class CustomerService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public CustomerService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<CustomerOperationResult> CreateAsync(CreateCustomerRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new CustomerOperationResult(false, "No tenant resolved for this request.");
        if (request.SmsMarketingOptIn && string.IsNullOrWhiteSpace(request.Phone))
            return new CustomerOperationResult(false, "A phone number is required to opt in to SMS marketing.");

        // Deduplicate by email if provided
        if (!string.IsNullOrWhiteSpace(request.Email))
        {
            var existing = await _db.Customers.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Email == request.Email, ct);
            if (existing is not null)
                return new CustomerOperationResult(false, "A customer with this email already exists.", existing.Id);
        }

        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            FirstName = request.FirstName,
            LastName = request.LastName,
            Email = request.Email,
            Phone = request.Phone,
            EmailMarketingOptIn = request.EmailMarketingOptIn,
            EmailMarketingConsentAt = request.EmailMarketingOptIn ? DateTimeOffset.UtcNow : null,
            EmailMarketingConsentSource = request.EmailMarketingOptIn ? "CRM" : null,
            SmsMarketingOptIn = request.SmsMarketingOptIn,
            SmsMarketingConsentAt = request.SmsMarketingOptIn ? DateTimeOffset.UtcNow : null,
            SmsMarketingConsentSource = request.SmsMarketingOptIn ? "CRM" : null,
            Tags = request.Tags,
            Notes = request.Notes,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.Customers.Add(customer);
        await _db.SaveChangesAsync(ct);

        return new CustomerOperationResult(true, null, customer.Id);
    }

    public async Task<CustomerOperationResult> UpdateAsync(Guid customerId, UpdateCustomerRequest request, CancellationToken ct)
    {
        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, ct);
        if (customer is null)
            return new CustomerOperationResult(false, "Customer not found.");

        if (request.SmsMarketingOptIn == true && string.IsNullOrWhiteSpace(request.Phone ?? customer.Phone))
            return new CustomerOperationResult(false, "A phone number is required to opt in to SMS marketing.");

        var now = DateTimeOffset.UtcNow;
        var emailChanged = request.Email is not null
            && !string.Equals(customer.Email, request.Email, StringComparison.OrdinalIgnoreCase);
        var phoneChanged = request.Phone is not null
            && !string.Equals(customer.Phone, request.Phone, StringComparison.Ordinal);
        if (emailChanged && request.EmailMarketingOptIn is null)
        {
            customer.EmailMarketingOptIn = false;
            customer.EmailMarketingConsentAt = now;
            customer.EmailMarketingConsentSource = "ContactChanged";
        }
        if (phoneChanged && request.SmsMarketingOptIn is null)
        {
            customer.SmsMarketingOptIn = false;
            customer.SmsMarketingConsentAt = now;
            customer.SmsMarketingConsentSource = "ContactChanged";
        }
        if (request.FirstName is not null) customer.FirstName = request.FirstName;
        if (request.LastName is not null) customer.LastName = request.LastName;
        if (request.Email is not null) customer.Email = request.Email;
        if (request.Phone is not null) customer.Phone = request.Phone;
        if (request.EmailMarketingOptIn.HasValue
            && (customer.EmailMarketingOptIn != request.EmailMarketingOptIn.Value
                || (emailChanged && request.EmailMarketingOptIn.Value)))
        {
            customer.EmailMarketingOptIn = request.EmailMarketingOptIn.Value;
            customer.EmailMarketingConsentAt = now;
            customer.EmailMarketingConsentSource = "CRM";
        }
        if (request.SmsMarketingOptIn.HasValue
            && (customer.SmsMarketingOptIn != request.SmsMarketingOptIn.Value
                || (phoneChanged && request.SmsMarketingOptIn.Value)))
        {
            customer.SmsMarketingOptIn = request.SmsMarketingOptIn.Value;
            customer.SmsMarketingConsentAt = now;
            customer.SmsMarketingConsentSource = "CRM";
        }
        if (request.Tags is not null) customer.Tags = request.Tags;
        if (request.Notes is not null) customer.Notes = request.Notes;
        customer.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
        return new CustomerOperationResult(true, null, customerId);
    }

    public async Task<CustomerOperationResult> DeleteAsync(Guid customerId, CancellationToken ct)
    {
        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, ct);
        if (customer is null)
            return new CustomerOperationResult(false, "Customer not found.");

        _db.Customers.Remove(customer);
        await _db.SaveChangesAsync(ct);
        return new CustomerOperationResult(true, null, customerId);
    }

    public async Task<CustomerOperationResult> SubmitFeedbackAsync(
        Guid customerId, int rating, string? comment, Guid? orderId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new CustomerOperationResult(false, "No tenant resolved for this request.");

        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct);
        if (customer is null)
            return new CustomerOperationResult(false, "Customer not found.");

        var feedback = new CustomerFeedback
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            CustomerId = customerId,
            OrderId = orderId,
            Rating = rating,
            Comment = comment,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.CustomerFeedbacks.Add(feedback);
        await _db.SaveChangesAsync(ct);
        return new CustomerOperationResult(true, null, feedback.Id);
    }
}
