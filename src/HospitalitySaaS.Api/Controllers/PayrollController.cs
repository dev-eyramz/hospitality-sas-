using HospitalitySaaS.Application.Payroll;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Security.Cryptography;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record RunPayrollDto(DateOnly PeriodStart, DateOnly PeriodEnd, string? CurrencyCode = null);
public record MarkPayrollPaidDto(DateOnly PaymentDate);
public record PayPayrollSalariesDto(DateOnly PaymentDate, bool RetryFailed = false);
public record SetPayrollSalaryBeneficiaryActiveDto(bool IsActive);
public record UpdatePayrollRunDto(DateOnly? PeriodStart, DateOnly? PeriodEnd);
public record UpdatePayrollSettingsDto(
    decimal OvertimeThresholdHours,
    decimal OvertimeMultiplier,
    bool IncludeTipsInPayroll,
    int WeekStartDay = 0,
    decimal? MinimumRestHours = null);
public record CreatePayrollJurisdictionDto(
    string CountryCode,
    string? RegionCode,
    string CurrencyCode,
    int TaxYear,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string RulesVersion,
    string? SourceUrl,
    string? TaxRulesJson);
public record CreateStaffPayrollProfileDto(
    Guid PayrollJurisdictionId,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] PayrollTaxResidency TaxResidency,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] PayrollTaxCategory TaxCategory,
    bool IsJuniorStaff,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo);
public record CloseStaffPayrollProfileDto(DateOnly EffectiveTo);
public record CreatePayrollDeductionTypeDto(
    string Code,
    string Name,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] PayrollDeductionCalculationType CalculationType,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] PayrollDeductionBasis CalculationBasis,
    Guid? JurisdictionId,
    bool IsEmployeeDeduction,
    bool IsEmployerContribution,
    bool IsPreTax);
public record CreateStaffDeductionAssignmentDto(
    Guid DeductionTypeId,
    decimal? FixedAmount,
    decimal? Percentage,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo);
public record CreatePayrollFilingBatchDto(
    Guid JurisdictionId,
    string FilingType,
    DateOnly PeriodStart,
    DateOnly PeriodEnd);
public record SubmitPayrollFilingBatchDto(string SubmissionReference);
public record UpdatePayrollAccountMappingDto(
    Guid WageExpenseAccountId,
    Guid EmployerContributionExpenseAccountId,
    Guid EmployeeTaxPayableAccountId,
    Guid EmployeeDeductionPayableAccountId,
    Guid NetPayableAccountId,
    Guid PaymentAssetAccountId);

/// <summary>
/// Payroll access is governed by the tenant job-role policy so assigned
/// Payroll/HR staff can perform payroll workflows.
/// </summary>
[ApiController]
[Route("api/v1/payroll")]
[Authorize]
[RequireModuleEntitlement("payroll_compliance")]
public class PayrollController : ControllerBase
{
    private readonly PayrollService _payrollService;
    private readonly PayrollSalaryPaymentService _salaryPaymentService;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public PayrollController(
        PayrollService payrollService,
        PayrollSalaryPaymentService salaryPaymentService,
        AppDbContext db,
        ITenantContext tenantContext)
    {
        _payrollService = payrollService;
        _salaryPaymentService = salaryPaymentService;
        _db = db;
        _tenantContext = tenantContext;
    }

    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");

