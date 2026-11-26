using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

internal static class MealBookingSaveChanges
{
    public static async Task SaveAsync(
        AppDbContext db,
        TenantSessionCommandInterceptor sessionInterceptor,
        CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

        await sessionInterceptor.SetLocalSessionVariablesAsync(db.Database.GetDbConnection(), ct);
        sessionInterceptor.SkipPrependForNextCommand();
        await db.SaveChangesAsync(ct);

        if (transaction is not null)
            await transaction.CommitAsync(ct);
    }
}
