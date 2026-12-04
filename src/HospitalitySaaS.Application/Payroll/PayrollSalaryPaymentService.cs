using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payroll;

public record SalaryBeneficiarySummary(
    Guid StaffMemberId,
    string StaffName,
    Guid? BeneficiaryId,
    string? Provider,
    string? PaypartnerCode,
    string? AccountType,
    string? AccountName,
    string? AccountNumberMasked,
    string? Currency,
    bool IsActive);

public record SalaryBeneficiaryUpdateRequest(
    string PartnerCode,
    string AccountType,
    string AccountName,
    string? AccountNumber,
    string Currency);

public record SalaryPayoutAccountSummary(
    bool Configured,
    string? Provider,
    string? Currency,
    decimal? AvailableBalance,
    string? AccountNumberMasked);

public record SalaryPayoutPartnerSummary(string PaypartnerCode, string AccountType, string? Name);

public record SalaryPayoutItem(
    Guid PayslipId,
    Guid StaffMemberId,
    string StaffName,
    decimal NetPay,
    string CurrencyCode,
    Guid? BeneficiaryId,
    string? AccountNumberMasked,
    Guid? PayoutId,
    string Status,
    string? FailureReason);

public record SalaryPayoutBatch(
    Guid PayrollRunId,
    string RunStatus,
    bool IsPaid,
    string CurrencyCode,
    IReadOnlyList<SalaryPayoutItem> Payments);

public record SalaryPayoutOperationResult(
    bool Success,
    string? Error,
    SalaryPayoutBatch? Batch);

public class PayrollSalaryPaymentService
{
    private readonly AppDbContext _db;
    private readonly TenantPaymentAccountsService _paymentAccounts;
    private readonly PayrollService _payrollService;

    public PayrollSalaryPaymentService(
        AppDbContext db,
        TenantPaymentAccountsService paymentAccounts,
        PayrollService payrollService)
    {
        _db = db;
        _paymentAccounts = paymentAccounts;
        _payrollService = payrollService;
    }

    public async Task<IReadOnlyList<SalaryBeneficiarySummary>> ListBeneficiariesAsync(
        Guid tenantId,
        CancellationToken ct)
    {
        var staff = await _db.StaffMembers.AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .OrderBy(item => item.LastName)
            .ThenBy(item => item.FirstName)
            .Select(item => new { item.Id, item.FirstName, item.LastName })
            .ToListAsync(ct);
        var staffIds = staff.Select(item => item.Id).ToList();
        var beneficiaries = await _db.TenantPaymentBeneficiaries.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && item.StaffMemberId.HasValue
                && staffIds.Contains(item.StaffMemberId.Value))
            .ToListAsync(ct);
        var byStaff = beneficiaries.ToDictionary(item => item.StaffMemberId!.Value);

