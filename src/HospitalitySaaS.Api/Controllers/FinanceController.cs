using System.Security.Claims;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public sealed record CreateChartAccountDto(
    Guid? VenueId,
    string Code,
    string Name,
    string AccountType,
    string NormalBalance,
    Guid? ParentId);

public sealed record SetAccountActiveDto(bool IsActive);
public sealed record CreateAccountingPeriodDto(DateOnly PeriodStart, DateOnly PeriodEnd, Guid? VenueId);
public sealed record ReopenAccountingPeriodDto(string Reason);
public sealed record CreateJournalLineDto(Guid AccountId, decimal Debit, decimal Credit, string? Memo);
public sealed record CreateJournalDraftDto(
    Guid IdempotencyKey,
    DateOnly JournalDate,
    Guid? VenueId,
    string? Description,
    List<CreateJournalLineDto> Lines);
public sealed record ReverseJournalDto(Guid IdempotencyKey, DateOnly ReversalDate, string Reason);
public sealed record UpdateFinanceSettingsDto(
    string BaseCurrencyCode,
    string AccountingBasis,
    short FiscalYearStartMonth,
    short FiscalYearStartDay,
    Guid? RealizedFxGainAccountId,
    Guid? RealizedFxLossAccountId);
public sealed record CreateExchangeRateDto(
    string SourceCurrencyCode,
    string TargetCurrencyCode,
    decimal Rate,
    DateOnly EffectiveFrom,
    string? RateSource);
public sealed record ReviewExchangeRateDto(string? Note);

