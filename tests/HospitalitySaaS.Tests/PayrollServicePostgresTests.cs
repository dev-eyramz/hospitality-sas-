using System.Text;
using System.Security.Cryptography;
using EFCore.NamingConventions;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Application.Payroll;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class PayrollPostgresFactAttribute : FactAttribute
{
    public PayrollPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_TEST_CONNECTION_STRING")))
            Skip = "Set PAYROLL_TEST_CONNECTION_STRING to a disposable PostgreSQL database migrated through 110.";
    }
}

[Collection(PostgresIntegrationCollection.Name)]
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
        var wageExpenseAccountId = Guid.NewGuid();
        var employerExpenseAccountId = Guid.NewGuid();
        var taxPayableAccountId = Guid.NewGuid();
        var deductionPayableAccountId = Guid.NewGuid();
        var netPayableAccountId = Guid.NewGuid();
        var paymentAssetAccountId = Guid.NewGuid();
        var foreignJurisdictionId = Guid.NewGuid();
        var fxLossAccountId = Guid.NewGuid();
        var fxGainAccountId = Guid.NewGuid();
        var accrualFxRateId = Guid.NewGuid();
        var paymentFxRateId = Guid.NewGuid();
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
                    new NpgsqlParameter("taxRules", PayrollTaxCalculator.Serialize(PayrollTaxTestRules.Ghana2026()))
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
                 INSERT INTO chart_of_accounts
                     (id, tenant_id, code, name, account_type, normal_balance)
                 VALUES
                     (@wageExpenseId, @tenantId, 'PAY-WAGE', 'Payroll Wage Expense', 'Expense', 'Debit'),
                     (@employerExpenseId, @tenantId, 'PAY-EMPLOYER', 'Employer Contribution Expense', 'Expense', 'Debit'),
                     (@taxPayableId, @tenantId, 'PAY-TAX', 'Employee Tax Payable', 'Liability', 'Credit'),
                     (@deductionPayableId, @tenantId, 'PAY-DEDUCT', 'Employee Deduction Payable', 'Liability', 'Credit'),
                     (@netPayableId, @tenantId, 'PAY-NET', 'Net Wages Payable', 'Liability', 'Credit'),
                     (@paymentAssetId, @tenantId, 'PAY-CASH', 'Payroll Cash', 'Asset', 'Debit');
                 INSERT INTO accounting_periods
                     (tenant_id, venue_id, period_start, period_end, status)
                 VALUES (@tenantId, NULL, '2026-01-01', '2026-12-31', 'Open');
                 """, new[]
                {
                    new NpgsqlParameter("wageExpenseId", wageExpenseAccountId),
                    new NpgsqlParameter("employerExpenseId", employerExpenseAccountId),
                    new NpgsqlParameter("taxPayableId", taxPayableAccountId),
                    new NpgsqlParameter("deductionPayableId", deductionPayableAccountId),
                    new NpgsqlParameter("netPayableId", netPayableAccountId),
                    new NpgsqlParameter("paymentAssetId", paymentAssetAccountId),
                    new NpgsqlParameter("tenantId", tenantId)
                }),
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
        db.PayrollAccountMappings.Add(new PayrollAccountMapping
        {
            TenantId = tenantId,
            WageExpenseAccountId = wageExpenseAccountId,
            EmployerContributionExpenseAccountId = employerExpenseAccountId,
            EmployeeTaxPayableAccountId = taxPayableAccountId,
            EmployeeDeductionPayableAccountId = deductionPayableAccountId,
            NetPayableAccountId = netPayableAccountId,
            PaymentAssetAccountId = paymentAssetAccountId,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(CancellationToken.None);
        await service.UpdatePayrollSettingsAsync(40m, 1.5m, false, (int)DayOfWeek.Monday, CancellationToken.None);
        Assert.Equal(DayOfWeek.Monday, (DayOfWeek)(await service.GetPayrollSettingsAsync(CancellationToken.None)).WeekStartDay);
        var seededCompensation = await db.StaffCompensations.AsNoTracking()
            .SingleAsync(item => item.Id == compensationId);
        Assert.Equal(PayType.Salary, seededCompensation.PayType);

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
        var lineItem = await db.PayrollLineItems.AsNoTracking()
            .SingleAsync(item => item.PayrollRunId == recalculated.PayrollRunId.Value);
        Assert.Equal(2874.38m, lineItem.TaxableGross);
        Assert.Contains("SSNIT_EMPLOYEE", lineItem.DeductionsSnapshotJson);
        Assert.Equal(382.62m, payslip.EmployeeTaxes);
        Assert.Equal(2491.76m, payslip.NetPay);
        Assert.NotNull(payslip.CalculationSnapshotJson);
        var pdf = Encoding.ASCII.GetString(payslip.PdfContent!);
        Assert.StartsWith("%PDF-1.4", pdf);
        Assert.EndsWith("%%EOF\n", pdf);
        Assert.Equal(
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payslip.PdfContent!)),
            payslip.PdfSha256);
        await using (var auditConnection = new NpgsqlConnection(connectionString))
        {
            await auditConnection.OpenAsync();
            await using var auditCommand = new NpgsqlCommand(
                "SELECT new_data ? 'pdf_content' FROM audit_logs WHERE table_name = 'payroll_payslips' AND row_id = @payslipId AND operation = 'INSERT'",
                auditConnection);
            auditCommand.Parameters.AddWithValue("payslipId", payslip.Id);
            var pdfAudited = await auditCommand.ExecuteScalarAsync();
            Assert.NotNull(pdfAudited);
            Assert.False((bool)pdfAudited);
        }
        var accrualJournalId = await db.PayrollRuns.AsNoTracking()
            .Where(run => run.Id == recalculated.PayrollRunId.Value)
            .Select(run => run.JournalEntryId)
            .SingleAsync();
        Assert.NotNull(accrualJournalId);
        var accrualJournal = await db.JournalEntries.AsNoTracking()
            .SingleAsync(entry => entry.Id == accrualJournalId!.Value);
        Assert.Equal("payroll_accrual", accrualJournal.SourceType);
        Assert.Equal("Posted", accrualJournal.Status);
        Assert.Equal(3041.67m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == accrualJournal.Id)
            .SumAsync(line => line.Debit));
        Assert.Equal(3041.67m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == accrualJournal.Id)
            .SumAsync(line => line.Credit));

        var retryRun = await db.PayrollRuns.SingleAsync(run => run.Id == recalculated.PayrollRunId.Value);
        retryRun.Status = PayrollRunStatus.Draft;
        retryRun.Version++;
        await db.SaveChangesAsync();
        var voidWithPostedJournal = await service.VoidAsync(retryRun.Id, CancellationToken.None);
        Assert.False(voidWithPostedJournal.Success);
        Assert.Contains("posted accrual journal", voidWithPostedJournal.Error);
        retryRun.Status = PayrollRunStatus.Finalized;
        retryRun.Version++;
        await db.SaveChangesAsync();

        var voidFinalized = await service.VoidAsync(recalculated.PayrollRunId.Value, CancellationToken.None);
        Assert.False(voidFinalized.Success);
        Assert.Contains("immutable payslips", voidFinalized.Error);

        var fakeGateway = new TestPaymentGateway
        {
            PayoutAvailableBalance = 1_000m,
            PayoutResult = new GatewayPayoutResult(false, "failed", "Not enough balance", null)
        };
        var gatewayFactory = new TestPaymentGatewayFactory(fakeGateway);
        db.TenantPaymentGatewayConfigs.Add(new TenantPaymentGatewayConfig
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Provider = PaymentGatewayProvider.Eganow,
            ConfigurationPurpose = "collection",
            ServiceLabel = string.Empty,
            ApiUsername = "collection-user",
            ApiPassword = "collection-password",
            XAuth = "collection-xauth",
            ApiBaseUrl = "https://gateway.test",
            WebhookUrl = "https://test.invalid/collection-callback",
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        var thirdPartyGatewayConfig = new TenantPaymentGatewayConfig
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Provider = PaymentGatewayProvider.Paystack,
            ConfigurationPurpose = "third_party",
            ServiceLabel = string.Empty,
            ApiUsername = "test-user",
            ApiPassword = "test-password",
            WebhookUrl = "https://test.invalid/paystack-callback",
            IsActive = false,
            IsThirdPartyPaymentActive = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.TenantPaymentGatewayConfigs.Add(thirdPartyGatewayConfig);
        await db.SaveChangesAsync();

        var paymentAccounts = new TenantPaymentAccountsService(
            db, gatewayFactory, new TestDataProtectionProvider());
        var salaryPayments = new PayrollSalaryPaymentService(db, paymentAccounts, service);
        var defaultRouteBeneficiary = await paymentAccounts.CreateBeneficiaryAsync(
            tenantId,
            new TenantPaymentAccountsService.BeneficiaryRequest(
                "supplier", "Default route test", "test-bank", "bank", "Default route test",
                "5550101", "GHS"),
            CancellationToken.None);
        Assert.True(defaultRouteBeneficiary.Success, defaultRouteBeneficiary.Error);
        Assert.Equal("eganow", defaultRouteBeneficiary.Beneficiary!.Provider);

        thirdPartyGatewayConfig.IsThirdPartyPaymentActive = true;
        await db.SaveChangesAsync();
        var missingBeneficiary = await salaryPayments.PayRunAsync(
            tenantId, recalculated.PayrollRunId.Value, new DateOnly(2026, 10, 31),
            retryFailed: false, "test-accountant", CancellationToken.None);
        Assert.False(missingBeneficiary.Success);
        Assert.Contains("salary beneficiary", missingBeneficiary.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PayrollRunStatus.Finalized,
            (await db.PayrollRuns.AsNoTracking().SingleAsync(run => run.Id == recalculated.PayrollRunId.Value)).Status);
        Assert.Equal(0, fakeGateway.PayoutCalls);

        var beneficiary = await paymentAccounts.CreateBeneficiaryAsync(
            tenantId,
            new TenantPaymentAccountsService.BeneficiaryRequest(
                "salary", "Payroll Test", "test-bank", "bank", "Payroll Test",
                "5550100", "GHS", staffId),
            CancellationToken.None);
        Assert.True(beneficiary.Success, beneficiary.Error);
        Assert.Equal("paystack", beneficiary.Beneficiary!.Provider);
        var listedBeneficiaries = await salaryPayments.ListBeneficiariesAsync(tenantId, CancellationToken.None);
        Assert.Single(listedBeneficiaries);
        Assert.Equal(beneficiary.Beneficiary.Id, listedBeneficiaries[0].BeneficiaryId);

        var insufficientBalance = await salaryPayments.PayRunAsync(
            tenantId, recalculated.PayrollRunId.Value, new DateOnly(2026, 10, 31),
            retryFailed: false, "test-accountant", CancellationToken.None);
        Assert.False(insufficientBalance.Success);
        Assert.Contains("Insufficient payout balance", insufficientBalance.Error);
        Assert.Equal(0, fakeGateway.PayoutCalls);

        fakeGateway.PayoutAvailableBalance = 10_000m;
        var failedPayout = await salaryPayments.PayRunAsync(
            tenantId, recalculated.PayrollRunId.Value, new DateOnly(2026, 10, 31),
            retryFailed: false, "test-accountant", CancellationToken.None);
        Assert.True(failedPayout.Success, failedPayout.Error);
        Assert.False(failedPayout.Batch!.IsPaid);
        Assert.Equal("failed", Assert.Single(failedPayout.Batch.Payments).Status);
        Assert.Equal(PayrollRunStatus.Finalized,
            (await db.PayrollRuns.AsNoTracking().SingleAsync(run => run.Id == recalculated.PayrollRunId.Value)).Status);
        Assert.Equal(1, fakeGateway.PayoutCalls);

        fakeGateway.PayoutResult = new GatewayPayoutResult(true, "successful", null, "provider-success");
        var retriedPayout = await salaryPayments.PayRunAsync(
            tenantId, recalculated.PayrollRunId.Value, new DateOnly(2026, 10, 31),
            retryFailed: true, "test-accountant", CancellationToken.None);
        Assert.True(retriedPayout.Success, retriedPayout.Error);
        Assert.True(retriedPayout.Batch!.IsPaid);
        Assert.Equal("successful", Assert.Single(retriedPayout.Batch.Payments).Status);
        Assert.Equal(2, fakeGateway.PayoutCalls);
        Assert.Equal(PaymentGatewayProvider.Paystack, gatewayFactory.LastCreatedProvider);
        var payoutRecords = await db.Set<TenantPaymentPayout>().AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.BeneficiaryId == beneficiary.Beneficiary.Id)
            .OrderBy(item => item.CreatedAt)
            .ToListAsync();
        Assert.Equal(2, payoutRecords.Count);
        Assert.All(payoutRecords, item => Assert.Equal(thirdPartyGatewayConfig.Id, item.GatewayConfigId));
        Assert.NotEqual(payoutRecords[0].IdempotencyKey, payoutRecords[1].IdempotencyKey);
        Assert.Contains(payoutRecords, item => item.Status == "failed");
        Assert.Contains(payoutRecords, item => item.Status == "successful");

        var repeatedPayout = await salaryPayments.PayRunAsync(
            tenantId, recalculated.PayrollRunId.Value, new DateOnly(2026, 10, 31),
            retryFailed: true, "test-accountant", CancellationToken.None);
        Assert.True(repeatedPayout.Batch!.IsPaid);
        Assert.Equal(2, fakeGateway.PayoutCalls);
        var paidPayslip = await db.PayrollPayslips.AsNoTracking()
            .SingleAsync(item => item.PayrollRunId == recalculated.PayrollRunId.Value);
        Assert.NotNull(paidPayslip.SalaryPayoutId);
        var paymentJournalId = await db.PayrollRuns.AsNoTracking()
            .Where(run => run.Id == recalculated.PayrollRunId.Value)
            .Select(run => run.PaymentJournalEntryId)
            .SingleAsync();
        Assert.NotNull(paymentJournalId);
        Assert.Equal(2491.76m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == paymentJournalId.Value)
            .SumAsync(line => line.Debit));
        Assert.Equal(2491.76m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == paymentJournalId.Value)
            .SumAsync(line => line.Credit));

        var originalJurisdiction = await db.PayrollJurisdictions.AsNoTracking()
            .SingleAsync(jurisdiction => jurisdiction.Id == jurisdictionId);
        db.PayrollJurisdictions.Add(new PayrollJurisdiction
        {
            Id = foreignJurisdictionId,
            TenantId = tenantId,
            CountryCode = "GBR",
            RegionCode = "ENG",
            CurrencyCode = "GBP",
            TaxYear = 2026,
            TaxRulesJson = originalJurisdiction.TaxRulesJson,
            IsActive = true,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            RulesVersion = "fx-test",
            Status = PayrollJurisdictionStatus.Approved,
            ApprovedAt = DateTimeOffset.UtcNow,
            ApprovedByUserId = tenantId
        });
        var profile = await db.StaffPayrollProfiles.SingleAsync(item => item.Id == profileId);
        profile.PayrollJurisdictionId = foreignJurisdictionId;
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        await using (var fxConnection = new NpgsqlConnection(connectionString))
        {
            await fxConnection.OpenAsync();
            await using var transaction = await fxConnection.BeginTransactionAsync();
            var fxSetup = new NpgsqlCommand(
                """
                INSERT INTO chart_of_accounts
                    (id, tenant_id, code, name, account_type, normal_balance)
                VALUES
                    (@fxLossId, @tenantId, 'PAY-FX-LOSS', 'Payroll FX Loss', 'Expense', 'Debit'),
                    (@fxGainId, @tenantId, 'PAY-FX-GAIN', 'Payroll FX Gain', 'Revenue', 'Credit');
                UPDATE tenant_finance_settings
                SET realized_fx_loss_account_id = @fxLossId,
                    realized_fx_gain_account_id = @fxGainId
                WHERE tenant_id = @tenantId;
                INSERT INTO tenant_exchange_rates
                    (id, tenant_id, source_currency_code, target_currency_code, rate, effective_from,
                     status, rate_source, created_by_user_id, reviewed_by_user_id, reviewed_at)
                VALUES
                    (@accrualRateId, @tenantId, 'GBP', 'GHS', 15.00000000, '2026-10-31',
                     'Approved', 'Payroll integration test', @tenantId, @tenantId, NOW()),
                    (@paymentRateId, @tenantId, 'GBP', 'GHS', 16.00000000, '2026-11-15',
                     'Approved', 'Payroll integration test', @tenantId, @tenantId, NOW());
                """,
                fxConnection,
                transaction);
            fxSetup.Parameters.AddWithValue("fxLossId", fxLossAccountId);
            fxSetup.Parameters.AddWithValue("fxGainId", fxGainAccountId);
            fxSetup.Parameters.AddWithValue("tenantId", tenantId);
            fxSetup.Parameters.AddWithValue("accrualRateId", accrualFxRateId);
            fxSetup.Parameters.AddWithValue("paymentRateId", paymentFxRateId);
            await fxSetup.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }

        var foreignRunResult = await service.RunPayrollAsync(
            new RunPayrollRequest(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), "GBP"),
            CancellationToken.None);
        Assert.True(foreignRunResult.Success, foreignRunResult.Error);
        var foreignRun = await db.PayrollRuns.SingleAsync(run => run.Id == foreignRunResult.PayrollRunId);
        Assert.Equal("GBP", foreignRun.CurrencyCode);
        Assert.Equal("GHS", foreignRun.BaseCurrencyCode);
        Assert.Equal(15m, foreignRun.AccrualFxRate);
        Assert.Equal(accrualFxRateId, foreignRun.AccrualFxRateId);
        var accrualKey = new Guid(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{foreignRun.Id:D}:payroll:accrual")).AsSpan(0, 16));
        var financeService = new FinanceService(db, tenantContext);
        var orphanedAccrual = await financeService.CreatePayrollJournalDraftAsync(
            new CreateJournalDraftRequest(
                accrualKey,
                foreignRun.PeriodEnd,
                null,
                "Simulated payroll accrual after interrupted finalization",
                [
                    new JournalLineRequest(wageExpenseAccountId, 45625.05m, 0m, "Gross payroll expense"),
                    new JournalLineRequest(taxPayableAccountId, 0m, 5739.30m, "Employee tax withholding payable"),
                    new JournalLineRequest(deductionPayableAccountId, 0m, 2509.35m, "Employee deductions payable"),
                    new JournalLineRequest(netPayableAccountId, 0m, 37376.40m, "Net wages payable")
                ]),
            CancellationToken.None);
        Assert.True(orphanedAccrual.Success, orphanedAccrual.Error);
        var orphanedAccrualPosted = await financeService.PostJournalAsync(
            orphanedAccrual.Id!.Value, CancellationToken.None);
        Assert.True(orphanedAccrualPosted.Success, orphanedAccrualPosted.Error);

        var foreignFinalized = await service.FinalizeAsync(foreignRun.Id, CancellationToken.None);
        Assert.True(foreignFinalized.Success, foreignFinalized.Error);

        var foreignAccrualJournalId = foreignRun.JournalEntryId!.Value;
        Assert.Equal(orphanedAccrual.Id, foreignRun.JournalEntryId);
        Assert.Equal(37376.40m, foreignRun.AccruedNetPayableBaseAmount);
        Assert.Equal(1, await db.JournalEntries.AsNoTracking()
            .CountAsync(entry => entry.IdempotencyKey == accrualKey));
        Assert.Equal(45625.05m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == foreignAccrualJournalId)
            .SumAsync(line => line.Debit));
        Assert.Equal(45625.05m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == foreignAccrualJournalId)
            .SumAsync(line => line.Credit));

        var paymentKey = new Guid(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{foreignRun.Id:D}:payroll:payment")).AsSpan(0, 16));
        var foreignPaid = await service.MarkPaidAsync(
            foreignRun.Id, new DateOnly(2026, 11, 15), CancellationToken.None);
        Assert.True(foreignPaid.Success, foreignPaid.Error);
        Assert.Equal(16m, foreignRun.PaymentFxRate);
        Assert.Equal(paymentFxRateId, foreignRun.PaymentFxRateId);
        Assert.Equal(2491.76m, foreignRun.PaymentFxDifferenceBaseAmount);
        var foreignPaymentJournalId = foreignRun.PaymentJournalEntryId!.Value;
        Assert.Equal(2491.76m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == foreignPaymentJournalId &&
                           line.AccountId == fxLossAccountId)
            .SumAsync(line => line.Debit));
        Assert.Equal(1, await db.JournalEntries.AsNoTracking()
            .CountAsync(entry => entry.IdempotencyKey == paymentKey));
        Assert.Equal(39868.16m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == foreignPaymentJournalId)
            .SumAsync(line => line.Debit));
        Assert.Equal(39868.16m, await db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntryId == foreignPaymentJournalId)
            .SumAsync(line => line.Credit));
        foreignRun.Status = PayrollRunStatus.Finalized;
        foreignRun.PaymentJournalEntryId = null;
        foreignRun.PaidAt = null;
        foreignRun.Version++;
        await db.SaveChangesAsync();
        var recoveredPayment = await service.MarkPaidAsync(
            foreignRun.Id, new DateOnly(2026, 11, 16), CancellationToken.None);
        Assert.True(recoveredPayment.Success, recoveredPayment.Error);
        Assert.Equal(foreignPaymentJournalId, foreignRun.PaymentJournalEntryId);
        Assert.Equal(new DateOnly(2026, 11, 15), foreignRun.PaymentDate);
        Assert.Equal(1, await db.JournalEntries.AsNoTracking()
            .CountAsync(entry => entry.IdempotencyKey == paymentKey));
    }

    private sealed class TestPaymentGatewayFactory(TestPaymentGateway gateway) : IPaymentGatewayFactory
    {
        public PaymentGatewayProvider? LastCreatedProvider { get; private set; }

        public Task<IPaymentGateway> GetGatewayAsync(Guid tenantId, CancellationToken ct)
            => Task.FromResult<IPaymentGateway>(gateway);

        public IPaymentGateway CreateGateway(PaymentGatewayProvider provider, PluggableGatewayConfig config)
        {
            LastCreatedProvider = provider;
            return gateway;
        }

        public Task<IPaymentGateway?> GetPluggableGatewayAsync(
            Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct)
        {
            LastCreatedProvider = provider;
            return Task.FromResult<IPaymentGateway?>(gateway);
        }

        public Task<IReadOnlyList<TenantPluggableGateway>> GetPluggableGatewaysAsync(
            Guid tenantId, PaymentGatewayProvider provider, CancellationToken ct)
        {
            LastCreatedProvider = provider;
            return Task.FromResult<IReadOnlyList<TenantPluggableGateway>>(
                [new TenantPluggableGateway(Guid.Empty, "collection", gateway)]);
        }
    }

    private sealed class TestPaymentGateway : IPaymentGateway
    {
        public decimal PayoutAvailableBalance { get; set; }
        public GatewayPayoutResult PayoutResult { get; set; } =
            new(true, "successful", null, "provider-success");
        public int PayoutCalls { get; private set; }

        public Task<PaymentIntentResult> CreatePaymentIntentAsync(
            decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct)
            => throw new NotSupportedException();

        public Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct)
            => throw new NotSupportedException();

        public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader) => null;

        public Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(
            string providerPaymentIntentId, CancellationToken ct)
            => Task.FromResult<PaymentStatusCheckResult?>(null);

        public Task<IReadOnlyList<PaymentPartner>> GetPartnersAsync(
            string countryCode, bool forPayout, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PaymentPartner>>(
                [new PaymentPartner("test-bank", "bank", "Test Bank")]);

        public Task<AccountBalances?> GetAccountBalancesAsync(CancellationToken ct)
            => Task.FromResult<AccountBalances?>(new AccountBalances(
                "collection-account", 0m, "GHS", "payout-account",
                PayoutAvailableBalance, "GHS", 0m, PayoutAvailableBalance));

        public Task<GatewayPayoutResult> InitiatePayoutAsync(
            GatewayPayoutRequest request, CancellationToken ct)
        {
            PayoutCalls++;
            return Task.FromResult(PayoutResult);
        }
    }

    private sealed class TestDataProtectionProvider : IDataProtectionProvider
    {
        public IDataProtector CreateProtector(string purpose) => new TestDataProtector();
    }

    private sealed class TestDataProtector : IDataProtector
    {
        private const string Prefix = "test-protected:";

        public byte[] Protect(byte[] plaintext)
            => Encoding.UTF8.GetBytes(Prefix + Convert.ToBase64String(plaintext));

        public byte[] Unprotect(byte[] protectedData)
        {
            var value = Encoding.UTF8.GetString(protectedData);
            if (!value.StartsWith(Prefix, StringComparison.Ordinal))
                throw new CryptographicException("Invalid test-protected value.");
            return Convert.FromBase64String(value[Prefix.Length..]);
        }

        public IDataProtector CreateProtector(string purpose) => this;
    }
}