        return staff.Select(member =>
        {
            byStaff.TryGetValue(member.Id, out var beneficiary);
            return new SalaryBeneficiarySummary(
                member.Id,
                $"{member.FirstName} {member.LastName}".Trim(),
                beneficiary?.Id,
                beneficiary?.Provider,
                beneficiary?.PaypartnerCode,
                beneficiary?.AccountType,
                beneficiary?.AccountName,
                beneficiary?.AccountNumberMasked,
                beneficiary?.Currency,
                beneficiary?.IsActive ?? false);
        }).ToList();
    }

    public async Task<(bool Success, string? Error, SalaryBeneficiarySummary? Beneficiary)> SaveBeneficiaryAsync(
        Guid tenantId,
        Guid staffMemberId,
        SalaryBeneficiaryUpdateRequest request,
        CancellationToken ct)
    {
        var staff = await _db.StaffMembers.AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == staffMemberId, ct);
        if (staff is null)
            return (false, "Staff member not found.", null);

        var existing = await _db.TenantPaymentBeneficiaries
            .FirstOrDefaultAsync(item => item.TenantId == tenantId
                && item.StaffMemberId == staffMemberId, ct);
        var beneficiaryRequest = new TenantPaymentAccountsService.BeneficiaryRequest(
            "salary",
            $"{staff.FirstName} {staff.LastName}".Trim(),
            request.PartnerCode,
            request.AccountType,
            request.AccountName,
            request.AccountNumber,
            request.Currency,
            staffMemberId);

        var saved = existing is null
            ? await _paymentAccounts.CreateBeneficiaryAsync(tenantId, beneficiaryRequest, ct)
            : await _paymentAccounts.UpdateBeneficiaryAsync(tenantId, existing.Id, beneficiaryRequest, ct);
        if (!saved.Success || saved.Beneficiary is null)
            return (false, saved.Error ?? "Salary beneficiary could not be saved.", null);

        if (!saved.Beneficiary.IsActive)
        {
            var activated = await _paymentAccounts.SetBeneficiaryActiveAsync(
                tenantId, saved.Beneficiary.Id, true, ct);
            if (!activated.Success)
                return (false, activated.Error ?? "Salary beneficiary could not be activated.", null);
        }

        return (true, null, new SalaryBeneficiarySummary(
            staff.Id,
            $"{staff.FirstName} {staff.LastName}".Trim(),
            saved.Beneficiary.Id,
            saved.Beneficiary.Provider,
            saved.Beneficiary.PaypartnerCode,
            saved.Beneficiary.AccountType,
            saved.Beneficiary.AccountName,
            saved.Beneficiary.AccountNumberMasked,
            saved.Beneficiary.Currency,
            true));
    }

    public async Task<(bool Success, string? Error)> SetBeneficiaryActiveAsync(
        Guid tenantId,
        Guid staffMemberId,
        bool isActive,
        CancellationToken ct)
    {
        var beneficiary = await _db.TenantPaymentBeneficiaries
            .FirstOrDefaultAsync(item => item.TenantId == tenantId
                && item.StaffMemberId == staffMemberId, ct);
        if (beneficiary is null)
            return (false, "Salary beneficiary not found.");
        return await _paymentAccounts.SetBeneficiaryActiveAsync(
            tenantId, beneficiary.Id, isActive, ct);
    }

    public async Task<IReadOnlyList<SalaryPayoutPartnerSummary>> ListPayoutPartnersAsync(
        Guid tenantId,
        CancellationToken ct)
    {
        var partners = await _paymentAccounts.GetPayoutPartnersAsync(tenantId, ct);
        return partners.Select(item => new SalaryPayoutPartnerSummary(
            item.PaypartnerCode, item.TransType, item.Name)).ToList();
    }

    public async Task<SalaryPayoutAccountSummary?> GetPayoutAccountAsync(
        Guid tenantId,
        CancellationToken ct)
    {
        var payoutBalance = await _paymentAccounts.GetThirdPartyPayoutBalanceAsync(tenantId, ct);
        if (payoutBalance is null)
            return null;
        var account = payoutBalance.UsesDedicatedThirdPartyGateway
            ? null
            : await _paymentAccounts.GetAccountAsync(tenantId, ct);
        return new SalaryPayoutAccountSummary(
            true,
            payoutBalance.Provider,
            payoutBalance.Currency,
            payoutBalance.AvailableBalance ?? payoutBalance.Balance,
            account?.PayoutAccountNumberMasked);
    }

    public async Task<SalaryPayoutBatch?> GetRunPayoutsAsync(
        Guid tenantId,
        Guid payrollRunId,
        CancellationToken ct)
    {
        var run = await _db.PayrollRuns.AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == payrollRunId, ct);
        if (run is null)
            return null;
        var slips = await _db.PayrollPayslips.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.PayrollRunId == payrollRunId)
            .OrderBy(item => item.StaffMemberId)
            .ToListAsync(ct);
        return await BuildBatchAsync(tenantId, run, slips, ct);
    }

    public async Task<SalaryPayoutOperationResult> PayRunAsync(
        Guid tenantId,
        Guid payrollRunId,
        DateOnly paymentDate,
        bool retryFailed,
        string initiatedBy,
        CancellationToken ct)
    {
        var run = await _db.PayrollRuns
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == payrollRunId, ct);
        if (run is null)
            return new SalaryPayoutOperationResult(false, "Payroll run not found.", null);
        if (run.Status == PayrollRunStatus.Paid)
            return new SalaryPayoutOperationResult(true, null,
                await GetRunPayoutsAsync(tenantId, payrollRunId, ct));
        if (run.Status != PayrollRunStatus.Finalized)
            return new SalaryPayoutOperationResult(false, "Only finalized payroll runs can pay salaries.", null);

        var slips = await _db.PayrollPayslips
            .Where(item => item.TenantId == tenantId && item.PayrollRunId == payrollRunId)
            .OrderBy(item => item.StaffMemberId)
            .ToListAsync(ct);
        if (slips.Any(item => item.NetPay < 0m))
            return new SalaryPayoutOperationResult(false, "This payroll run contains a negative net salary amount.", null);
        if (slips.Any(item => item.NetPay > 0m && decimal.Round(item.NetPay, 2) != item.NetPay))
            return new SalaryPayoutOperationResult(false,
                "Salary payout amounts must be rounded to two decimal places before payment.", null);
        if (slips.Any(item => !string.Equals(item.CurrencyCode, run.CurrencyCode, StringComparison.OrdinalIgnoreCase)))
            return new SalaryPayoutOperationResult(false, "Payslip currencies do not match the payroll run currency.", null);

        var currentPayouts = await LoadCurrentPayoutsAsync(tenantId, run.Id, slips, ct);
        foreach (var slip in slips)
        {
            if (!currentPayouts.TryGetValue(slip.Id, out var payout) || payout.Status != "pending")
                continue;
            await _paymentAccounts.RefreshPayoutAsync(tenantId, payout.Id, ct, createAccountingDraft: false);
        }
        currentPayouts = await LoadCurrentPayoutsAsync(tenantId, run.Id, slips, ct);
        foreach (var slip in slips)
        {
            if (currentPayouts.TryGetValue(slip.Id, out var payout)
                && slip.SalaryPayoutId != payout.Id)
                slip.SalaryPayoutId = payout.Id;
        }
        await _db.SaveChangesAsync(ct);

        var staffIds = slips.Where(item => item.NetPay > 0m).Select(item => item.StaffMemberId).Distinct().ToList();
        var staff = await _db.StaffMembers.AsNoTracking()
            .Where(item => item.TenantId == tenantId && staffIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, ct);
        var beneficiaryByStaff = await _db.TenantPaymentBeneficiaries.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && item.StaffMemberId.HasValue
                && staffIds.Contains(item.StaffMemberId.Value))
            .ToDictionaryAsync(item => item.StaffMemberId!.Value, ct);
        var activeVenueIds = await _db.Venues.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.IsActive)
            .Select(item => item.Id)
            .ToListAsync(ct);
        var activeVenueIdSet = activeVenueIds.ToHashSet();

        var payoutCandidates = new List<(PayrollPayslip Slip, TenantPaymentBeneficiary Beneficiary, Guid VenueId, TenantPaymentPayout? PreviousPayout)>();
        foreach (var slip in slips.Where(item => item.NetPay > 0m))
        {
            currentPayouts.TryGetValue(slip.Id, out var currentPayout);
            if (currentPayout?.Status == "successful" || currentPayout?.Status == "pending")
                continue;
            var isRetry = currentPayout is not null;
            if (isRetry && (!retryFailed || !IsRetryableFailure(currentPayout!.Status)))
                continue;
            if (!staff.TryGetValue(slip.StaffMemberId, out var member))
                return new SalaryPayoutOperationResult(false,
                    $"Staff member for payslip {slip.Id} is unavailable in this tenant.", null);
            if (!activeVenueIdSet.Contains(member.VenueId))
                return new SalaryPayoutOperationResult(false,
                    $"{member.FirstName} {member.LastName} is assigned to an inactive venue. Move the employee to an active venue before paying this run.", null);
            if (!beneficiaryByStaff.TryGetValue(member.Id, out var beneficiary)
                || !beneficiary.IsActive
                || !string.Equals(beneficiary.Category, "salary", StringComparison.OrdinalIgnoreCase))
                return new SalaryPayoutOperationResult(false,
                    $"An active salary beneficiary is required for {member.FirstName} {member.LastName}. Configure it in the Salary Beneficiaries tab.", null);
            if (!string.Equals(beneficiary.Currency, run.CurrencyCode, StringComparison.OrdinalIgnoreCase))
                return new SalaryPayoutOperationResult(false,
                    $"{member.FirstName} {member.LastName}'s beneficiary currency does not match the payroll run.", null);
            payoutCandidates.Add((slip, beneficiary, member.VenueId, currentPayout));
        }

        if (payoutCandidates.Count > 0)
        {
            var payoutBalance = await _paymentAccounts.GetThirdPartyPayoutBalanceAsync(tenantId, ct);
            if (payoutBalance is null)
                return new SalaryPayoutOperationResult(false,
                    "The selected payout payment API could not verify its balance. Configure the business-wide payment API or enable a dedicated third-party API, then check the provider account before paying salaries.", null);
            if (!string.Equals(payoutBalance.Currency, run.CurrencyCode, StringComparison.OrdinalIgnoreCase))
                return new SalaryPayoutOperationResult(false,
                    $"Payroll currency {run.CurrencyCode} does not match payout currency {payoutBalance.Currency}.", null);
            if (payoutCandidates.Any(candidate =>
                    !string.Equals(candidate.Beneficiary.Provider, payoutBalance.Provider, StringComparison.OrdinalIgnoreCase)))
                return new SalaryPayoutOperationResult(false,
                    "Every salary beneficiary must use the selected payout provider. Update beneficiaries if the payout API was switched.", null);
            var required = payoutCandidates.Sum(candidate => candidate.Slip.NetPay);
            var available = payoutBalance.AvailableBalance ?? payoutBalance.Balance;
            if (available < required)
                return new SalaryPayoutOperationResult(false,
                    $"Insufficient payout balance. The run needs {required:0.00} {run.CurrencyCode}; available balance is {available:0.00} {run.CurrencyCode}.", null);
        }

        var payoutErrors = new Dictionary<Guid, string>();
        foreach (var candidate in payoutCandidates)
        {
            var idempotencyKey = CreatePayoutIdempotencyKey(
                run.Id, candidate.Slip.Id, candidate.PreviousPayout?.Id);
            var result = await _paymentAccounts.InitiatePayoutAsync(
                tenantId,
                new TenantPaymentAccountsService.PayoutRequest(
                    idempotencyKey,
                    candidate.Slip.NetPay,
                    $"Payroll {run.PeriodStart:yyyy-MM} salary",
                    candidate.VenueId,
                    candidate.Beneficiary.Id),
                initiatedBy,
                ct,
                createAccountingDraft: false,
                isPayrollSalary: true);
            if (result.Payout is not null)
            {
                candidate.Slip.SalaryPayoutId = result.Payout.Id;
                await _db.SaveChangesAsync(ct);
            }
            if (!result.Success && result.Error is not null)
                payoutErrors[candidate.Slip.Id] = result.Error;
        }

        var batch = await GetRunPayoutsAsync(tenantId, payrollRunId, ct);
        if (batch is null)
            return new SalaryPayoutOperationResult(false, "Payroll run could not be reloaded after payout processing.", null);

        batch = batch with
        {
            Payments = batch.Payments.Select(payment =>
                payoutErrors.TryGetValue(payment.PayslipId, out var error)
                    ? payment with { Status = "failed", FailureReason = error }
                    : payment).ToArray()
        };

        if (batch.Payments.All(item => item.Status is "successful" or "not_required"))
        {
            var paid = await _payrollService.MarkPaidAsync(payrollRunId, paymentDate, ct);
            if (!paid.Success)
                return new SalaryPayoutOperationResult(true, paid.Error, batch);
            batch = batch with { RunStatus = PayrollRunStatus.Paid.ToString(), IsPaid = true };
        }

        return new SalaryPayoutOperationResult(true, null, batch);
    }

    private async Task<SalaryPayoutBatch> BuildBatchAsync(
        Guid tenantId,
        PayrollRun run,
        IReadOnlyList<PayrollPayslip> slips,
        CancellationToken ct)
    {
        var payouts = await LoadCurrentPayoutsAsync(tenantId, run.Id, slips, ct);
        var staffIds = slips.Select(item => item.StaffMemberId).Distinct().ToList();
        var staff = await _db.StaffMembers.AsNoTracking()
            .Where(item => item.TenantId == tenantId && staffIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, ct);
        var beneficiaries = await _db.TenantPaymentBeneficiaries.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && item.StaffMemberId.HasValue
                && staffIds.Contains(item.StaffMemberId.Value))
            .ToDictionaryAsync(item => item.StaffMemberId!.Value, ct);

        var payments = slips.Select(slip =>
        {
            staff.TryGetValue(slip.StaffMemberId, out var member);
            beneficiaries.TryGetValue(slip.StaffMemberId, out var beneficiary);
            payouts.TryGetValue(slip.Id, out var payout);
            var status = slip.NetPay <= 0m
                ? "not_required"
                : payout?.Status ?? (beneficiary?.IsActive == true ? "not_started" : "missing_beneficiary");
            return new SalaryPayoutItem(
                slip.Id,
                slip.StaffMemberId,
                member is null ? "Unknown staff member" : $"{member.FirstName} {member.LastName}".Trim(),
                slip.NetPay,
                slip.CurrencyCode,
                beneficiary?.Id,
                beneficiary?.AccountNumberMasked,
                payout?.Id ?? slip.SalaryPayoutId,
                status,
                payout?.FailureReason);
        }).ToList();
        return new SalaryPayoutBatch(run.Id, run.Status.ToString(),
            run.Status == PayrollRunStatus.Paid, run.CurrencyCode, payments);
    }

    private async Task<Dictionary<Guid, TenantPaymentPayout>> LoadCurrentPayoutsAsync(
        Guid tenantId,
        Guid payrollRunId,
        IReadOnlyList<PayrollPayslip> slips,
        CancellationToken ct)
    {
        var payoutIds = slips.Where(item => item.SalaryPayoutId.HasValue)
            .Select(item => item.SalaryPayoutId!.Value).Distinct().ToArray();
        var byId = payoutIds.Length == 0
            ? new Dictionary<Guid, TenantPaymentPayout>()
            : await _db.Set<TenantPaymentPayout>().AsNoTracking()
                .Where(item => item.TenantId == tenantId && payoutIds.Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, ct);

        var fallbackKeys = new List<Guid>();
        foreach (var slip in slips)
        {
            if (!slip.SalaryPayoutId.HasValue)
                fallbackKeys.Add(CreatePayoutIdempotencyKey(payrollRunId, slip.Id, null));
            else if (byId.TryGetValue(slip.SalaryPayoutId.Value, out var payout)
                     && IsRetryableFailure(payout.Status))
                fallbackKeys.Add(CreatePayoutIdempotencyKey(payrollRunId, slip.Id, payout.Id));
        }

        var byKey = fallbackKeys.Count == 0
            ? new Dictionary<Guid, TenantPaymentPayout>()
            : await _db.Set<TenantPaymentPayout>().AsNoTracking()
                .Where(item => item.TenantId == tenantId && fallbackKeys.Contains(item.IdempotencyKey))
                .ToDictionaryAsync(item => item.IdempotencyKey, ct);

        var result = new Dictionary<Guid, TenantPaymentPayout>();
        foreach (var slip in slips)
        {
            if (slip.SalaryPayoutId.HasValue
                && byId.TryGetValue(slip.SalaryPayoutId.Value, out var current))
            {
                result[slip.Id] = current;
                if (IsRetryableFailure(current.Status)
                    && byKey.TryGetValue(CreatePayoutIdempotencyKey(payrollRunId, slip.Id, current.Id), out var retry))
                    result[slip.Id] = retry;
                continue;
            }

            var firstAttemptKey = CreatePayoutIdempotencyKey(payrollRunId, slip.Id, null);
            if (byKey.TryGetValue(firstAttemptKey, out var firstAttempt))
                result[slip.Id] = firstAttempt;
        }
        return result;
    }

    private static bool IsRetryableFailure(string status) =>
        status is "failed" or "expired" or "cancelled";

    private static Guid CreatePayoutIdempotencyKey(Guid payrollRunId, Guid payslipId, Guid? previousPayoutId)
    {
        var seed = previousPayoutId.HasValue
            ? $"{payrollRunId:D}:{payslipId:D}:salary-retry:{previousPayoutId.Value:D}"
            : $"{payrollRunId:D}:{payslipId:D}:salary";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return new Guid(bytes.AsSpan(0, 16));
    }
}
