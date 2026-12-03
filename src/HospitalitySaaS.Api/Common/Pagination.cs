using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Common;

/// <summary>
/// Query binding for "page"/"pageSize" query-string params, shared by
/// every list endpoint added in the audit-gap pass. Clamped server-side
/// so a caller can't request an unbounded page size (that was the
/// original bug — "All list endpoints return unbounded" in the audit).
/// </summary>
public class PageRequest
{
    private const int DefaultPageSize = 25;
    private const int MaxPageSize = 100;

    private int _page = 1;
    private int _pageSize = DefaultPageSize;

    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : Math.Min(value, int.MaxValue / MaxPageSize);
    }

    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value switch
        {
            < 1 => DefaultPageSize,
            > MaxPageSize => MaxPageSize,
            _ => value
        };
    }
}

public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public static class PaginationExtensions
{
    /// <summary>
    /// Applies to a query that's already fully filtered/ordered. Runs
    /// the count and the page fetch as two round trips (not one query
    /// with a window function) — simplest thing that's correct, and
    /// list endpoints here aren't hot enough to justify the window-
    /// function version yet.
    /// </summary>
    public static async Task<PagedResult<T>> ToPagedResultAsync<T>(
        this IQueryable<T> query, PageRequest page, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var items = await query
            .Skip((page.Page - 1) * page.PageSize)
            .Take(page.PageSize)
            .ToListAsync(ct);

        return new PagedResult<T>(items, page.Page, page.PageSize, total);
    }
}
