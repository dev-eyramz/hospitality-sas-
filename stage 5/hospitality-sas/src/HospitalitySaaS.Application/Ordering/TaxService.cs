using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Application.Ordering;

/// <summary>
/// Replaces OrderService's old hardcoded FlatTaxRate. See
/// 026_tax_rates.sql for the scope boundary this stays inside:
/// merchant-configured rates, not a jurisdiction-aware tax engine.
/// </summary>
public class TaxService
{
    private readonly AppDbContext _db;
    private readonly ILogger<TaxService> _logger;

    public TaxService(AppDbContext db, ILogger<TaxService> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Looks up the category-specific rate for this venue if one
    /// exists, otherwise the venue's default (category IS NULL) rate.
    ///
    /// FAIL-SAFE BEHAVIOR WHEN UNCONFIGURED: returns 0%, not an
    /// arbitrary guessed rate. A venue that hasn't configured tax yet
    /// still needs to be able to sell (blocking every order until
    /// someone configures tax would be an operationally harsh failure
    /// mode for a real business), so this defaults to charging no tax
    /// rather than an invented number — but logs a warning EVERY time
    /// this happens, specifically so it surfaces quickly rather than
    /// silently under-collecting tax indefinitely. A real deployment
    /// should alert on this log line, not just record it.
    /// </summary>
    public async Task<decimal> GetApplicableRateAsync(Guid venueId, string? category, CancellationToken ct)
    {
        if (category is not null)
        {
            var categoryRate = await _db.Set<TaxRate>().AsNoTracking()
                .Where(r => r.VenueId == venueId && r.Category == category && r.IsActive)
                .Select(r => (decimal?)r.RatePercentage)
                .FirstOrDefaultAsync(ct);

            if (categoryRate is not null)
                return categoryRate.Value;
        }

        var defaultRate = await _db.Set<TaxRate>().AsNoTracking()
            .Where(r => r.VenueId == venueId && r.Category == null && r.IsActive)
            .Select(r => (decimal?)r.RatePercentage)
            .FirstOrDefaultAsync(ct);

        if (defaultRate is not null)
            return defaultRate.Value;

        _logger.LogWarning("No tax rate configured for venue {VenueId} (category {Category}) — defaulting to 0%. This venue needs tax configured before real transactions.", venueId, category);
        return 0m;
    }
}