[ApiController]
[Route("api/v1/finance")]
[Authorize(Roles = "Owner,Manager")]
public sealed class FinanceController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly FinanceService _service;

    public FinanceController(AppDbContext db, FinanceService service)
    {
        _db = db;
        _service = service;
    }

    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken ct)
    {
        var settings = await _service.GetSettingsAsync(ct);
        return settings is null ? NotFound() : Ok(settings);
    }

    [HttpPut("settings")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateFinanceSettingsDto dto, CancellationToken ct)
    {
        var result = await _service.UpdateSettingsAsync(
            new UpdateFinanceSettingsRequest(
                dto.BaseCurrencyCode,
                dto.AccountingBasis,
                dto.FiscalYearStartMonth,
                dto.FiscalYearStartDay,
                dto.RealizedFxGainAccountId,
                dto.RealizedFxLossAccountId),
            ct);
        return OperationResult(result);
    }

    [HttpGet("currencies")]
    public async Task<IActionResult> ListCurrencies(CancellationToken ct)
    {
        var currencies = await _db.IsoCurrencies.AsNoTracking()
            .OrderBy(currency => currency.Code)
            .Select(currency => new { currency.Code, currency.Name, currency.MinorUnits })
            .ToListAsync(ct);
        return Ok(currencies);
    }

    [HttpGet("exchange-rates")]
    public async Task<IActionResult> ListExchangeRates(
        [FromQuery] string? status,
        [FromQuery] string? sourceCurrencyCode,
        CancellationToken ct)
    {
        var query = _db.TenantExchangeRates.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(rate => rate.Status == status);
        if (!string.IsNullOrWhiteSpace(sourceCurrencyCode))
            query = query.Where(rate => rate.SourceCurrencyCode == sourceCurrencyCode.ToUpper());

        var rates = await query
            .OrderByDescending(rate => rate.EffectiveFrom)
            .ThenBy(rate => rate.SourceCurrencyCode)
            .Select(rate => new
            {
                rate.Id,
                rate.SourceCurrencyCode,
                rate.TargetCurrencyCode,
                rate.Rate,
                rate.EffectiveFrom,
                rate.Status,
                rate.RateSource,
                rate.CreatedByUserId,
                rate.ReviewedByUserId,
                rate.ReviewedAt,
                rate.ReviewNote,
                rate.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(rates);
    }

    [HttpPost("exchange-rates")]
    public async Task<IActionResult> CreateExchangeRateDraft(
        [FromBody] CreateExchangeRateDto dto,
        CancellationToken ct)
    {
        var result = await _service.CreateExchangeRateDraftAsync(
            new CreateExchangeRateRequest(
                dto.SourceCurrencyCode,
                dto.TargetCurrencyCode,
                dto.Rate,
                dto.EffectiveFrom,
                dto.RateSource),
            CurrentActorId(),
            ct);
        return result.Success
            ? CreatedAtAction(nameof(GetExchangeRate), new { id = result.Id }, new { id = result.Id, status = "Draft" })
            : Conflict(new { error = result.Error });
    }

    [HttpGet("exchange-rates/{id:guid}")]
    public async Task<IActionResult> GetExchangeRate(Guid id, CancellationToken ct)
    {
        var rate = await _db.TenantExchangeRates.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new
            {
                item.Id,
                item.SourceCurrencyCode,
                item.TargetCurrencyCode,
                item.Rate,
                item.EffectiveFrom,
                item.Status,
                item.RateSource,
                item.CreatedByUserId,
                item.ReviewedByUserId,
                item.ReviewedAt,
                item.ReviewNote,
                item.CreatedAt
            })
            .FirstOrDefaultAsync(ct);
        return rate is null ? NotFound() : Ok(rate);
    }

    [HttpPost("exchange-rates/{id:guid}/approve")]
    public async Task<IActionResult> ApproveExchangeRate(
        Guid id,
        [FromBody] ReviewExchangeRateDto dto,
        CancellationToken ct)
    {
        var result = await _service.ReviewExchangeRateAsync(id, CurrentActorId(), true, dto.Note, ct);
        return OperationResult(result);
    }

    [HttpPost("exchange-rates/{id:guid}/reject")]
    public async Task<IActionResult> RejectExchangeRate(
        Guid id,
        [FromBody] ReviewExchangeRateDto dto,
        CancellationToken ct)
    {
        var result = await _service.ReviewExchangeRateAsync(id, CurrentActorId(), false, dto.Note, ct);
        return OperationResult(result);
    }

    [HttpGet("accounts")]
    public async Task<IActionResult> ListAccounts([FromQuery] Guid? venueId, CancellationToken ct)
    {
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => venueId == null || account.VenueId == null || account.VenueId == venueId)
            .OrderBy(account => account.Code)
            .Select(account => new
            {
                account.Id,
                account.VenueId,
                account.Code,
                account.Name,
                account.AccountType,
                account.NormalBalance,
                account.ParentId,
                account.IsActive
            })
            .ToListAsync(ct);
        return Ok(accounts);
    }

    [HttpPost("accounts")]
    public async Task<IActionResult> CreateAccount([FromBody] CreateChartAccountDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAccountAsync(
            new CreateChartAccountRequest(dto.VenueId, dto.Code, dto.Name, dto.AccountType, dto.NormalBalance, dto.ParentId),
            ct);
        return result.Success
            ? CreatedAtAction(nameof(GetAccount), new { id = result.Id }, new { id = result.Id })
            : Conflict(new { error = result.Error });
    }

    [HttpGet("accounts/{id:guid}")]
    public async Task<IActionResult> GetAccount(Guid id, CancellationToken ct)
    {
        var account = await _db.ChartOfAccounts.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new
            {
                item.Id,
                item.VenueId,
                item.Code,
                item.Name,
                item.AccountType,
                item.NormalBalance,
                item.ParentId,
                item.IsActive
            })
            .FirstOrDefaultAsync(ct);
        return account is null ? NotFound() : Ok(account);
    }

    [HttpPatch("accounts/{id:guid}/active")]
    public async Task<IActionResult> SetAccountActive(Guid id, [FromBody] SetAccountActiveDto dto, CancellationToken ct)
    {
        var result = await _service.SetAccountActiveAsync(id, dto.IsActive, ct);
        if (result.Success)
            return NoContent();
        return result.Error == "Account not found."
            ? NotFound(new { error = result.Error })
            : Conflict(new { error = result.Error });
    }

    [HttpGet("periods")]
    public async Task<IActionResult> ListPeriods(CancellationToken ct)
    {
        var periods = await _db.AccountingPeriods.AsNoTracking()
            .OrderByDescending(period => period.PeriodStart)
            .Select(period => new
            {
                period.Id,
                period.VenueId,
                period.PeriodStart,
                period.PeriodEnd,
                period.Status,
                period.ClosedAt,
                period.ClosedByUserId,
                period.ReopenedAt,
                period.ReopenedByUserId,
                period.LastReopenReason
            })
            .ToListAsync(ct);
        return Ok(periods);
    }

    [HttpPost("periods")]
    public async Task<IActionResult> CreatePeriod([FromBody] CreateAccountingPeriodDto dto, CancellationToken ct)
    {
        var result = await _service.CreatePeriodAsync(
            new CreateAccountingPeriodRequest(dto.PeriodStart, dto.PeriodEnd, dto.VenueId), ct);
        return result.Success
            ? CreatedAtAction(nameof(GetPeriod), new { id = result.Id }, new { id = result.Id })
            : Conflict(new { error = result.Error });
    }

    [HttpGet("periods/{id:guid}")]
    public async Task<IActionResult> GetPeriod(Guid id, CancellationToken ct)
    {
        var period = await _db.AccountingPeriods.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new
            {
                item.Id,
                item.VenueId,
                item.PeriodStart,
                item.PeriodEnd,
                item.Status,
                item.ClosedAt,
                item.ClosedByUserId,
                item.ReopenedAt,
                item.ReopenedByUserId,
                item.LastReopenReason
            })
            .FirstOrDefaultAsync(ct);
        return period is null ? NotFound() : Ok(period);
    }

    [HttpPost("periods/{id:guid}/close")]
    public async Task<IActionResult> ClosePeriod(Guid id, CancellationToken ct)
    {
        var result = await _service.ClosePeriodAsync(id, CurrentActorId(), ct);
        return OperationResult(result);
    }

    [HttpPost("periods/{id:guid}/lock")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> LockPeriod(Guid id, CancellationToken ct)
    {
        var result = await _service.LockPeriodAsync(id, ct);
        return OperationResult(result);
    }

    [HttpPost("periods/{id:guid}/reopen")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ReopenPeriod(
        Guid id,
        [FromBody] ReopenAccountingPeriodDto dto,
        CancellationToken ct)
    {
        var result = await _service.ReopenPeriodAsync(id, CurrentActorId(), dto.Reason, ct);
        return OperationResult(result);
    }

    [HttpGet("journals")]
    public async Task<IActionResult> ListJournals(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] Guid? venueId,
        [FromQuery] string? status,
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        var query = _db.JournalEntries.AsNoTracking().AsQueryable();
        if (from is not null)
            query = query.Where(entry => entry.JournalDate >= from);
        if (to is not null)
            query = query.Where(entry => entry.JournalDate <= to);
        if (venueId is not null)
            query = query.Where(entry => entry.VenueId == venueId);
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(entry => entry.Status == status);

        var journals = await query
            .OrderByDescending(entry => entry.JournalDate)
            .ThenByDescending(entry => entry.CreatedAt)
            .Select(entry => new
            {
                entry.Id,
                entry.JournalDate,
                entry.VenueId,
                entry.SourceType,
                entry.SourceId,
                entry.Description,
                entry.Status,
                entry.CurrencyCode,
                entry.PostedAt,
                entry.CreatedAt,
                entry.ReversalOfId
            })
            .ToPagedResultAsync(page, ct);
        return Ok(journals);
    }

    [HttpGet("journals/{id:guid}")]
    public async Task<IActionResult> GetJournal(Guid id, CancellationToken ct)
    {
        var journal = await _db.JournalEntries.AsNoTracking()
            .Where(entry => entry.Id == id)
            .Select(entry => new
            {
                entry.Id,
                entry.JournalDate,
                entry.VenueId,
                entry.SourceType,
                entry.SourceId,
                entry.Description,
                entry.Status,
                entry.CurrencyCode,
                entry.IdempotencyKey,
                entry.PostedAt,
                entry.CreatedAt,
                entry.ReversalOfId,
                Lines = _db.JournalLines
                    .Where(line => line.JournalEntryId == entry.Id)
                    .Join(_db.ChartOfAccounts,
                        line => line.AccountId,
                        account => account.Id,
                        (line, account) => new
                        {
                            line.Id,
                            line.AccountId,
                            AccountCode = account.Code,
                            AccountName = account.Name,
                            line.Debit,
                            line.Credit,
                            line.Memo
                        })
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);
        return journal is null ? NotFound() : Ok(journal);
    }

    [HttpPost("journals")]
    public async Task<IActionResult> CreateJournalDraft([FromBody] CreateJournalDraftDto dto, CancellationToken ct)
    {
        var result = await _service.CreateJournalDraftAsync(
            new CreateJournalDraftRequest(
                dto.IdempotencyKey,
                dto.JournalDate,
                dto.VenueId,
                dto.Description,
                dto.Lines.Select(line => new JournalLineRequest(line.AccountId, line.Debit, line.Credit, line.Memo)).ToArray()),
            ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return result.AlreadyApplied
            ? Ok(new { id = result.Id, alreadyApplied = true })
            : CreatedAtAction(nameof(GetJournal), new { id = result.Id }, new { id = result.Id, status = "Draft" });
    }

    [HttpPost("journals/{id:guid}/post")]
    public async Task<IActionResult> PostJournal(Guid id, CancellationToken ct)
    {
        var result = await _service.PostJournalAsync(id, ct);
        return OperationResult(result);
    }

    [HttpDelete("journals/{id:guid}")]
    public async Task<IActionResult> DeleteJournalDraft(Guid id, CancellationToken ct)
    {
        var result = await _service.DeleteJournalDraftAsync(id, ct);
        return result.Success ? NoContent() : OperationResult(result);
    }

    [HttpPost("journals/{id:guid}/reverse")]
    public async Task<IActionResult> ReverseJournal(Guid id, [FromBody] ReverseJournalDto dto, CancellationToken ct)
    {
        var result = await _service.ReverseJournalAsync(id, dto.IdempotencyKey, dto.ReversalDate, dto.Reason, ct);
        return OperationResult(result);
    }

    [HttpGet("reports/trial-balance")]
    public async Task<IActionResult> TrialBalance(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] Guid? venueId,
        CancellationToken ct)
    {
        if (from is null || to is null)
            return BadRequest(new { error = "Both from and to dates are required." });
        if (to < from)
            return BadRequest(new { error = "The end date must be on or after the start date." });

        var lines = await _service.GetTrialBalanceAsync(from.Value, to.Value, venueId, ct);
        return Ok(new
        {
            From = from,
            To = to,
            Lines = lines,
            TotalDebit = lines.Sum(line => line.Debit),
            TotalCredit = lines.Sum(line => line.Credit)
        });
    }

    private Guid CurrentActorId()
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(actorId, out var parsed))
            throw new InvalidOperationException("Finance management request has no valid authenticated actor ID.");
        return parsed;
    }

    private IActionResult OperationResult(FinanceOperationResult result)
    {
        if (result.Success)
            return Ok(new { id = result.Id, alreadyApplied = result.AlreadyApplied });
        if (result.NotFound)
            return NotFound(new { error = result.Error });
        return Conflict(new { error = result.Error });
    }
}
