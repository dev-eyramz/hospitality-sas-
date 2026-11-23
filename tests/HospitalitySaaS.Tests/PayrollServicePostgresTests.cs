using EFCore.NamingConventions;
using HospitalitySaaS.Application.Payroll;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class PayrollPostgresFactAttribute : FactAttribute
{
    public PayrollPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_TEST_CONNECTION_STRING")))
            Skip = "Set PAYROLL_TEST_CONNECTION_STRING to a disposable PostgreSQL database migrated through 074.";
    }
}

public sealed class PayrollServicePostgresTests
{
    [PayrollPostgresFact]
    public async Task FinalizeRejectsDraftWhenCompensationChangesAfterCalculation()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYROLL_TEST_CONNECTION_STRING")!;
        var tenantId = Guid.NewGuid();
        var venueId = Guid.NewGuid();
        var staffRoleId = Guid.NewGuid();
        var staffId = Guid.NewGuid();
        var compensationId = Guid.NewGuid();
        var subdomain = $"payroll-{Guid.NewGuid():N}";

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            var seedCommands = new[]
            {
                ("""
                 INSERT INTO tenants (id, name, subdomain, currency_code, time_zone)
                 VALUES (@tenantId, 'Payroll correctness test', @subdomain, 'GHS', 'Africa/Accra')
                 """, new[] { new NpgsqlParameter("tenantId", tenantId), new NpgsqlParameter("subdomain", subdomain) }),
                ("""
                 INSERT INTO venues (id, tenant_id, name, venue_type)
                 VALUES (@venueId, @tenantId, 'Payroll test venue', 'Restaurant')
                 """, new[] { new NpgsqlParameter("venueId", venueId), new NpgsqlParameter("tenantId", tenantId) }),
                ("""
                 INSERT INTO staff_roles (id, tenant_id, functional_group, title)
                 VALUES (@staffRoleId, @tenantId, 'Support', 'Payroll test role')
                 """, new[] { new NpgsqlParameter("staffRoleId", staffRoleId), new NpgsqlParameter("tenantId", tenantId) }),
                ("""
                 INSERT INTO staff_members (id, tenant_id, venue_id, staff_role_id, first_name, last_name)
                 VALUES (@staffId, @tenantId, @venueId, @staffRoleId, 'Payroll', 'Test')
                 """, new[]
                {
                    new NpgsqlParameter("staffId", staffId),
                    new NpgsqlParameter("tenantId", tenantId),
                    new NpgsqlParameter("venueId", venueId),
                    new NpgsqlParameter("staffRoleId", staffRoleId)
                }),
                ("""
                 INSERT INTO staff_compensation
                     (id, tenant_id, staff_member_id, pay_type, annual_salary, effective_from)
                 VALUES (@compensationId, @tenantId, @staffId, 'Salary', 36500, '2026-01-01')
                 """, new[]
                {
                    new NpgsqlParameter("compensationId", compensationId),
                    new NpgsqlParameter("tenantId", tenantId),
                    new NpgsqlParameter("staffId", staffId)
                })
            };
            foreach (var (sql, parameters) in seedCommands)
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                command.Parameters.AddRange(parameters);
                await command.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }

        var tenantContext = new TenantContext();
        tenantContext.Set(tenantId, subdomain);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using var db = new AppDbContext(options, tenantContext);
        var service = new PayrollService(db, tenantContext);
        var created = await service.RunPayrollAsync(
            new RunPayrollRequest(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 14)),
            CancellationToken.None);
        Assert.True(created.Success, created.Error);

        await db.StaffCompensations
            .Where(item => item.Id == compensationId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.AnnualSalary, 40000m));

        var finalized = await service.FinalizeAsync(created.PayrollRunId!.Value, CancellationToken.None);
        Assert.False(finalized.Success);
        Assert.Contains("changed after", finalized.Error);
    }
}