    [HttpGet("salary-beneficiaries")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> ListSalaryBeneficiaries(CancellationToken ct)
        => Ok(await _salaryPaymentService.ListBeneficiariesAsync(RequireTenantId(), ct));

    [HttpPut("staff/{staffMemberId:guid}/salary-beneficiary")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> SaveSalaryBeneficiary(
        Guid staffMemberId,
        [FromBody] SalaryBeneficiaryUpdateRequest request,
        CancellationToken ct)
    {
        var result = await _salaryPaymentService.SaveBeneficiaryAsync(
            RequireTenantId(), staffMemberId, request, ct);
        return result.Success ? Ok(result.Beneficiary) : BadRequest(new { error = result.Error });
    }

    [HttpPut("staff/{staffMemberId:guid}/salary-beneficiary/active")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> SetSalaryBeneficiaryActive(
        Guid staffMemberId,
        [FromBody] SetPayrollSalaryBeneficiaryActiveDto request,
        CancellationToken ct)
    {
        var result = await _salaryPaymentService.SetBeneficiaryActiveAsync(
            RequireTenantId(), staffMemberId, request.IsActive, ct);
        return result.Success ? NoContent() : NotFound(new { error = result.Error });
    }

    [HttpGet("salary-payout-partners")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> ListSalaryPayoutPartners(CancellationToken ct)
        => Ok(await _salaryPaymentService.ListPayoutPartnersAsync(RequireTenantId(), ct));

    [HttpGet("salary-payout-account")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> GetSalaryPayoutAccount(CancellationToken ct)
        => Ok(await _salaryPaymentService.GetPayoutAccountAsync(RequireTenantId(), ct));

    [HttpGet("runs/{id:guid}/salary-payouts")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> GetSalaryPayouts(Guid id, CancellationToken ct)
    {
        var batch = await _salaryPaymentService.GetRunPayoutsAsync(RequireTenantId(), id, ct);
        return batch is null ? NotFound() : Ok(batch);
    }

    [HttpPost("runs/{id:guid}/salary-payouts")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> PaySalaries(
        Guid id,
        [FromBody] PayPayrollSalariesDto request,
        CancellationToken ct)
    {
        var initiatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "tenant";
        var result = await _salaryPaymentService.PayRunAsync(
            RequireTenantId(), id, request.PaymentDate, request.RetryFailed, initiatedBy, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return Ok(new { error = result.Error, batch = result.Batch });
    }

    [HttpGet("account-mapping")]
    public async Task<IActionResult> GetAccountMapping(CancellationToken ct)
    {
        var mapping = await _db.PayrollAccountMappings.AsNoTracking().FirstOrDefaultAsync(ct);
        return Ok(mapping);
    }

    [HttpPut("account-mapping")]
    public async Task<IActionResult> UpdateAccountMapping(
        [FromBody] UpdatePayrollAccountMappingDto dto,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Conflict(new { error = "No tenant is resolved for this request." });
        var requirements = new[]
        {
            (Id: dto.WageExpenseAccountId, AccountType: "Expense", NormalBalance: "Debit"),
            (Id: dto.EmployerContributionExpenseAccountId, AccountType: "Expense", NormalBalance: "Debit"),
            (Id: dto.EmployeeTaxPayableAccountId, AccountType: "Liability", NormalBalance: "Credit"),
            (Id: dto.EmployeeDeductionPayableAccountId, AccountType: "Liability", NormalBalance: "Credit"),
            (Id: dto.NetPayableAccountId, AccountType: "Liability", NormalBalance: "Credit"),
            (Id: dto.PaymentAssetAccountId, AccountType: "Asset", NormalBalance: "Debit")
        };
        if (requirements.Any(requirement => requirement.Id == Guid.Empty))
            return BadRequest(new { error = "Select all six payroll account mappings." });
        var accountIds = requirements.Select(requirement => requirement.Id).Distinct().ToArray();
        var accountIdList = accountIds.ToList();
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => accountIdList.Contains(account.Id) && account.IsActive && account.VenueId == null)
            .ToDictionaryAsync(account => account.Id, ct);
        if (requirements.Any(requirement => !accounts.TryGetValue(requirement.Id, out var account) ||
                                             account.AccountType != requirement.AccountType ||
                                             account.NormalBalance != requirement.NormalBalance))
            return BadRequest(new
            {
                error = "Choose active tenant-wide accounts: debit-normal Expense for payroll costs, credit-normal Liability for payroll obligations, and debit-normal Asset for payments."
            });

        var mapping = await _db.PayrollAccountMappings.FirstOrDefaultAsync(ct);
        if (mapping is null)
        {
            mapping = new PayrollAccountMapping { TenantId = tenantId };
            _db.PayrollAccountMappings.Add(mapping);
        }
        mapping.WageExpenseAccountId = dto.WageExpenseAccountId;
        mapping.EmployerContributionExpenseAccountId = dto.EmployerContributionExpenseAccountId;
        mapping.EmployeeTaxPayableAccountId = dto.EmployeeTaxPayableAccountId;
        mapping.EmployeeDeductionPayableAccountId = dto.EmployeeDeductionPayableAccountId;
        mapping.NetPayableAccountId = dto.NetPayableAccountId;
        mapping.PaymentAssetAccountId = dto.PaymentAssetAccountId;
        mapping.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost("runs")]
    public async Task<IActionResult> RunPayroll([FromBody] RunPayrollDto dto, CancellationToken ct)
    {
        var result = await _payrollService.RunPayrollAsync(
            new RunPayrollRequest(dto.PeriodStart, dto.PeriodEnd, dto.CurrencyCode), ct);
        return result.Success ? Ok(new { id = result.PayrollRunId }) : Conflict(new { error = result.Error });
    }

    [HttpGet("run-currencies")]
    public async Task<IActionResult> ListRunCurrencies(CancellationToken ct)
    {
        var currencies = await _db.PayrollJurisdictions.AsNoTracking()
            .Where(jurisdiction => jurisdiction.IsActive &&
                                   jurisdiction.Status == PayrollJurisdictionStatus.Approved)
            .Select(jurisdiction => jurisdiction.CurrencyCode)
            .Distinct()
            .OrderBy(currency => currency)
            .ToListAsync(ct);
        return Ok(currencies);
    }

    [HttpGet("jurisdictions")]
    public async Task<IActionResult> ListJurisdictions(CancellationToken ct)
    {
        var jurisdictions = await _db.PayrollJurisdictions.AsNoTracking()
            .OrderByDescending(jurisdiction => jurisdiction.TaxYear)
            .ThenBy(jurisdiction => jurisdiction.CountryCode)
            .Select(jurisdiction => new
            {
                jurisdiction.Id,
                jurisdiction.CountryCode,
                jurisdiction.RegionCode,
                jurisdiction.CurrencyCode,
                jurisdiction.TaxYear,
                jurisdiction.EffectiveFrom,
                jurisdiction.EffectiveTo,
                jurisdiction.RulesVersion,
                jurisdiction.SourceUrl,
                Status = jurisdiction.Status.ToString(),
                jurisdiction.IsActive,
                jurisdiction.TaxRulesJson
            })
            .ToListAsync(ct);
        return Ok(jurisdictions);
    }

    [HttpGet("staff-profiles")]
    public async Task<IActionResult> ListStaffProfiles(CancellationToken ct)
    {
        var profiles = await (
            from profile in _db.StaffPayrollProfiles.AsNoTracking()
            join staff in _db.StaffMembers.AsNoTracking() on profile.StaffMemberId equals staff.Id
            orderby staff.LastName, staff.FirstName, profile.EffectiveFrom descending
            select new
            {
                profile.Id,
                profile.StaffMemberId,
                StaffName = staff.FirstName + " " + staff.LastName,
                profile.PayrollJurisdictionId,
                TaxResidency = profile.TaxResidency.ToString(),
                TaxCategory = profile.TaxCategory.ToString(),
                profile.IsJuniorStaff,
                profile.EffectiveFrom,
                profile.EffectiveTo
            })
            .ToListAsync(ct);
        return Ok(profiles);
    }

    [HttpGet("deduction-types")]
    public async Task<IActionResult> ListDeductionTypes(CancellationToken ct)
    {
        var types = await _db.PayrollDeductionTypes.AsNoTracking()
            .OrderBy(type => type.Code)
            .Select(type => new
            {
                type.Id,
                type.Code,
                type.Name,
                CalculationType = type.CalculationType.ToString(),
                CalculationBasis = type.CalculationBasis.ToString(),
                type.JurisdictionId,
                type.IsEmployeeDeduction,
                type.IsEmployerContribution,
                type.IsPreTax,
                type.IsActive
            })
            .ToListAsync(ct);
        return Ok(types);
    }

    [HttpGet("staff/{staffMemberId:guid}/deductions")]
    public async Task<IActionResult> ListStaffDeductions(Guid staffMemberId, CancellationToken ct)
    {
        var assignments = await (
            from assignment in _db.StaffDeductionAssignments.AsNoTracking()
            join type in _db.PayrollDeductionTypes.AsNoTracking() on assignment.DeductionTypeId equals type.Id
            where assignment.StaffMemberId == staffMemberId
            orderby assignment.EffectiveFrom descending, type.Code
            select new
            {
                assignment.Id,
                assignment.StaffMemberId,
                assignment.DeductionTypeId,
                type.Code,
                type.Name,
                assignment.FixedAmount,
                assignment.Percentage,
                assignment.EffectiveFrom,
                assignment.EffectiveTo,
                assignment.IsActive
            })
            .ToListAsync(ct);
        return Ok(assignments);
    }

    [HttpPost("jurisdictions")]
    public async Task<IActionResult> CreateJurisdiction(
        [FromBody] CreatePayrollJurisdictionDto dto,
        CancellationToken ct)
    {
        var countryCode = dto.CountryCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var currencyCode = dto.CurrencyCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var taxRulesJson = dto.TaxRulesJson;
        var sourceUrl = dto.SourceUrl;

        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Length != 3 ||
            string.IsNullOrWhiteSpace(currencyCode) || currencyCode.Length != 3 ||
            dto.TaxYear < 2000 || dto.TaxYear > 2100 ||
            dto.EffectiveTo < dto.EffectiveFrom ||
            string.IsNullOrWhiteSpace(dto.RulesVersion) ||
            string.IsNullOrWhiteSpace(taxRulesJson))
            return BadRequest(new { error = "Provide valid country, currency, tax year, effective dates, rules version, and tax rules." });

        PayrollTaxRules? rules;
        try
        {
            rules = PayrollTaxCalculator.Deserialize(taxRulesJson);
        }
        catch (System.Text.Json.JsonException)
        {
            return BadRequest(new { error = "TaxRulesJson is not valid payroll tax rules JSON." });
        }
        if (rules is null)
            return BadRequest(new { error = "Tax rules are required." });
        var validationError = PayrollTaxCalculator.Validate(rules);
        if (validationError is not null)
            return BadRequest(new { error = validationError });
        if (rules.EffectiveFrom != dto.EffectiveFrom || rules.EffectiveTo != dto.EffectiveTo)
            return BadRequest(new { error = "The tax rule effective dates must match the jurisdiction effective dates." });
        if (_tenantContext.TenantId is not Guid tenantId)
            return Conflict(new { error = "No tenant is resolved for this request." });

        var jurisdiction = new PayrollJurisdiction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CountryCode = countryCode,
            RegionCode = dto.RegionCode?.Trim().ToUpperInvariant(),
            CurrencyCode = currencyCode,
            TaxYear = dto.TaxYear,
            TaxRulesJson = taxRulesJson,
            EffectiveFrom = dto.EffectiveFrom,
            EffectiveTo = dto.EffectiveTo,
            RulesVersion = dto.RulesVersion.Trim(),
            SourceUrl = sourceUrl,
            Status = PayrollJurisdictionStatus.Draft
        };
        _db.PayrollJurisdictions.Add(jurisdiction);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(ListJurisdictions), new { id = jurisdiction.Id }, new { jurisdiction.Id });
    }

    [HttpPost("jurisdictions/{id:guid}/approve")]
    public async Task<IActionResult> ApproveJurisdiction(Guid id, CancellationToken ct)
    {
        var jurisdiction = await _db.PayrollJurisdictions.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (jurisdiction is null)
            return NotFound();
        if (jurisdiction.Status != PayrollJurisdictionStatus.Draft)
            return Conflict(new { error = "Only draft payroll tax rules can be approved." });

        PayrollTaxRules? rules;
        try
        {
            rules = PayrollTaxCalculator.Deserialize(jurisdiction.TaxRulesJson);
        }
        catch (System.Text.Json.JsonException)
        {
            return BadRequest(new { error = "Tax rules are not valid JSON." });
        }
        if (rules is null)
            return BadRequest(new { error = "Tax rules are required." });
        var validationError = PayrollTaxCalculator.Validate(rules);
        if (validationError is not null)
            return BadRequest(new { error = validationError });
        if (rules.EffectiveFrom != jurisdiction.EffectiveFrom || rules.EffectiveTo != jurisdiction.EffectiveTo)
            return BadRequest(new { error = "Tax rules and jurisdiction effective dates do not match." });

        jurisdiction.Status = PayrollJurisdictionStatus.Approved;
        jurisdiction.ApprovedAt = DateTimeOffset.UtcNow;
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        jurisdiction.ApprovedByUserId = Guid.TryParse(userId, out var parsedUserId) ? parsedUserId : null;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost("staff/{staffMemberId:guid}/profile")]
    public async Task<IActionResult> CreateStaffProfile(
        Guid staffMemberId,
        [FromBody] CreateStaffPayrollProfileDto dto,
        CancellationToken ct)
    {
        var staffExists = await _db.StaffMembers.AnyAsync(staff => staff.Id == staffMemberId, ct);
        if (!staffExists)
            return NotFound(new { error = "Staff member not found." });
        if (!Enum.IsDefined(dto.TaxResidency) || !Enum.IsDefined(dto.TaxCategory))
            return BadRequest(new { error = "Tax residency or worker category is invalid." });
        if (dto.EffectiveTo < dto.EffectiveFrom)
            return BadRequest(new { error = "EffectiveTo must be on or after EffectiveFrom." });

        var jurisdiction = await _db.PayrollJurisdictions.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == dto.PayrollJurisdictionId, ct);
        if (jurisdiction is null)
            return NotFound(new { error = "Payroll jurisdiction not found." });
        if (jurisdiction.Status != PayrollJurisdictionStatus.Approved || !jurisdiction.IsActive)
            return Conflict(new { error = "Staff profiles require an active, approved payroll jurisdiction." });
        if (_tenantContext.TenantId is not Guid tenantId)
            return Conflict(new { error = "No tenant is resolved for this request." });

        var profile = new StaffPayrollProfile
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StaffMemberId = staffMemberId,
            PayrollJurisdictionId = dto.PayrollJurisdictionId,
            TaxResidency = dto.TaxResidency,
            TaxCategory = dto.TaxCategory,
            IsJuniorStaff = dto.IsJuniorStaff,
            EffectiveFrom = dto.EffectiveFrom,
            EffectiveTo = dto.EffectiveTo,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.StaffPayrollProfiles.Add(profile);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Conflict(new { error = "The staff member already has a payroll profile covering part of this effective period." });
        }
        return Created($"/api/v1/payroll/staff/{staffMemberId}/profile", new { profile.Id });
    }

    [HttpPost("staff-profiles/{id:guid}/close")]
    public async Task<IActionResult> CloseStaffProfile(
        Guid id,
        [FromBody] CloseStaffPayrollProfileDto dto,
        CancellationToken ct)
    {
        var profile = await _db.StaffPayrollProfiles.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (profile is null)
            return NotFound();
        if (dto.EffectiveTo < profile.EffectiveFrom)
            return BadRequest(new { error = "EffectiveTo must be on or after the profile's effective start date." });

        var affectedRuns = await (
            from line in _db.PayrollLineItems.AsNoTracking()
            join run in _db.PayrollRuns.AsNoTracking() on line.PayrollRunId equals run.Id
            where line.StaffMemberId == profile.StaffMemberId &&
                  line.TaxJurisdictionId == profile.PayrollJurisdictionId &&
                  run.PeriodEnd > dto.EffectiveTo &&
                  (run.Status == PayrollRunStatus.Draft ||
                   run.Status == PayrollRunStatus.Finalized ||
                   run.Status == PayrollRunStatus.Paid)
            select run.Status)
            .Distinct()
            .ToListAsync(ct);
        if (affectedRuns.Count > 0)
            return Conflict(new { error = "The end date would invalidate an existing draft or completed payroll run. Preserve profile coverage through completed runs and delete affected drafts before retrying." });

        profile.EffectiveTo = dto.EffectiveTo;
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost("deduction-types")]
    public async Task<IActionResult> CreateDeductionType(
        [FromBody] CreatePayrollDeductionTypeDto dto,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.Code) || dto.Code.Length > 40 ||
            string.IsNullOrWhiteSpace(dto.Name) || dto.Name.Length > 160 ||
            !Enum.IsDefined(dto.CalculationType) || !Enum.IsDefined(dto.CalculationBasis) ||
            (!dto.IsEmployeeDeduction && !dto.IsEmployerContribution) ||
            (dto.IsPreTax && !dto.IsEmployeeDeduction))
            return BadRequest(new { error = "Provide a code, name, and at least one valid employee or employer deduction role." });
        if (dto.JurisdictionId is not null &&
            !await _db.PayrollJurisdictions.AnyAsync(jurisdiction => jurisdiction.Id == dto.JurisdictionId, ct))
            return NotFound(new { error = "Payroll jurisdiction not found." });
        if (_tenantContext.TenantId is not Guid tenantId)
            return Conflict(new { error = "No tenant is resolved for this request." });

        var deductionType = new PayrollDeductionType
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = dto.Code.Trim().ToUpperInvariant(),
            Name = dto.Name.Trim(),
            CalculationType = dto.CalculationType,
            CalculationBasis = dto.CalculationBasis,
            JurisdictionId = dto.JurisdictionId,
            IsEmployeeDeduction = dto.IsEmployeeDeduction,
            IsEmployerContribution = dto.IsEmployerContribution,
            IsPreTax = dto.IsPreTax
        };
        _db.PayrollDeductionTypes.Add(deductionType);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Conflict(new { error = "A deduction type with this code already exists." });
        }
        return Created("/api/v1/payroll/deduction-types", new { deductionType.Id });
    }

    [HttpPost("staff/{staffMemberId:guid}/deductions")]
    public async Task<IActionResult> AssignDeduction(
        Guid staffMemberId,
        [FromBody] CreateStaffDeductionAssignmentDto dto,
        CancellationToken ct)
    {
        if (!await _db.StaffMembers.AnyAsync(staff => staff.Id == staffMemberId, ct))
            return NotFound(new { error = "Staff member not found." });
        var type = await _db.PayrollDeductionTypes.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == dto.DeductionTypeId, ct);
        if (type is null || !type.IsActive)
            return NotFound(new { error = "Active deduction type not found." });
        if (dto.EffectiveTo < dto.EffectiveFrom ||
            (type.CalculationType == PayrollDeductionCalculationType.Fixed &&
             (dto.FixedAmount is null or < 0 || dto.Percentage is not null)) ||
            (type.CalculationType == PayrollDeductionCalculationType.Percentage &&
             (dto.Percentage is null or < 0 or > 100 || dto.FixedAmount is not null)))
            return BadRequest(new { error = "The assignment amount must match the deduction type and use valid effective dates." });
        if (_tenantContext.TenantId is not Guid tenantId)
            return Conflict(new { error = "No tenant is resolved for this request." });

        var assignment = new StaffDeductionAssignment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StaffMemberId = staffMemberId,
            DeductionTypeId = dto.DeductionTypeId,
            FixedAmount = dto.FixedAmount,
            Percentage = dto.Percentage,
            EffectiveFrom = dto.EffectiveFrom,
            EffectiveTo = dto.EffectiveTo
        };
        _db.StaffDeductionAssignments.Add(assignment);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Conflict(new { error = "The deduction assignment could not be saved because its data conflicts with payroll constraints." });
        }
        return Created($"/api/v1/payroll/staff/{staffMemberId}/deductions", new { assignment.Id });
    }

    [HttpPost("deduction-assignments/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivateDeductionAssignment(Guid id, CancellationToken ct)
    {
        var assignment = await _db.StaffDeductionAssignments
            .FirstOrDefaultAsync(item => item.Id == id, ct);
        if (assignment is null)
            return NotFound();
        if (!assignment.IsActive)
            return Conflict(new { error = "The deduction assignment is already inactive." });
        assignment.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpGet("runs/{id:guid}")]
    public async Task<IActionResult> GetRun(Guid id, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().AsNoTracking()
            .Include(r => r.LineItems).ThenInclude(l => l.StaffMember)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (run is null)
            return NotFound();

        return Ok(new
        {
            run.Id,
            run.PeriodStart,
            run.PeriodEnd,
            Status = run.Status.ToString(),
            run.CreatedAt,
            run.FinalizedAt,
            run.PaidAt,
            run.CurrencyCode,
            run.BaseCurrencyCode,
            run.AccrualFxRate,
            run.AccruedNetPayableBaseAmount,
            run.PaymentDate,
            run.PaymentFxRate,
            run.PaymentFxDifferenceBaseAmount,
            run.JournalEntryId,
            run.PaymentJournalEntryId,
            TotalGross = run.LineItems.Sum(l => l.GrossPay),
            TotalTax = run.LineItems.Sum(l => l.EmployeeTaxes),
            TotalNet = run.LineItems.Sum(l => l.NetPay ?? 0m),
            Lines = run.LineItems.Select(l => new
            {
                l.StaffMemberId,
                StaffMemberName = l.StaffMember == null ? null : $"{l.StaffMember.FirstName} {l.StaffMember.LastName}",
                PayType = l.PayTypeSnapshot.ToString(),
                l.RegularHours,
                l.OvertimeHours,
                l.OpenEntryCount,
                l.UnapprovedEntryCount,
                l.TipsAllocated,
                l.HourlyRateSnapshot,
                l.SalarySnapshot,
                l.BasicPay,
                l.OvertimePay,
                l.CurrencyCode,
                l.GrossPay,
                l.TaxableGross,
                l.EmployeeTaxes,
                l.EmployeeDeductions,
                l.EmployerContributions,
                l.NetPay,
                TaxResidency = l.TaxResidencySnapshot,
                TaxCategory = l.TaxCategorySnapshot,
                l.DeductionsSnapshotJson
            })
        });
    }

    [HttpGet("runs")]
    public async Task<IActionResult> ListRuns(CancellationToken ct)
    {
        var runs = await _db.Set<PayrollRun>().AsNoTracking()
            .Include(r => r.LineItems)
            .OrderByDescending(r => r.PeriodStart)
            .Select(r => new
            {
                r.Id, r.PeriodStart, r.PeriodEnd, Status = r.Status.ToString(),
                r.JournalEntryId,
                r.PaymentJournalEntryId,
                r.BaseCurrencyCode,
                r.AccrualFxRate,
                r.PaymentDate,
                r.PaymentFxRate,
                r.PaymentFxDifferenceBaseAmount,
                TotalGross = r.LineItems.Sum(l => l.GrossPay),
                TotalTax = r.LineItems.Sum(l => l.EmployeeTaxes),
                TotalNet = r.LineItems.Sum(l => l.NetPay ?? 0m),
                CurrencyCode = r.CurrencyCode
            })
            .ToListAsync(ct);

        return Ok(runs);
    }

    [HttpGet("payslips")]
    public async Task<IActionResult> ListPayslips(CancellationToken ct)
    {
        var slips = await _db.PayrollPayslips.AsNoTracking()
            .OrderByDescending(slip => slip.IssuedAt)
            .Select(slip => new
            {
                slip.Id,
                slip.PayrollRunId,
                slip.StaffMemberId,
                slip.GrossPay,
                slip.EmployeeTaxes,
                slip.EmployeeDeductions,
                slip.EmployerContributions,
                slip.NetPay,
                slip.CurrencyCode,
                slip.IssuedAt,
                slip.PayeeSnapshotJson
            })
            .ToListAsync(ct);
        return Ok(slips);
    }

    [HttpGet("payslips/{id:guid}")]
    public async Task<IActionResult> GetPayslip(Guid id, CancellationToken ct)
    {
        var slip = await _db.PayrollPayslips.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new
            {
                item.Id,
                item.PayrollRunId,
                item.StaffMemberId,
                item.GrossPay,
                item.EmployeeTaxes,
                item.EmployeeDeductions,
                item.EmployerContributions,
                item.NetPay,
                item.CurrencyCode,
                item.IssuedAt,
                item.PayeeSnapshotJson,
                item.CalculationSnapshotJson
            })
            .FirstOrDefaultAsync(ct);
        return slip is null ? NotFound() : Ok(slip);
    }

    [HttpGet("runs/{id:guid}/payslips")]
    public async Task<IActionResult> ListRunPayslips(Guid id, CancellationToken ct)
    {
        if (!await _db.PayrollRuns.AsNoTracking().AnyAsync(run => run.Id == id, ct))
            return NotFound();
        var slips = await (
            from slip in _db.PayrollPayslips.AsNoTracking()
            join staff in _db.StaffMembers.AsNoTracking() on slip.StaffMemberId equals staff.Id
            where slip.PayrollRunId == id
            orderby staff.LastName, staff.FirstName
            select new
            {
                slip.Id,
                slip.StaffMemberId,
                StaffName = staff.FirstName + " " + staff.LastName,
                slip.GrossPay,
                slip.NetPay,
                slip.CurrencyCode,
                slip.IssuedAt
            })
            .ToListAsync(ct);
        return Ok(slips);
    }

    [HttpGet("payslips/{id:guid}/pdf")]
    public async Task<IActionResult> DownloadPayslipPdf(Guid id, CancellationToken ct)
    {
        var payslip = await _db.PayrollPayslips.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new { item.PdfContent, item.PdfSha256 })
            .FirstOrDefaultAsync(ct);
        if (payslip is null)
            return NotFound();
        if (payslip.PdfContent is null || string.IsNullOrWhiteSpace(payslip.PdfSha256))
            return Conflict(new { error = "This payslip has no stored PDF document." });
        byte[] expectedHash;
        try
        {
            expectedHash = Convert.FromHexString(payslip.PdfSha256);
        }
        catch (FormatException)
        {
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = "Stored payslip PDF integrity metadata is invalid." });
        }
        if (expectedHash.Length != 32 ||
            !CryptographicOperations.FixedTimeEquals(
                expectedHash, SHA256.HashData(payslip.PdfContent)))
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = "Stored payslip PDF integrity verification failed." });
        return File(payslip.PdfContent, "application/pdf", $"payslip-{id}.pdf");
    }

    [HttpGet("filings")]
    public async Task<IActionResult> ListFilingBatches(CancellationToken ct)
    {
        var batches = await _db.PayrollFilingBatches.AsNoTracking()
            .OrderByDescending(batch => batch.CreatedAt)
            .Select(batch => new
            {
                batch.Id,
                batch.JurisdictionId,
                batch.FilingType,
                batch.PeriodStart,
                batch.PeriodEnd,
                Status = batch.Status.ToString(),
                batch.SubmissionReference,
                batch.SubmittedAt,
                batch.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(batches);
    }

    [HttpPost("filings")]
    public async Task<IActionResult> CreateFilingBatch(
        [FromBody] CreatePayrollFilingBatchDto dto,
        CancellationToken ct)
    {
        if (dto.PeriodEnd < dto.PeriodStart ||
            !string.Equals(dto.FilingType, "PAYE", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Provide a valid date range and supported filing type (PAYE)." });
        if (_tenantContext.TenantId is not Guid tenantId)
            return Conflict(new { error = "No tenant is resolved for this request." });

        var jurisdiction = await _db.PayrollJurisdictions.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == dto.JurisdictionId, ct);
        if (jurisdiction is null)
            return NotFound(new { error = "Payroll jurisdiction not found." });
        if (jurisdiction.Status != PayrollJurisdictionStatus.Approved || !jurisdiction.IsActive)
            return Conflict(new { error = "Filing batches require an active, approved jurisdiction." });
        if (await _db.PayrollFilingBatches.AnyAsync(batch =>
                batch.JurisdictionId == dto.JurisdictionId &&
                batch.FilingType == "PAYE" &&
                batch.PeriodStart == dto.PeriodStart &&
                batch.PeriodEnd == dto.PeriodEnd, ct))
            return Conflict(new { error = "A PAYE filing batch already exists for this jurisdiction and period." });

        var completedRunIds = await _db.PayrollRuns.AsNoTracking()
            .Where(run => run.Status == PayrollRunStatus.Finalized || run.Status == PayrollRunStatus.Paid)
            .Where(run => run.PeriodStart >= dto.PeriodStart && run.PeriodEnd <= dto.PeriodEnd)
            .Select(run => run.Id)
            .ToListAsync(ct);
        var eligibleLineItems = await _db.PayrollLineItems.AsNoTracking()
            .Where(line => completedRunIds.Contains(line.PayrollRunId) &&
                           line.TaxJurisdictionId == dto.JurisdictionId)
            .Select(line => line.Id)
            .ToListAsync(ct);
        var slips = await _db.PayrollPayslips.AsNoTracking()
            .Where(slip => eligibleLineItems.Contains(slip.PayrollLineItemId))
            .OrderBy(slip => slip.StaffMemberId)
            .Select(slip => new
            {
                slip.PayrollLineItemId,
                slip.StaffMemberId,
                slip.GrossPay,
                slip.EmployeeTaxes,
                slip.EmployeeDeductions,
                slip.EmployerContributions,
                slip.NetPay,
                slip.CurrencyCode,
                slip.PayeeSnapshotJson
            })
            .ToListAsync(ct);
        if (slips.Count == 0)
            return Conflict(new { error = "No finalized or paid payslips for this jurisdiction fall within the filing period." });

        var employees = slips.Select(slip =>
        {
            using var payee = System.Text.Json.JsonDocument.Parse(slip.PayeeSnapshotJson ?? "{}");
            return new
            {
                payee = payee.RootElement.Clone(),
                slip.StaffMemberId,
                slip.GrossPay,
                slip.EmployeeTaxes,
                slip.EmployeeDeductions,
                slip.EmployerContributions,
                slip.NetPay,
                slip.CurrencyCode
            };
        }).ToList();
        var batch = new PayrollFilingBatch
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            JurisdictionId = dto.JurisdictionId,
            FilingType = "PAYE",
            PeriodStart = dto.PeriodStart,
            PeriodEnd = dto.PeriodEnd,
            Status = PayrollFilingBatchStatus.Ready,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                jurisdiction.CountryCode,
                jurisdiction.RegionCode,
                jurisdiction.CurrencyCode,
                jurisdiction.TaxYear,
                dto.PeriodStart,
                dto.PeriodEnd,
                EmployeeCount = slips.Select(slip => slip.StaffMemberId).Distinct().Count(),
                TotalGross = slips.Sum(slip => slip.GrossPay),
                TotalTax = slips.Sum(slip => slip.EmployeeTaxes),
                Employees = employees
            }),
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.PayrollFilingBatches.Add(batch);
        await _db.SaveChangesAsync(ct);
        return Created($"/api/v1/payroll/filings/{batch.Id}", new { batch.Id, Status = batch.Status.ToString() });
    }

    [HttpGet("filings/{id:guid}")]
    public async Task<IActionResult> GetFilingBatch(Guid id, CancellationToken ct)
    {
        var batch = await _db.PayrollFilingBatches.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new
            {
                item.Id,
                item.JurisdictionId,
                item.FilingType,
                item.PeriodStart,
                item.PeriodEnd,
                Status = item.Status.ToString(),
                item.SubmissionReference,
                item.SubmittedAt,
                item.PayloadJson,
                item.CreatedAt
            })
            .FirstOrDefaultAsync(ct);
        return batch is null ? NotFound() : Ok(batch);
    }

    [HttpPost("filings/{id:guid}/submit")]
    public async Task<IActionResult> SubmitFilingBatch(
        Guid id,
        [FromBody] SubmitPayrollFilingBatchDto dto,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.SubmissionReference))
            return BadRequest(new { error = "Provide the external submission reference after filing with the authority." });
        var batch = await _db.PayrollFilingBatches.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (batch is null)
            return NotFound();
        if (batch.Status != PayrollFilingBatchStatus.Ready)
            return Conflict(new { error = $"Cannot submit a filing batch in '{batch.Status}' status." });
        batch.Status = PayrollFilingBatchStatus.Submitted;
        batch.SubmissionReference = dto.SubmissionReference.Trim();
        batch.SubmittedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost("runs/{id:guid}/finalize")]
    public async Task<IActionResult> Finalize(Guid id, CancellationToken ct)
    {
        var result = await _payrollService.FinalizeAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("runs/{id:guid}/mark-paid")]
    [Authorize(Roles = "Owner,Manager,Finance,Accountant")]
    public async Task<IActionResult> MarkPaid(Guid id, [FromBody] MarkPayrollPaidDto dto, CancellationToken ct)
    {
        var initiatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "tenant";
        var result = await _salaryPaymentService.PayRunAsync(
            RequireTenantId(), id, dto.PaymentDate, retryFailed: false, initiatedBy, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        if (result.Batch?.IsPaid != true)
            return Conflict(new
            {
                error = result.Error ?? "The payroll run remains unpaid until all salary payouts are confirmed.",
                batch = result.Batch
            });
        return Ok();
    }

    [HttpPost("runs/{id:guid}/void")]
    public async Task<IActionResult> Void(Guid id, CancellationToken ct)
    {
        var result = await _payrollService.VoidAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPut("runs/{id:guid}")]
    public async Task<IActionResult> UpdateRun(Guid id, [FromBody] UpdatePayrollRunDto dto, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null)
            return NotFound();

        if (run.Status != PayrollRunStatus.Draft)
            return Conflict(new { error = $"Cannot update payroll run in '{run.Status}' status." });

        return Conflict(new
        {
            error = "Payroll run periods cannot be changed after calculation. Delete this draft and create a new run to recalculate its line items."
        });
    }

    [HttpDelete("runs/{id:guid}")]
    public async Task<IActionResult> DeleteRun(Guid id, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>()
            .Include(r => r.LineItems)
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null)
            return NotFound();

        if (run.Status != PayrollRunStatus.Draft)
            return Conflict(new { error = $"Cannot delete payroll run in '{run.Status}' status." });
        if (run.JournalEntryId is not null)
            return Conflict(new { error = "This draft already has a posted accrual journal. Retry finalization instead of deleting it." });

        _db.Set<PayrollLineItem>().RemoveRange(run.LineItems);
        _db.Set<PayrollRun>().Remove(run);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { error = "The payroll run changed concurrently. Reload it before deleting." });
        }
        return Ok();
    }

    /// <summary>
    /// Closes "Overtime rules configuration" and exposes
    /// "Tip allocation in payroll"'s opt-in flag — see
    /// PayrollService.GetPayrollSettingsAsync's doc comment for the
    /// fallback-to-defaults behavior when a tenant has no row yet.
    /// </summary>
    [HttpGet("overtime-rules")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetOvertimeRules(CancellationToken ct)
    {
        var settings = await _payrollService.GetPayrollSettingsAsync(ct);
        return Ok(new
        {
            settings.OvertimeThresholdHours,
            settings.OvertimeMultiplier,
            settings.IncludeTipsInPayroll,
            settings.WeekStartDay,
            settings.MinimumRestHours
        });
    }

    [HttpPut("overtime-rules")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> UpdateOvertimeRules([FromBody] UpdatePayrollSettingsDto dto, CancellationToken ct)
    {
        if (dto.OvertimeThresholdHours <= 0)
            return BadRequest(new { error = "OvertimeThresholdHours must be greater than zero." });
        if (dto.OvertimeMultiplier < 1)
            return BadRequest(new { error = "OvertimeMultiplier must be at least 1." });
        if (dto.WeekStartDay is < 0 or > 6)
            return BadRequest(new { error = "WeekStartDay must be between 0 (Sunday) and 6 (Saturday)." });
        if (dto.MinimumRestHours is <= 0 or > 24)
            return BadRequest(new { error = "MinimumRestHours must be greater than zero and at most 24." });

        if (dto.MinimumRestHours is decimal minimumRestHours)
            await _payrollService.UpdatePayrollSettingsAsync(
                dto.OvertimeThresholdHours, dto.OvertimeMultiplier, dto.IncludeTipsInPayroll,
                dto.WeekStartDay, minimumRestHours, ct);
        else
            await _payrollService.UpdatePayrollSettingsAsync(
                dto.OvertimeThresholdHours, dto.OvertimeMultiplier, dto.IncludeTipsInPayroll,
                dto.WeekStartDay, ct);
        return Ok();
    }
}
