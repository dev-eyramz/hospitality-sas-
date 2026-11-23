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
            Skip = "Set PAYROLL_TEST_CONNECTION_STRING to a disposable PostgreSQL database migrated through 075.";
    }
}

public sealed class PayrollServicePostgresTests
{
    [PayrollPostgresFact]
    public async Task FinalizeRejectsChangedInputsAndIssuesPayslipWhenUnchanged()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYROLL_TEST_CONNECTION_STRING")!;
        var tenantId = Guid.NewGuid();
        var venueId = Guid.NewGuid();
        var staffRoleId = Guid.NewGuid();
        var staffId = Guid.NewGuid();
        var compensationId = Guid.NewGuid();
        var jurisdictionId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var ssnitTypeId = Guid.NewGuid();
        var ssnitAssignmentId = Guid.NewGuid();
        var subdomain = $"payroll-{Guid.NewGuid():N}";

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            var seedCommands = new[]
            {
                ("""
                 INSERT INTO tenants (id, name, subdomain, country_code, currency_code, timezone)
                 VALUES (@tenantId, 'Payroll correctness test', @subdomain, 'GHA', 'GHS', 'Africa/Accra')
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
                }),
                ("""
                 INSERT INTO payroll_jurisdictions
                     (id, tenant_id, country_code, currency_code, tax_year, tax_rules_json, is_active,
                      effective_from, rules_version, status, approved_at)
                 VALUES (@jurisdictionId, @tenantId, 'GHA', 'GHS', 2026, @taxRules::jsonb, TRUE,
                         '2026-09-01', '2026-GHA-1', 'Approved', NOW())
                 """, new[]
                {
                    new NpgsqlParameter("jurisdictionId", jurisdictionId),
                    new NpgsqlParameter("tenantId", tenantId),
                    new NpgsqlParameter("taxRules", PayrollTaxCalculator.Serialize(PayrollTaxCalculator.Ghana2026()))
                }),
                ("""
                 INSERT INTO staff_payroll_profiles
                     (id, tenant_id, staff_member_id, payroll_jurisdiction_id, tax_residency,
                      tax_category, effective_from, updated_at)
                 VALUES (@profileId, @tenantId, @staffId, @jurisdictionId, 'Resident',
                         'Employee', '2026-01-01', NOW())
                 """, new[]
                {
                    new NpgsqlParameter("profileId", profileId),
                    new NpgsqlParameter("tenantId", tenantId),
                    new NpgsqlParameter("staffId", staffId),
                    new NpgsqlParameter("jurisdictionId", jurisdictionId)
                }),
                ("""
                 INSERT INTO payroll_deduction_types
                     (id, tenant_id, code, name, calculation_type, calculation_basis, jurisdiction_id,
                      is_employee_deduction, is_employer_contribution, is_pre_tax)
                 VALUES (@deductionTypeId, @tenantId, 'SSNIT_EMPLOYEE', 'Employee SSNIT', 'Percentage',
                         'BasicPay', @jurisdictionId, TRUE, FALSE, TRUE)
                 """, new[]
                {
                    new NpgsqlParameter("deductionTypeId", ssnitTypeId),
                    new NpgsqlParameter("tenantId", tenantId),
                    new NpgsqlParameter("jurisdictionId", jurisdictionId)
                }),
                ("""
                 INSERT INTO staff_deduction_assignments
                     (id, tenant_id, staff_member_id, deduction_type_id, percentage, effective_from, is_active)
                 VALUES (@assignmentId, @tenantId, @staffId, @deductionTypeId, 5.5, '2026-09-01', TRUE)
                 """, new[]
                {
                    new NpgsqlParameter("assignmentId", ssnitAssignmentId),
                    new NpgsqlParameter("tenantId", tenantId),
                    new NpgsqlParameter("staffId", staffId),
                    new NpgsqlParameter("deductionTypeId", ssnitTypeId)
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
        await service.UpdatePayrollSettingsAsync(40m, 1.5m, false, (int)DayOfWeek.Monday, CancellationToken.None);
        Assert.Equal(DayOfWeek.Monday, (DayOfWeek)(await service.GetPayrollSettingsAsync(CancellationToken.None)).WeekStartDay);

        var created = await service.RunPayrollAsync(
            new RunPayrollRequest(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)),
            CancellationToken.None);
        Assert.True(created.Success, created.Error);

        await db.StaffCompensations
            .Where(item => item.Id == compensationId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.AnnualSalary, 40000m));

        var finalized = await service.FinalizeAsync(created.PayrollRunId!.Value, CancellationToken.None);
        Assert.False(finalized.Success);
        Assert.Contains("changed after", finalized.Error);

        await db.StaffCompensations
            .Where(item => item.Id == compensationId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.AnnualSalary, 36500m));
        await db.PayrollLineItems
            .Where(item => item.PayrollRunId == created.PayrollRunId.Value)
            .ExecuteDeleteAsync();
        await db.PayrollRuns
            .Where(item => item.Id == created.PayrollRunId.Value)
            .ExecuteDeleteAsync();

        var recalculated = await service.RunPayrollAsync(
            new RunPayrollRequest(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)),
            CancellationToken.None);
        Assert.True(recalculated.Success, recalculated.Error);

        var completed = await service.FinalizeAsync(recalculated.PayrollRunId!.Value, CancellationToken.None);
        Assert.True(completed.Success, completed.Error);
        var payslip = await db.PayrollPayslips.AsNoTracking()
            .SingleAsync(item => item.PayrollRunId == recalculated.PayrollRunId.Value);
        Assert.Equal(3041.67m, payslip.GrossPay);
        Assert.Equal(167.29m, payslip.EmployeeDeductions);
        Assert.Equal(2874.38m, (await db.PayrollLineItems.AsNoTracking()
            .SingleAsync(item => item.PayrollRunId == recalculated.PayrollRunId.Value)).TaxableGross);
        Assert.Equal(382.62m, payslip.EmployeeTaxes);
        Assert.Equal(2491.76m, payslip.NetPay);
        Assert.NotNull(payslip.CalculationSnapshotJson);

        var voidFinalized = await service.VoidAsync(recalculated.PayrollRunId.Value, CancellationToken.None);
        Assert.False(voidFinalized.Success);
        Assert.Contains("immutable payslips", voidFinalized.Error);

        var paid = await service.MarkPaidAsync(recalculated.PayrollRunId.Value, CancellationToken.None);
        Assert.True(paid.Success, paid.Error);
    }
}
