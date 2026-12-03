using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Storefront;

public sealed record StorefrontProductReviewDto(
    Guid Id, int Rating, string? Comment, DateTimeOffset CreatedAt, bool IsMine);

public sealed record StorefrontProductReviewsDto(
    double? AverageRating,
    int RatingCount,
    StorefrontProductReviewDto? MyReview,
    IReadOnlyList<StorefrontProductReviewDto> Reviews);

public enum StorefrontProductReviewFailure { None, ProductUnavailable, CustomerUnavailable }

public sealed record StorefrontProductReviewSaveResult(
    StorefrontProductReviewFailure Failure, StorefrontProductReviewsDto? Reviews);

public sealed class StorefrontProductReviewService
{
    private readonly AppDbContext _db;

    public StorefrontProductReviewService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<StorefrontProductReviewsDto?> GetReviewsAsync(
        Guid menuItemId, Guid? customerAccountId, CancellationToken ct)
    {
        var productIsAvailable = await _db.MenuItems.AsNoTracking()
            .AnyAsync(item => item.Id == menuItemId && item.IsActive && item.IsAvailable, ct);
        if (!productIsAvailable)
            return null;

        var itemReviews = _db.StorefrontProductReviews.AsNoTracking()
            .Where(review => review.MenuItemId == menuItemId);
        var averageRating = await itemReviews
            .Select(review => (double?)review.Rating)
            .AverageAsync(ct);
        var ratingCount = await itemReviews.CountAsync(ct);
        var rows = await itemReviews
            .OrderByDescending(review => review.CreatedAt)
            .ThenByDescending(review => review.Id)
            .Take(50)
            .Select(review => new
            {
                review.Id,
                review.Rating,
                review.Comment,
                review.CreatedAt,
                review.CustomerAccountId
            })
            .ToListAsync(ct);

        var reviews = rows.Select(review => new StorefrontProductReviewDto(
            review.Id, review.Rating, review.Comment, review.CreatedAt,
            customerAccountId == review.CustomerAccountId)).ToArray();
        StorefrontProductReviewDto? myReview = null;
        if (customerAccountId is not null)
            myReview = reviews.FirstOrDefault(review => review.IsMine)
                ?? await itemReviews.Where(review => review.CustomerAccountId == customerAccountId)
                    .Select(review => new StorefrontProductReviewDto(
                        review.Id, review.Rating, review.Comment, review.CreatedAt, true))
                    .FirstOrDefaultAsync(ct);

        return new StorefrontProductReviewsDto(averageRating, ratingCount, myReview, reviews);
    }

    public async Task<StorefrontProductReviewSaveResult> SaveReviewAsync(
        Guid customerAccountId, Guid menuItemId, int rating, string? comment, CancellationToken ct)
    {
        var tenantId = _db.CurrentTenantId;
        if (tenantId == Guid.Empty)
            throw new InvalidOperationException("No tenant resolved for this request.");

        var productIsAvailable = await _db.MenuItems.AsNoTracking()
            .AnyAsync(item => item.Id == menuItemId && item.IsActive && item.IsAvailable, ct);
        if (!productIsAvailable)
            return new(StorefrontProductReviewFailure.ProductUnavailable, null);

        var customerIsActive = await _db.CustomerAccounts.AsNoTracking()
            .AnyAsync(account => account.Id == customerAccountId
                && account.Status == CustomerAccountStatus.Approved
                && account.IsActive, ct);
        if (!customerIsActive)
            return new(StorefrontProductReviewFailure.CustomerUnavailable, null);

        var normalizedComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO storefront_product_reviews
                (id, tenant_id, menu_item_id, customer_account_id, rating, comment)
            VALUES
                ({Guid.NewGuid()}, {tenantId}, {menuItemId}, {customerAccountId}, {rating}, {normalizedComment})
            ON CONFLICT (tenant_id, menu_item_id, customer_account_id)
            DO UPDATE SET
                rating = EXCLUDED.rating,
                comment = EXCLUDED.comment,
                updated_at = NOW()
            """, ct);

        var reviews = await GetReviewsAsync(menuItemId, customerAccountId, ct);
        return new(StorefrontProductReviewFailure.None, reviews);
    }
}
