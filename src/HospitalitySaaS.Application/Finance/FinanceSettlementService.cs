using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Finance;

public sealed record CreateArInvoiceRequest(
    Guid IdempotencyKey,
    Guid CustomerId,
    Guid? VenueId,
    string InvoiceNumber,
    string CurrencyCode,
    DateOnly InvoiceDate,
    decimal Subtotal,
    decimal Tax,
    Guid? ReceivableAccountId,
    Guid RevenueAccountId,
    Guid? TaxAccountId,
    DateOnly? DueDate,
    string? Memo);

public sealed record CreateHotelCityLedgerInvoiceRequest(
    Guid IdempotencyKey,
    Guid CustomerId,
    Guid VenueId,
    string InvoiceNumber,
    string CurrencyCode,
    DateOnly InvoiceDate,
    decimal Amount,
    DateOnly? DueDate,
    Guid ReceivableAccountId,
    Guid RevenueAccountId,
    string Memo);

public sealed record CreateApInvoiceRequest(
    Guid IdempotencyKey,
    Guid SupplierId,
    Guid? VenueId,
    string InvoiceNumber,
    string CurrencyCode,
    DateOnly InvoiceDate,
    decimal Subtotal,
    decimal Tax,
    Guid? PayableAccountId,
    Guid ExpenseAccountId,
    Guid? TaxAccountId,
    DateOnly? DueDate,
    string? Memo,
    Guid? PurchaseOrderId = null);

public sealed record SettleInvoiceRequest(
    Guid IdempotencyKey,
    Guid BankAccountId,
    decimal InvoiceAmount,
    decimal Amount,
    DateOnly TransactionDate,
    string? PaymentMethod,
    string? Reference);

public sealed record CreateBankAccountRequest(
    Guid? VenueId,
    Guid GlAccountId,
    string Name,
    string? AccountNumberMask,
    string CurrencyCode,
    decimal OpeningBalance);

public sealed record CreateBankReconciliationRequest(
    Guid BankAccountId,
    DateOnly StatementFrom,
    DateOnly StatementTo,
    decimal OpeningBalance,
    decimal ClosingBalance);

public sealed record ImportBankTransactionRequest(
    Guid IdempotencyKey,
    DateOnly TransactionDate,
    string? Description,
    decimal Amount,
    string? ExternalReference);

internal sealed record FinanceInvoiceValidation(
    string? Error,
    string? CurrencyCode,
    TenantFinanceSettings? Settings,
    int CurrencyScale,
    int BaseCurrencyScale);

public sealed partial class FinanceService
{
    public async Task<FinanceOperationResult> CreateHotelCityLedgerInvoiceAsync(
        CreateHotelCityLedgerInvoiceRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        var validation = await ValidateInvoiceRequestAsync(
            request.IdempotencyKey, request.InvoiceNumber, request.CurrencyCode,
            request.InvoiceDate, request.Amount, 0m, null, request.Memo, ct);
        if (validation.Error is not null)
            return Failure(validation.Error);
        var settings = validation.Settings!;
        var hash = HashText(JsonSerializer.Serialize(new
        {
            Type = "HotelCityLedger",
            request.CustomerId,
            request.VenueId,
            InvoiceNumber = request.InvoiceNumber.Trim(),
            CurrencyCode = validation.CurrencyCode,
            request.InvoiceDate,
            request.DueDate,
            request.Amount,
            request.ReceivableAccountId,
            request.RevenueAccountId,
            Memo = request.Memo.Trim()
        }));
        var existing = await _db.ArInvoices.AsNoTracking()
            .FirstOrDefaultAsync(invoice => invoice.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == hash
                ? Success(existing.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different AR invoice.");
        if (!await _db.Customers.AnyAsync(customer => customer.Id == request.CustomerId, ct))
            return Failure("The corporate account's Finance customer is not available in this tenant.");
        if (!await ValidateVenueAsync(request.VenueId, ct) ||
            !await AccountMatchesAsync(request.ReceivableAccountId, "Asset", "Debit", request.VenueId, ct) ||
            !await AccountMatchesAsync(request.RevenueAccountId, "Revenue", "Credit", request.VenueId, ct))
            return Failure("City-ledger Finance accounts or venue are invalid.");

        var invoiceRate = await GetApprovedRateAsync(
            validation.CurrencyCode!, settings.BaseCurrencyCode, request.InvoiceDate, ct);
        if (invoiceRate is null)
            return Failure($"No approved {validation.CurrencyCode} to {settings.BaseCurrencyCode} rate is effective on the invoice date.");
        var total = decimal.Round(request.Amount, validation.CurrencyScale, MidpointRounding.AwayFromZero);
        var baseTotal = ConvertToBase(total, invoiceRate.Value, validation.BaseCurrencyScale);
        if (baseTotal <= 0 || baseTotal > MaximumJournalLineAmount)
            return Failure("City-ledger invoice amount is not representable in tenant base-currency precision.");

        var transaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;
        try
        {
            var invoice = new ArInvoice
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                VenueId = request.VenueId,
                CustomerId = request.CustomerId,
                InvoiceNumber = request.InvoiceNumber.Trim(),
                CurrencyCode = validation.CurrencyCode!,
                Subtotal = total,
                Tax = 0,
                Total = total,
                Balance = total,
                DueDate = request.DueDate,
                Status = "Open",
                IssuedAt = DateTimeOffset.UtcNow,
                InvoiceDate = request.InvoiceDate,
                AccountingBasis = settings.AccountingBasis,
                InvoiceFxRate = invoiceRate.Value,
                BaseTotal = baseTotal,
                BaseBalance = settings.AccountingBasis == "Accrual" ? baseTotal : 0,
                ReceivableAccountId = request.ReceivableAccountId,
                RevenueAccountId = request.RevenueAccountId,
                IdempotencyKey = request.IdempotencyKey,
                RequestHash = hash,
                Memo = request.Memo.Trim()
            };
            _db.ArInvoices.Add(invoice);
            await _db.SaveChangesAsync(ct);
            if (transaction is not null)
                await transaction.CommitAsync(ct);
            return Success(invoice.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            DetachAddedEntries();
            return await ResolveInvoiceDuplicateAsync(request.IdempotencyKey, hash, ct);
        }
        finally
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }
    }

    public async Task<FinanceOperationResult> CreateArInvoiceAsync(
        CreateArInvoiceRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        var validation = await ValidateInvoiceRequestAsync(
            request.IdempotencyKey,
            request.InvoiceNumber,
            request.CurrencyCode,
            request.InvoiceDate,
            request.Subtotal,
            request.Tax,
            request.DueDate,
            request.Memo,
            ct);
        if (validation.Error is not null)
            return Failure(validation.Error);
        var currencyCode = validation.CurrencyCode!;
        var settings = validation.Settings!;
        var invoiceHash = HashText(JsonSerializer.Serialize(new
        {
            Type = "AR",
            request.CustomerId,
            request.VenueId,
            InvoiceNumber = request.InvoiceNumber.Trim(),
            CurrencyCode = currencyCode,
            request.InvoiceDate,
            request.Subtotal,
            request.Tax,
            request.ReceivableAccountId,
            request.RevenueAccountId,
            request.TaxAccountId,
            request.DueDate,
            Memo = request.Memo?.Trim()
        }));

        var existing = await _db.ArInvoices.AsNoTracking()
            .FirstOrDefaultAsync(invoice => invoice.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == invoiceHash
                ? Success(existing.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different AR invoice.");
        if (!await _db.Customers.AnyAsync(customer => customer.Id == request.CustomerId, ct))
            return Failure("Customer not found in this tenant.", notFound: true);
        if (!await ValidateVenueAsync(request.VenueId, ct))
            return Failure("Venue not found in this tenant.");
        if (!await AccountMatchesAsync(request.RevenueAccountId, "Revenue", "Credit", request.VenueId, ct))
            return Failure("Revenue account must be active and available to this venue.");
        if (request.Tax > 0 &&
            (request.TaxAccountId is null ||
             !await AccountMatchesAsync(request.TaxAccountId.Value, "Liability", "Credit", request.VenueId, ct)))
            return Failure("Tax requires an active credit-balance tax liability account for this venue.");
        if (settings.AccountingBasis == "Accrual" &&
            (request.ReceivableAccountId is null ||
             !await AccountMatchesAsync(request.ReceivableAccountId.Value, "Asset", "Debit", request.VenueId, ct)))
            return Failure("Accrual accounting requires an active debit-balance receivable account for this venue.");
        if (request.ReceivableAccountId is Guid receivableId &&
            !await AccountMatchesAsync(receivableId, "Asset", "Debit", request.VenueId, ct))
            return Failure("Receivable account must be active and available to this venue.");

        var invoiceRate = await GetApprovedRateAsync(currencyCode, settings.BaseCurrencyCode, request.InvoiceDate, ct);
        if (invoiceRate is null)
            return Failure($"No approved {currencyCode} to {settings.BaseCurrencyCode} rate is effective on the invoice date.");
        var currencyScale = validation.CurrencyScale;
        var baseScale = validation.BaseCurrencyScale;
        var total = decimal.Round(request.Subtotal + request.Tax, currencyScale, MidpointRounding.AwayFromZero);
        var baseTotal = ConvertToBase(total, invoiceRate.Value, baseScale);
        var baseSubtotal = ConvertToBase(request.Subtotal, invoiceRate.Value, baseScale);
        var baseTax = baseTotal - baseSubtotal;
        if (baseTotal <= 0 || baseSubtotal <= 0 ||
            baseTotal > MaximumJournalLineAmount || baseSubtotal > MaximumJournalLineAmount ||
            baseTax > MaximumJournalLineAmount || (request.Tax > 0 && baseTax < 0))
            return Failure("Invoice amounts are too small to post at the tenant's base-currency precision.");

        var invoiceId = Guid.NewGuid();
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        if (settings.AccountingBasis == "Accrual" &&
            await LockOpenPeriodAsync(request.InvoiceDate, ct) is null)
            return Failure("No open accounting period covers this invoice date.");

        var invoice = new ArInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            VenueId = request.VenueId,
            CustomerId = request.CustomerId,
            InvoiceNumber = request.InvoiceNumber.Trim(),
            CurrencyCode = currencyCode,
            Subtotal = request.Subtotal,
            Tax = request.Tax,
            Total = total,
            Balance = total,
            DueDate = request.DueDate,
            Status = "Open",
            IssuedAt = DateTimeOffset.UtcNow,
            InvoiceDate = request.InvoiceDate,
            AccountingBasis = settings.AccountingBasis,
            InvoiceFxRate = invoiceRate.Value,
            BaseTotal = baseTotal,
            BaseBalance = settings.AccountingBasis == "Accrual" ? baseTotal : 0,
            ReceivableAccountId = request.ReceivableAccountId,
            RevenueAccountId = request.RevenueAccountId,
            TaxAccountId = request.TaxAccountId,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = invoiceHash,
            Memo = request.Memo?.Trim()
        };
        _db.ArInvoices.Add(invoice);

        if (settings.AccountingBasis == "Accrual")
        {
            var journal = CreatePostedJournal(
                tenantId,
                request.VenueId,
                request.InvoiceDate,
                "ar_invoice",
                invoiceId,
                invoiceHash,
                request.IdempotencyKey,
                settings.BaseCurrencyCode,
                $"AR invoice {invoice.InvoiceNumber}");
            invoice.JournalEntryId = journal.Id;
            List<JournalLine> journalLines =
            [
                NewJournalLine(tenantId, journal.Id, request.ReceivableAccountId!.Value,
                    baseTotal, 0, invoice.Memo, currencyCode, total),
                NewJournalLine(tenantId, journal.Id, request.RevenueAccountId,
                    0, baseSubtotal, invoice.Memo, currencyCode, -request.Subtotal)
            ];
            if (baseTax > 0)
                journalLines =
                [
                    .. journalLines,
                    NewJournalLine(tenantId, journal.Id, request.TaxAccountId!.Value,
                        0, baseTax, "Tax payable", currencyCode, -request.Tax)
                ];
            _db.JournalEntries.Add(journal);
            _db.JournalLines.AddRange(journalLines);
        }

        try
        {
            await _db.SaveChangesAsync(ct);
            if (settings.AccountingBasis == "Accrual")
            {
                var journal = await _db.JournalEntries
                    .FirstAsync(entry => entry.SourceId == invoiceId && entry.SourceType == "ar_invoice", ct);
                journal.Status = "Posted";
                journal.PostedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Success(invoice.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(ct);
            DetachAddedEntries();
            return await ResolveInvoiceDuplicateAsync(request.IdempotencyKey, invoiceHash, ct);
        }
    }

    public async Task<FinanceOperationResult> CreateApInvoiceAsync(
        CreateApInvoiceRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        var validation = await ValidateInvoiceRequestAsync(
            request.IdempotencyKey,
            request.InvoiceNumber,
            request.CurrencyCode,
            request.InvoiceDate,
            request.Subtotal,
            request.Tax,
            request.DueDate,
            request.Memo,
            ct);
        if (validation.Error is not null)
            return Failure(validation.Error);
        var currencyCode = validation.CurrencyCode!;
        var settings = validation.Settings!;
        var supplier = await _db.Suppliers.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == request.SupplierId, ct);
        if (supplier is null)
            return Failure("Supplier not found in this tenant.", notFound: true);
        var invoiceNumber = request.InvoiceNumber.Trim();
        var invoiceHash = HashText(JsonSerializer.Serialize(new
        {
            Type = "AP",
            request.SupplierId,
            request.VenueId,
            InvoiceNumber = invoiceNumber,
            CurrencyCode = currencyCode,
            request.InvoiceDate,
            request.Subtotal,
            request.Tax,
            request.PayableAccountId,
            request.ExpenseAccountId,
            request.TaxAccountId,
            request.DueDate,
            Memo = request.Memo?.Trim(),
            request.PurchaseOrderId
        }));

        var existing = await _db.ApInvoices.AsNoTracking()
            .FirstOrDefaultAsync(invoice => invoice.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == invoiceHash
                ? Success(existing.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different AP invoice.");
        if (!await ValidateVenueAsync(request.VenueId, ct))
            return Failure("Venue not found in this tenant.");
        if (request.PurchaseOrderId is Guid purchaseOrderId)
        {
            var purchaseOrder = await _db.PurchaseOrders.AsNoTracking()
                .FirstOrDefaultAsync(order => order.Id == purchaseOrderId, ct);
            if (purchaseOrder is null)
                return Failure("Purchase order not found.", notFound: true);
            if (purchaseOrder.Status != PurchaseOrderStatus.Received)
                return Failure("A purchase order must be fully received before its supplier invoice can be posted.");
            if (purchaseOrder.SupplierId != request.SupplierId ||
                purchaseOrder.VenueId != request.VenueId)
                return Failure("Purchase order supplier and venue must match the AP invoice.");
            if (currencyCode != settings.BaseCurrencyCode ||
                request.Subtotal != purchaseOrder.TotalCost)
                return Failure("A linked AP invoice must use the tenant base currency and match the received purchase order subtotal.");
            if (await _db.ApInvoices.AnyAsync(invoice =>
                    invoice.PurchaseOrderId == purchaseOrderId, ct))
                return Failure("This purchase order already has a linked AP invoice.");
        }
        var postingAccountType = request.PurchaseOrderId is null ? "Expense" : "Asset";
        if (!await AccountMatchesAsync(request.ExpenseAccountId, postingAccountType, "Debit", request.VenueId, ct))
            return Failure(request.PurchaseOrderId is null
                ? "Expense account must be active and available to this venue."
                : "Inventory asset account must be active and available to this venue.");
        if (request.Tax > 0 &&
            (request.TaxAccountId is null ||
             !await AccountMatchesAsync(request.TaxAccountId.Value, "Asset", "Debit", request.VenueId, ct)))
            return Failure("Tax requires an active debit-balance recoverable tax account for this venue.");
        if (settings.AccountingBasis == "Accrual" &&
            (request.PayableAccountId is null ||
             !await AccountMatchesAsync(request.PayableAccountId.Value, "Liability", "Credit", request.VenueId, ct)))
            return Failure("Accrual accounting requires an active credit-balance payable account for this venue.");
        if (request.PayableAccountId is Guid payableId &&
            !await AccountMatchesAsync(payableId, "Liability", "Credit", request.VenueId, ct))
            return Failure("Payable account must be active and available to this venue.");

        var invoiceRate = await GetApprovedRateAsync(currencyCode, settings.BaseCurrencyCode, request.InvoiceDate, ct);
        if (invoiceRate is null)
            return Failure($"No approved {currencyCode} to {settings.BaseCurrencyCode} rate is effective on the invoice date.");
        var currencyScale = validation.CurrencyScale;
        var baseScale = validation.BaseCurrencyScale;
        var total = decimal.Round(request.Subtotal + request.Tax, currencyScale, MidpointRounding.AwayFromZero);
        var baseTotal = ConvertToBase(total, invoiceRate.Value, baseScale);
        var baseSubtotal = ConvertToBase(request.Subtotal, invoiceRate.Value, baseScale);
        var baseTax = baseTotal - baseSubtotal;
        if (baseTotal <= 0 || baseSubtotal <= 0 ||
            baseTotal > MaximumJournalLineAmount || baseSubtotal > MaximumJournalLineAmount ||
            baseTax > MaximumJournalLineAmount || (request.Tax > 0 && baseTax < 0))
            return Failure("Invoice amounts are too small to post at the tenant's base-currency precision.");

        var invoiceId = Guid.NewGuid();
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        if (settings.AccountingBasis == "Accrual" &&
            await LockOpenPeriodAsync(request.InvoiceDate, ct) is null)
            return Failure("No open accounting period covers this invoice date.");

        var invoice = new ApInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            VenueId = request.VenueId,
            SupplierId = request.SupplierId,
            InvoiceNumber = invoiceNumber,
            CurrencyCode = currencyCode,
            Subtotal = request.Subtotal,
            Tax = request.Tax,
            Total = total,
            Balance = total,
            DueDate = request.DueDate,
            Status = "Open",
            IssuedAt = DateTimeOffset.UtcNow,
            InvoiceDate = request.InvoiceDate,
            AccountingBasis = settings.AccountingBasis,
            InvoiceFxRate = invoiceRate.Value,
            BaseTotal = baseTotal,
            BaseBalance = settings.AccountingBasis == "Accrual" ? baseTotal : 0,
            PayableAccountId = request.PayableAccountId,
            ExpenseAccountId = request.ExpenseAccountId,
            TaxAccountId = request.TaxAccountId,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = invoiceHash,
            PurchaseOrderId = request.PurchaseOrderId,
            Memo = request.Memo?.Trim()
        };
        _db.ApInvoices.Add(invoice);

        if (settings.AccountingBasis == "Accrual")
        {
            var journal = CreatePostedJournal(
                tenantId,
                request.VenueId,
                request.InvoiceDate,
                "ap_invoice",
                invoiceId,
                invoiceHash,
                request.IdempotencyKey,
                settings.BaseCurrencyCode,
                $"AP invoice {invoiceNumber}");
            invoice.JournalEntryId = journal.Id;
            var journalLines = new List<JournalLine>
            {
                NewJournalLine(tenantId, journal.Id, request.ExpenseAccountId,
                    baseSubtotal, 0, invoice.Memo, currencyCode, request.Subtotal)
            };
            if (baseTax > 0)
                journalLines.Add(NewJournalLine(tenantId, journal.Id, request.TaxAccountId!.Value,
                    baseTax, 0, "Recoverable tax", currencyCode, request.Tax));
            journalLines.Add(NewJournalLine(tenantId, journal.Id, request.PayableAccountId!.Value,
                0, baseTotal, invoice.Memo, currencyCode, -total));
            _db.JournalEntries.Add(journal);
            _db.JournalLines.AddRange(journalLines);
        }

        try
        {
            await _db.SaveChangesAsync(ct);
            if (settings.AccountingBasis == "Accrual")
            {
                var journal = await _db.JournalEntries
                    .FirstAsync(entry => entry.SourceId == invoiceId && entry.SourceType == "ap_invoice", ct);
                journal.Status = "Posted";
                journal.PostedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Success(invoice.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(ct);
            DetachAddedEntries();
            if (request.PurchaseOrderId is Guid duplicatePurchaseOrderId &&
                await _db.ApInvoices.AsNoTracking()
                    .AnyAsync(item => item.PurchaseOrderId == duplicatePurchaseOrderId, ct))
                return Failure("This purchase order already has a linked AP invoice.");
            return await ResolveInvoiceDuplicateAsync(request.IdempotencyKey, invoiceHash, ct, isAp: true);
        }
    }

    public async Task<FinanceOperationResult> UpdateDraftApInvoiceAsync(
        Guid invoiceId,
        CreateApInvoiceRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        var invoice = await _db.ApInvoices.FirstOrDefaultAsync(item => item.Id == invoiceId, ct);
        if (invoice is null) return Failure("AP invoice not found.", notFound: true);
        if (!string.Equals(invoice.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            return Failure("Only draft AP invoices can be edited.");

        var validation = await ValidateInvoiceRequestAsync(
            request.IdempotencyKey, request.InvoiceNumber, request.CurrencyCode, request.InvoiceDate,
            request.Subtotal, request.Tax, request.DueDate, request.Memo, ct);
        if (validation.Error is not null) return Failure(validation.Error);
        var currencyCode = validation.CurrencyCode!;
        var settings = validation.Settings!;

        var supplier = await _db.Suppliers.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.SupplierId, ct);
        if (supplier is null) return Failure("Supplier not found in this tenant.", notFound: true);
        if (!await ValidateVenueAsync(request.VenueId, ct)) return Failure("Venue not found in this tenant.");
        if (request.PurchaseOrderId is Guid purchaseOrderId)
        {
            var purchaseOrder = await _db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(order => order.Id == purchaseOrderId, ct);
            if (purchaseOrder is null) return Failure("Purchase order not found.", notFound: true);
            if (purchaseOrder.SupplierId != request.SupplierId || purchaseOrder.VenueId != request.VenueId)
                return Failure("Purchase order supplier and venue must match the AP invoice.");
            if (await _db.ApInvoices.AnyAsync(item => item.PurchaseOrderId == purchaseOrderId && item.Id != invoiceId, ct))
                return Failure("This purchase order already has a linked AP invoice.");
        }

        var total = decimal.Round(request.Subtotal + request.Tax, validation.CurrencyScale, MidpointRounding.AwayFromZero);
        var invoiceRate = await GetApprovedRateAsync(currencyCode, settings.BaseCurrencyCode, request.InvoiceDate, ct);
        if (invoiceRate is null)
            return Failure($"No approved {currencyCode} to {settings.BaseCurrencyCode} rate is effective on the invoice date.");
        var baseTotal = ConvertToBase(total, invoiceRate.Value, validation.BaseCurrencyScale);

        invoice.SupplierId = request.SupplierId;
        invoice.VenueId = request.VenueId;
        invoice.InvoiceNumber = request.InvoiceNumber.Trim();
        invoice.CurrencyCode = currencyCode;
        invoice.InvoiceDate = request.InvoiceDate;
        invoice.Subtotal = request.Subtotal;
        invoice.Tax = request.Tax;
        invoice.Total = total;
        invoice.Balance = total;
        invoice.DueDate = request.DueDate;
        invoice.AccountingBasis = settings.AccountingBasis;
        invoice.InvoiceFxRate = invoiceRate.Value;
        invoice.BaseTotal = baseTotal;
        invoice.BaseBalance = 0;
        invoice.PayableAccountId = request.PayableAccountId;
        invoice.ExpenseAccountId = request.ExpenseAccountId;
        invoice.TaxAccountId = request.TaxAccountId;
        invoice.PurchaseOrderId = request.PurchaseOrderId;
        invoice.Memo = request.Memo?.Trim();
        await _db.SaveChangesAsync(ct);
        return Success(invoice.Id, alreadyApplied: true);
    }

    public async Task<FinanceOperationResult> PostDraftApInvoiceAsync(Guid invoiceId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var invoice = await _db.ApInvoices
            .FromSqlInterpolated($"SELECT * FROM ap_invoices WHERE id = {invoiceId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (invoice is null) { await transaction.RollbackAsync(ct); return Failure("AP invoice not found.", notFound: true); }
        if (!string.Equals(invoice.Status, "Draft", StringComparison.OrdinalIgnoreCase))
        {
            await transaction.RollbackAsync(ct);
            return invoice.Status == "Open" ? Success(invoice.Id, alreadyApplied: true) : Failure("Only draft AP invoices can be posted.");
        }

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null) { await transaction.RollbackAsync(ct); return Failure("Finance settings were not initialized for this tenant."); }

        var currencyCode = invoice.CurrencyCode.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(invoice.InvoiceNumber)) { await transaction.RollbackAsync(ct); return Failure("Invoice number is required."); }
        if (invoice.Subtotal <= 0 || invoice.Tax < 0) { await transaction.RollbackAsync(ct); return Failure("Invoice amounts are invalid."); }
        if (!await ValidateVenueAsync(invoice.VenueId, ct)) { await transaction.RollbackAsync(ct); return Failure("Venue not found in this tenant."); }

        if (invoice.PurchaseOrderId is Guid purchaseOrderId)
        {
            var purchaseOrder = await _db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(order => order.Id == purchaseOrderId, ct);
            if (purchaseOrder is null) { await transaction.RollbackAsync(ct); return Failure("Purchase order not found.", notFound: true); }
            if (purchaseOrder.Status != PurchaseOrderStatus.Received) { await transaction.RollbackAsync(ct); return Failure("A purchase order must be fully received before its supplier invoice can be posted."); }
            if (purchaseOrder.SupplierId != invoice.SupplierId || purchaseOrder.VenueId != invoice.VenueId) { await transaction.RollbackAsync(ct); return Failure("Purchase order supplier and venue must match the AP invoice."); }
            if (await _db.ApInvoices.AnyAsync(item => item.PurchaseOrderId == purchaseOrderId && item.Id != invoiceId && item.Status != "Draft", ct))
            { await transaction.RollbackAsync(ct); return Failure("This purchase order already has a linked AP invoice."); }
        }

        var postingAccountType = invoice.PurchaseOrderId is null ? "Expense" : "Asset";
        if (invoice.ExpenseAccountId is null || !await AccountMatchesAsync(invoice.ExpenseAccountId.Value, postingAccountType, "Debit", invoice.VenueId, ct))
        { await transaction.RollbackAsync(ct); return Failure(invoice.PurchaseOrderId is null ? "Expense account must be active and available to this venue." : "Inventory asset account must be active and available to this venue."); }
        if (invoice.Tax > 0 && (invoice.TaxAccountId is null || !await AccountMatchesAsync(invoice.TaxAccountId.Value, "Asset", "Debit", invoice.VenueId, ct)))
        { await transaction.RollbackAsync(ct); return Failure("Tax requires an active debit-balance recoverable tax account for this venue."); }
        if (settings.AccountingBasis == "Accrual" && (invoice.PayableAccountId is null || !await AccountMatchesAsync(invoice.PayableAccountId.Value, "Liability", "Credit", invoice.VenueId, ct)))
        { await transaction.RollbackAsync(ct); return Failure("Accrual accounting requires an active credit-balance payable account for this venue."); }
        if (invoice.PayableAccountId is Guid payableId && !await AccountMatchesAsync(payableId, "Liability", "Credit", invoice.VenueId, ct))
        { await transaction.RollbackAsync(ct); return Failure("Payable account must be active and available to this venue."); }

        var invoiceRate = await GetApprovedRateAsync(currencyCode, settings.BaseCurrencyCode, invoice.InvoiceDate, ct);
        if (invoiceRate is null) { await transaction.RollbackAsync(ct); return Failure($"No approved {currencyCode} to {settings.BaseCurrencyCode} rate is effective on the invoice date."); }

        var currencyScale = await GetCurrencyScaleAsync(currencyCode, ct);
        var baseScale = await GetCurrencyScaleAsync(settings.BaseCurrencyCode, ct);
        if (currencyScale is null || baseScale is null)
        { await transaction.RollbackAsync(ct); return Failure("Invoice currency or tenant base currency is not supported."); }
        var total = decimal.Round(invoice.Subtotal + invoice.Tax, currencyScale.Value, MidpointRounding.AwayFromZero);
        var baseTotal = ConvertToBase(total, invoiceRate.Value, baseScale.Value);
        var baseSubtotal = ConvertToBase(invoice.Subtotal, invoiceRate.Value, baseScale.Value);
        var baseTax = baseTotal - baseSubtotal;
        if (baseTotal <= 0 || baseSubtotal <= 0 || baseTotal > MaximumJournalLineAmount || baseSubtotal > MaximumJournalLineAmount || baseTax > MaximumJournalLineAmount || (invoice.Tax > 0 && baseTax < 0))
        { await transaction.RollbackAsync(ct); return Failure("Invoice amounts are too small to post at the tenant's base-currency precision."); }

        if (settings.AccountingBasis == "Accrual" && await LockOpenPeriodAsync(invoice.InvoiceDate, ct) is null)
        { await transaction.RollbackAsync(ct); return Failure("No open accounting period covers this invoice date."); }

        invoice.Total = total;
        invoice.Balance = total;
        invoice.Status = "Open";
        invoice.IssuedAt = DateTimeOffset.UtcNow;
        invoice.AccountingBasis = settings.AccountingBasis;
        invoice.InvoiceFxRate = invoiceRate.Value;
        invoice.BaseTotal = baseTotal;
        invoice.BaseBalance = settings.AccountingBasis == "Accrual" ? baseTotal : 0m;

        if (settings.AccountingBasis == "Accrual")
        {
            var postHash = HashText($"ap-draft-post:{invoice.Id}:{invoice.InvoiceNumber}:{total}:{currencyCode}:{invoice.InvoiceDate:o}");
            var journal = CreatePostedJournal(tenantId, invoice.VenueId, invoice.InvoiceDate, "ap_invoice", invoice.Id, postHash, invoice.IdempotencyKey ?? invoice.Id, settings.BaseCurrencyCode, $"AP invoice {invoice.InvoiceNumber}");
            invoice.JournalEntryId = journal.Id;
            var journalLines = new List<JournalLine>
            {
                NewJournalLine(tenantId, journal.Id, invoice.ExpenseAccountId.Value, baseSubtotal, 0, invoice.Memo, currencyCode, invoice.Subtotal)
            };
            if (baseTax > 0)
                journalLines.Add(NewJournalLine(tenantId, journal.Id, invoice.TaxAccountId!.Value, baseTax, 0, "Recoverable tax", currencyCode, invoice.Tax));
            journalLines.Add(NewJournalLine(tenantId, journal.Id, invoice.PayableAccountId!.Value, 0, baseTotal, invoice.Memo, currencyCode, -total));
            _db.JournalEntries.Add(journal);
            _db.JournalLines.AddRange(journalLines);
            await _db.SaveChangesAsync(ct);
            journal.Status = "Posted";
            journal.PostedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(invoice.Id);
    }

    public async Task<FinanceOperationResult> ReceiveArPaymentAsync(
        Guid invoiceId,
        SettleInvoiceRequest request,
        CancellationToken ct) =>
        await SettleInvoiceAsync(invoiceId, request, isPayable: false, ct);

    public async Task<FinanceOperationResult> PayApInvoiceAsync(
        Guid invoiceId,
        SettleInvoiceRequest request,
        CancellationToken ct) =>
        await SettleInvoiceAsync(invoiceId, request, isPayable: true, ct);

    public async Task<FinanceOperationResult> CreateBankAccountAsync(
        CreateBankAccountRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (request.GlAccountId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 120 ||
            request.AccountNumberMask?.Length > 32)
            return Failure("A valid GL account, account name, and optional short account mask are required.");
        if (!await ValidateVenueAsync(request.VenueId, ct))
            return Failure("Venue not found in this tenant.");
        if (!await AccountMatchesAsync(request.GlAccountId, "Asset", "Debit", request.VenueId, ct))
            return Failure("Bank account must map to an active debit-balance asset account for this venue.");

        var currencyCode = request.CurrencyCode?.Trim().ToUpperInvariant();
        var scale = await GetCurrencyScaleAsync(currencyCode, ct);
        if (scale is null)
            return Failure("Bank account currency must be a supported ISO currency with at most four minor units.");
        if (!HasScale(request.OpeningBalance, scale.Value))
            return Failure("Opening balance has more precision than the bank account currency supports.");
        if (await _db.BankAccounts.AnyAsync(account => account.GlAccountId == request.GlAccountId, ct))
            return Failure("This GL account is already mapped to a bank account.");

        var account = new BankAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            GlAccountId = request.GlAccountId,
            Name = request.Name.Trim(),
            AccountNumberMask = string.IsNullOrWhiteSpace(request.AccountNumberMask)
                ? null
                : request.AccountNumberMask.Trim(),
            CurrencyCode = currencyCode!,
            OpeningBalance = request.OpeningBalance,
            IsActive = true
        };
        _db.BankAccounts.Add(account);
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(account.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return Failure("This GL account is already mapped to a bank account.");
        }
    }

    public async Task<FinanceOperationResult> CreateBankReconciliationAsync(
        CreateBankReconciliationRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (request.StatementTo < request.StatementFrom)
            return Failure("Statement end date must be on or after its start date.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var bankAccount = await _db.BankAccounts
            .FromSqlInterpolated($"SELECT * FROM bank_accounts WHERE id = {request.BankAccountId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (bankAccount is null)
            return Failure("Bank account not found.", notFound: true);
        if (!bankAccount.IsActive || bankAccount.GlAccountId is null)
            return Failure("Bank account must be active and mapped to a GL account.");
        var scale = await GetCurrencyScaleAsync(bankAccount.CurrencyCode, ct);
        if (scale is null ||
            !HasScale(request.OpeningBalance, scale.Value) ||
            !HasScale(request.ClosingBalance, scale.Value) ||
            request.OpeningBalance < -MaximumJournalLineAmount ||
            request.OpeningBalance > MaximumJournalLineAmount ||
            request.ClosingBalance < -MaximumJournalLineAmount ||
            request.ClosingBalance > MaximumJournalLineAmount)
            return Failure("Statement balances must use the bank account currency precision.");

        var periods = await _db.BankReconciliations.AsNoTracking()
            .Where(item => item.BankAccountId == bankAccount.Id)
            .OrderBy(item => item.StatementFrom)
            .ToListAsync(ct);
        if (periods.Any(item => item.StatementFrom <= request.StatementTo && item.StatementTo >= request.StatementFrom))
            return Failure("A reconciliation already exists for an overlapping statement period.");
        if (periods.Any(item => item.StatementFrom > request.StatementFrom))
            return Failure("Bank statements must be reconciled in chronological order.");
        var prior = periods.OrderByDescending(item => item.StatementTo).FirstOrDefault();
        if (prior is null)
        {
            if (request.OpeningBalance != bankAccount.OpeningBalance)
                return Failure("The first statement opening balance must match the configured bank account opening balance.");
        }
        else
        {
            if (prior.Status != "Completed" || prior.StatementTo == DateOnly.MaxValue ||
                request.StatementFrom != prior.StatementTo.AddDays(1))
                return Failure("Complete the preceding statement and reconcile consecutive statement dates before starting another.");
            if (request.OpeningBalance != prior.ClosingBalance)
                return Failure("Statement opening balance must equal the preceding completed statement closing balance.");
        }

        var reconciliation = new BankReconciliation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BankAccountId = bankAccount.Id,
            StatementFrom = request.StatementFrom,
            StatementTo = request.StatementTo,
            OpeningBalance = request.OpeningBalance,
            ClosingBalance = request.ClosingBalance,
            Status = "Draft",
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.BankReconciliations.Add(reconciliation);
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(reconciliation.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return Failure("A reconciliation already exists for this bank statement period.");
        }
    }

    public async Task<FinanceOperationResult> ImportBankTransactionAsync(
        Guid reconciliationId,
        ImportBankTransactionRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (request.IdempotencyKey == Guid.Empty || request.Amount == 0 ||
            request.Amount < -MaximumJournalLineAmount ||
            request.Amount > MaximumJournalLineAmount ||
            request.Description?.Length > 250 || request.ExternalReference?.Length > 120)
            return Failure("A unique import key, non-zero signed amount, and valid reference fields are required.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reconciliation = await _db.BankReconciliations
            .FromSqlInterpolated($"SELECT * FROM bank_reconciliations WHERE id = {reconciliationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reconciliation is null)
            return Failure("Bank reconciliation not found.", notFound: true);
        if (reconciliation.Status != "Draft")
            return Failure("Transactions cannot be imported into a completed reconciliation.");
        if (request.TransactionDate < reconciliation.StatementFrom ||
            request.TransactionDate > reconciliation.StatementTo)
            return Failure("Transaction date must fall within the statement period.");
        var bankAccount = await _db.BankAccounts
            .FromSqlInterpolated($"SELECT * FROM bank_accounts WHERE id = {reconciliation.BankAccountId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (bankAccount is null)
            return Failure("Bank account not found.", notFound: true);
        var scale = await GetCurrencyScaleAsync(bankAccount.CurrencyCode, ct);
        if (scale is null || !HasScale(request.Amount, scale.Value))
            return Failure("Statement amount has more precision than the bank account currency supports.");

        var description = request.Description?.Trim();
        var externalReference = request.ExternalReference?.Trim();
        var hash = HashText(JsonSerializer.Serialize(new
        {
            reconciliationId,
            request.TransactionDate,
            Description = description,
            request.Amount,
            ExternalReference = externalReference
        }));
        var existing = await _db.BankTransactions.AsNoTracking()
            .FirstOrDefaultAsync(item => item.BankAccountId == bankAccount.Id &&
                                         item.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.ReconciliationId == reconciliationId &&
                   existing.Description == description &&
                   existing.Amount == request.Amount &&
                   existing.ExternalReference == externalReference &&
                   existing.TransactionDate == request.TransactionDate
                ? Success(existing.Id, alreadyApplied: true)
                : Failure("This bank import key was already used with a different statement transaction.");

        var bankTransaction = new BankTransaction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BankAccountId = bankAccount.Id,
            TransactionDate = request.TransactionDate,
            Description = description,
            Amount = request.Amount,
            ExternalReference = externalReference,
            IdempotencyKey = request.IdempotencyKey,
            ReconciliationId = reconciliation.Id
        };
        _db.BankTransactions.Add(bankTransaction);
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(bankTransaction.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(ct);
            _db.Entry(bankTransaction).State = EntityState.Detached;
            var concurrent = await _db.BankTransactions.AsNoTracking()
                .FirstOrDefaultAsync(item => item.BankAccountId == bankAccount.Id &&
                                             item.IdempotencyKey == request.IdempotencyKey, ct);
            return concurrent is not null && concurrent.ReconciliationId == reconciliationId &&
                   concurrent.Description == description &&
                   concurrent.Amount == request.Amount &&
                   concurrent.ExternalReference == externalReference &&
                   concurrent.TransactionDate == request.TransactionDate
                ? Success(concurrent.Id, alreadyApplied: true)
                : Failure("This bank import key was already used with a different statement transaction.");
        }
    }

    public async Task<FinanceOperationResult> MatchBankTransactionAsync(
        Guid transactionId,
        Guid journalLineId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Failure("No tenant resolved for this request.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var bankTransaction = await _db.BankTransactions
            .FromSqlInterpolated($"SELECT * FROM bank_transactions WHERE id = {transactionId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (bankTransaction is null)
            return Failure("Bank transaction not found.", notFound: true);
        if (bankTransaction.ReconciledAt is not null)
            return bankTransaction.MatchedJournalLineId == journalLineId
                ? Success(bankTransaction.Id, alreadyApplied: true)
                : Failure("Bank transaction is already matched to another journal line.");
        if (bankTransaction.ReconciliationId is not Guid reconciliationId)
            return Failure("Bank transaction is not assigned to a statement reconciliation.");
        var reconciliation = await _db.BankReconciliations
            .FromSqlInterpolated($"SELECT * FROM bank_reconciliations WHERE id = {reconciliationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reconciliation is null || reconciliation.Status != "Draft")
            return Failure("Bank reconciliation is not open for matching.");
        var bankAccount = await _db.BankAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == bankTransaction.BankAccountId, ct);
        if (bankAccount?.GlAccountId is not Guid glAccountId)
            return Failure("Bank account is missing its GL account mapping.");

        var joined = await (
                from line in _db.JournalLines
                join entry in _db.JournalEntries on line.JournalEntryId equals entry.Id
                where line.Id == journalLineId
                select new { Line = line, Entry = entry })
            .FirstOrDefaultAsync(ct);
        if (joined is null)
            return Failure("Journal line not found in this tenant.", notFound: true);
        if (joined.Entry.Status != "Posted" || joined.Line.AccountId != glAccountId)
            return Failure("Match must reference a posted journal line for this bank account's GL account.");
        if (joined.Entry.JournalDate < reconciliation.StatementFrom ||
            joined.Entry.JournalDate > reconciliation.StatementTo)
            return Failure("Journal line date must fall within the statement period.");

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        decimal lineAmount;
        if (joined.Line.TransactionAmount is decimal transactionAmount &&
            joined.Line.TransactionCurrencyCode == bankAccount.CurrencyCode)
            lineAmount = transactionAmount;
        else if (bankAccount.CurrencyCode == settings.BaseCurrencyCode &&
                 (joined.Line.TransactionCurrencyCode is null ||
                  joined.Line.TransactionCurrencyCode == settings.BaseCurrencyCode))
            lineAmount = joined.Line.Debit - joined.Line.Credit;
        else
            return Failure("Journal line has no transaction amount in the bank account currency.");
        if (lineAmount != bankTransaction.Amount)
            return Failure("Statement amount must exactly match the journal line amount and direction.");
        var alreadyMatched = await _db.BankTransactions.AsNoTracking()
            .AnyAsync(item => item.MatchedJournalLineId == journalLineId, ct);
        if (alreadyMatched)
            return Failure("Journal line is already matched to another bank transaction.");

        bankTransaction.MatchedJournalLineId = journalLineId;
        bankTransaction.ReconciledAt = DateTimeOffset.UtcNow;
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(bankTransaction.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(ct);
            _db.Entry(bankTransaction).State = EntityState.Detached;
            return Failure("Journal line was matched to another bank transaction concurrently.");
        }
    }

    public async Task<FinanceOperationResult> CompleteBankReconciliationAsync(
        Guid reconciliationId,
        Guid actorId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Failure("No tenant resolved for this request.");
        if (actorId == Guid.Empty)
            return Failure("A valid authenticated actor is required.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reconciliation = await _db.BankReconciliations
            .FromSqlInterpolated($"SELECT * FROM bank_reconciliations WHERE id = {reconciliationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reconciliation is null)
            return Failure("Bank reconciliation not found.", notFound: true);
        if (reconciliation.Status == "Completed")
            return Success(reconciliation.Id, alreadyApplied: true);
        var bankAccount = await _db.BankAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == reconciliation.BankAccountId, ct);
        if (bankAccount?.GlAccountId is not Guid glAccountId)
            return Failure("Bank account is missing its GL account mapping.");

        var statementItems = await _db.BankTransactions.AsNoTracking()
            .Where(item => item.ReconciliationId == reconciliation.Id)
            .ToListAsync(ct);
        if (statementItems.Any(item => item.MatchedJournalLineId is null || item.ReconciledAt is null))
            return Failure("Every imported statement transaction must be matched before reconciliation can complete.");
        var statementMovement = statementItems.Sum(item => item.Amount);
        if (reconciliation.OpeningBalance + statementMovement != reconciliation.ClosingBalance)
            return Failure("Statement opening balance plus imported transactions does not equal its closing balance.");

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        var periodLines = await (
                from line in _db.JournalLines.AsNoTracking()
                join entry in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
                where line.AccountId == glAccountId &&
                      entry.Status == "Posted" &&
                      entry.JournalDate >= reconciliation.StatementFrom &&
                      entry.JournalDate <= reconciliation.StatementTo
                select new { line.Id, line.Debit, line.Credit, line.TransactionCurrencyCode, line.TransactionAmount })
            .ToListAsync(ct);
        var matchedLineIds = await _db.BankTransactions.AsNoTracking()
            .Where(item => item.BankAccountId == bankAccount.Id && item.MatchedJournalLineId != null)
            .Select(item => item.MatchedJournalLineId!.Value)
            .ToListAsync(ct);
        if (periodLines.Any(line => !matchedLineIds.Contains(line.Id)))
            return Failure("Every posted GL movement for this bank account in the statement period must be imported and matched.");

        decimal ledgerMovement = 0;
        foreach (var line in periodLines)
        {
            if (line.TransactionAmount is decimal transactionAmount &&
                line.TransactionCurrencyCode == bankAccount.CurrencyCode)
            {
                ledgerMovement += transactionAmount;
            }
            else if (bankAccount.CurrencyCode == settings.BaseCurrencyCode &&
                     (line.TransactionCurrencyCode is null ||
                      line.TransactionCurrencyCode == settings.BaseCurrencyCode))
            {
                ledgerMovement += line.Debit - line.Credit;
            }
            else
            {
                return Failure("A GL movement has no transaction amount in the bank account currency.");
            }
        }
        if (reconciliation.OpeningBalance + ledgerMovement != reconciliation.ClosingBalance)
            return Failure("Bank statement closing balance does not agree with the posted GL bank-account balance.");

        reconciliation.Status = "Completed";
        reconciliation.CompletedAt = DateTimeOffset.UtcNow;
        reconciliation.CompletedByUserId = actorId;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(reconciliation.Id);
    }

    private async Task<FinanceOperationResult> SettleInvoiceAsync(
        Guid invoiceId,
        SettleInvoiceRequest request,
        bool isPayable,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (request.IdempotencyKey == Guid.Empty || request.BankAccountId == Guid.Empty ||
            request.Amount <= 0 || request.Amount > MaximumJournalLineAmount ||
            decimal.Round(request.Amount, 4) != request.Amount ||
            request.PaymentMethod?.Length > 80 || request.Reference?.Length > 120)
            return Failure("Settlement requires a non-zero idempotency key, bank account, positive amount, and valid references.");

        var requestHash = HashText(JsonSerializer.Serialize(new
        {
            InvoiceId = invoiceId,
            request.BankAccountId,
            request.InvoiceAmount,
            request.Amount,
            request.TransactionDate,
            PaymentMethod = request.PaymentMethod?.Trim(),
            Reference = request.Reference?.Trim(),
            Type = isPayable ? "AP" : "AR"
        }));
        var existingReceipt = isPayable
            ? await _db.ApPayments.AsNoTracking()
                .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct)
            : null;
        var existingPayment = !isPayable
            ? await _db.ArReceipts.AsNoTracking()
                .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct)
            : null;
        if (existingReceipt is not null || existingPayment is not null)
        {
            var priorHash = existingReceipt?.RequestHash ?? existingPayment?.RequestHash;
            var priorId = existingReceipt?.Id ?? existingPayment?.Id;
            return priorHash == requestHash
                ? Success(priorId!.Value, alreadyApplied: true)
                : Failure("This settlement idempotency key was already used with a different request.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        ArInvoice? arInvoice = null;
        ApInvoice? apInvoice = null;
        if (isPayable)
            apInvoice = await _db.ApInvoices
                .FromSqlInterpolated($"SELECT * FROM ap_invoices WHERE id = {invoiceId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
        else
            arInvoice = await _db.ArInvoices
                .FromSqlInterpolated($"SELECT * FROM ar_invoices WHERE id = {invoiceId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
        if (arInvoice is null && apInvoice is null)
            return Failure(isPayable ? "AP invoice not found." : "AR invoice not found.", notFound: true);
        var invoiceBalance = isPayable ? apInvoice!.Balance : arInvoice!.Balance;
        var invoiceCurrency = isPayable ? apInvoice!.CurrencyCode : arInvoice!.CurrencyCode;
        var invoiceRate = isPayable ? apInvoice!.InvoiceFxRate : arInvoice!.InvoiceFxRate;
        var invoiceTotal = isPayable ? apInvoice!.Total : arInvoice!.Total;
        var invoiceTax = isPayable ? apInvoice!.Tax : arInvoice!.Tax;
        var invoiceBaseBalance = isPayable ? apInvoice!.BaseBalance : arInvoice!.BaseBalance;
        var invoiceIdempotencyKey = isPayable ? apInvoice!.IdempotencyKey : arInvoice!.IdempotencyKey;
        var invoiceBasis = isPayable ? apInvoice!.AccountingBasis : arInvoice!.AccountingBasis;
        if (invoiceIdempotencyKey is null || invoiceRate is null || invoiceBaseBalance is null)
            return Failure("Legacy invoice is missing posting currency data; migrate its opening balance before settling.");
        if (invoiceBasis is not ("Accrual" or "Cash"))
            return Failure("Invoice accounting basis is missing; migrate the legacy invoice before settling.");
        var inFlightIdempotent = isPayable
            ? await _db.ApPayments.AsNoTracking()
                .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct)
            : null;
        var inFlightReceipt = !isPayable
            ? await _db.ArReceipts.AsNoTracking()
                .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct)
            : null;
        if (inFlightIdempotent is not null || inFlightReceipt is not null)
        {
            var priorHash = inFlightIdempotent?.RequestHash ?? inFlightReceipt?.RequestHash;
            var priorId = inFlightIdempotent?.Id ?? inFlightReceipt?.Id;
            return priorHash == requestHash
                ? Success(priorId!.Value, alreadyApplied: true)
                : Failure("This settlement idempotency key was already used with a different request.");
        }
        if (invoiceBalance <= 0 || (isPayable ? apInvoice!.Status : arInvoice!.Status) == "Paid")
            return Failure("Invoice has no outstanding balance.");

        var bankAccount = await _db.BankAccounts
            .FromSqlInterpolated($"SELECT * FROM bank_accounts WHERE id = {request.BankAccountId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (bankAccount is null)
            return Failure("Bank account not found.", notFound: true);
        if (!bankAccount.IsActive || bankAccount.GlAccountId is not Guid bankGlAccountId)
            return Failure("Settlement bank account must be active and mapped to a GL account.");
        var venueId = isPayable ? apInvoice!.VenueId : arInvoice!.VenueId;
        if (bankAccount.VenueId is Guid bankVenueId && bankVenueId != venueId)
            return Failure("Settlement bank account must be tenant-wide or belong to the invoice venue.");
        if (!await AccountMatchesAsync(bankGlAccountId, "Asset", "Debit", venueId, ct))
            return Failure("Settlement bank account's GL mapping must be active and available to the invoice venue.");
        if (await IsInCompletedBankStatementAsync([bankGlAccountId], request.TransactionDate, ct))
            return Failure("A completed bank reconciliation prevents settlements on that account and transaction date.");

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        var bankScale = await GetCurrencyScaleAsync(bankAccount.CurrencyCode, ct);
        var invoiceScale = await GetCurrencyScaleAsync(invoiceCurrency, ct);
        var baseScale = await GetCurrencyScaleAsync(settings.BaseCurrencyCode, ct);
        if (bankScale is null || invoiceScale is null || baseScale is null ||
            !HasScale(request.Amount, bankScale.Value) ||
            !HasScale(request.InvoiceAmount, invoiceScale.Value) ||
            request.InvoiceAmount <= 0 ||
            request.InvoiceAmount > invoiceBalance)
            return Failure("Settlement amount uses an unsupported currency or precision.");
        var bankRate = await GetApprovedRateAsync(
            bankAccount.CurrencyCode, settings.BaseCurrencyCode, request.TransactionDate, ct);
        if (bankRate is null)
            return Failure($"No approved {bankAccount.CurrencyCode} to {settings.BaseCurrencyCode} rate is effective on the settlement date.");
        var baseAmount = ConvertToBase(request.Amount, bankRate.Value, baseScale.Value);
        if (baseAmount <= 0 || baseAmount > MaximumJournalLineAmount)
            return Failure("Settlement amount is outside the tenant base-currency ledger range.");
        var invoiceSettlementRate = await GetApprovedRateAsync(
            invoiceCurrency, settings.BaseCurrencyCode, request.TransactionDate, ct);
        if (invoiceSettlementRate is null)
            return Failure($"No approved {invoiceCurrency} to {settings.BaseCurrencyCode} rate is effective on the settlement date.");
        var expectedBaseAmount = ConvertToBase(
            request.InvoiceAmount, invoiceSettlementRate.Value, baseScale.Value);
        if (expectedBaseAmount != baseAmount)
            return Failure("Bank settlement amount must equal the applied invoice amount at the approved settlement-date rate; post fees or discounts separately.");
        var appliedAmount = request.InvoiceAmount;
        var closesInvoice = appliedAmount == invoiceBalance;
        var remainingBalance = closesInvoice
            ? 0
            : decimal.Round(invoiceBalance - appliedAmount, invoiceScale.Value, MidpointRounding.AwayFromZero);
        if (remainingBalance < 0)
            return Failure("Settlement exceeds the invoice's outstanding balance.");
        if (await LockOpenPeriodAsync(request.TransactionDate, ct) is null)
            return Failure("No open accounting period covers this settlement date.");

        var receiptId = Guid.NewGuid();
        var sourceType = isPayable ? "ap_payment" : "ar_receipt";
        var journal = CreatePostedJournal(
            tenantId,
            venueId,
            request.TransactionDate,
            sourceType,
            receiptId,
            requestHash,
            request.IdempotencyKey,
            settings.BaseCurrencyCode,
            isPayable ? $"AP payment {apInvoice!.InvoiceNumber}" : $"AR receipt {arInvoice!.InvoiceNumber}");
        var journalLines = new List<JournalLine>();
        var carryBase = 0m;
        if (invoiceBasis == "Accrual")
        {
            carryBase = closesInvoice
                ? invoiceBaseBalance.Value
                : decimal.Round(
                    invoiceBaseBalance.Value * appliedAmount / invoiceBalance,
                    baseScale.Value,
                    MidpointRounding.AwayFromZero);
            if (carryBase < 0)
                return Failure("Invoice base-currency carrying balance is invalid.");
            var fxDifference = baseAmount - carryBase;
            var invoiceAccountId = isPayable
                ? apInvoice!.PayableAccountId
                : arInvoice!.ReceivableAccountId;
            if (invoiceAccountId is not Guid subledgerAccountId)
                return Failure("Invoice is missing its receivable/payable account mapping.");
            var gainLossAccountId = fxDifference == 0
                ? null
                : fxDifference > 0
                    ? (isPayable ? settings.RealizedFxLossAccountId : settings.RealizedFxGainAccountId)
                    : (isPayable ? settings.RealizedFxGainAccountId : settings.RealizedFxLossAccountId);
            if (fxDifference != 0 && gainLossAccountId is not Guid)
                return Failure("Configure realized FX gain and loss accounts before settling invoices with an exchange difference.");

            if (isPayable)
            {
                journalLines.Add(NewJournalLine(tenantId, journal.Id, subledgerAccountId,
                    carryBase, 0, "Accounts payable settlement", invoiceCurrency, appliedAmount));
                journalLines.Add(NewJournalLine(tenantId, journal.Id, bankGlAccountId,
                    0, baseAmount, request.Reference, bankAccount.CurrencyCode, -request.Amount));
                if (fxDifference > 0)
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, gainLossAccountId!.Value,
                        fxDifference, 0, "Realized FX loss", settings.BaseCurrencyCode, fxDifference));
                else if (fxDifference < 0)
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, gainLossAccountId!.Value,
                        0, -fxDifference, "Realized FX gain", settings.BaseCurrencyCode, fxDifference));
            }
            else
            {
                journalLines.Add(NewJournalLine(tenantId, journal.Id, bankGlAccountId,
                    baseAmount, 0, request.Reference, bankAccount.CurrencyCode, request.Amount));
                journalLines.Add(NewJournalLine(tenantId, journal.Id, subledgerAccountId,
                    0, carryBase, "Accounts receivable settlement", invoiceCurrency, -appliedAmount));
                if (fxDifference > 0)
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, gainLossAccountId!.Value,
                        0, fxDifference, "Realized FX gain", settings.BaseCurrencyCode, -fxDifference));
                else if (fxDifference < 0)
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, gainLossAccountId!.Value,
                        -fxDifference, 0, "Realized FX loss", settings.BaseCurrencyCode, -fxDifference));
            }
        }
        else
        {
            var previousApplied = invoiceTotal - invoiceBalance;
            var taxBefore = decimal.Round(invoiceTax * previousApplied / invoiceTotal, invoiceScale.Value,
                MidpointRounding.AwayFromZero);
            var taxAfter = closesInvoice
                ? invoiceTax
                : decimal.Round(invoiceTax * (previousApplied + appliedAmount) / invoiceTotal, invoiceScale.Value,
                    MidpointRounding.AwayFromZero);
            var taxApplied = taxAfter - taxBefore;
            var taxBase = taxApplied > 0
                ? decimal.Round(baseAmount * taxApplied / appliedAmount, baseScale.Value, MidpointRounding.AwayFromZero)
                : 0;
            var revenueBase = baseAmount - taxBase;
            if (taxBase > 0)
            {
                var taxAccountId = isPayable ? apInvoice!.TaxAccountId : arInvoice!.TaxAccountId;
                if (taxAccountId is not Guid)
                    return Failure("Invoice is missing its tax account mapping.");
                if (isPayable)
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, taxAccountId.Value,
                        taxBase, 0, "Recoverable tax", invoiceCurrency, taxApplied));
                else
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, taxAccountId.Value,
                        0, taxBase, "Tax payable", invoiceCurrency, -taxApplied));
            }
            var operationAccountId = isPayable ? apInvoice!.ExpenseAccountId : arInvoice!.RevenueAccountId;
            if (operationAccountId is not Guid)
                return Failure("Invoice is missing its expense/revenue account mapping.");
            if (isPayable)
            {
                if (revenueBase > 0)
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, operationAccountId.Value,
                        revenueBase, 0, "Expense recognized on payment", invoiceCurrency, appliedAmount - taxApplied));
                journalLines.Add(NewJournalLine(tenantId, journal.Id, bankGlAccountId,
                    0, baseAmount, request.Reference, bankAccount.CurrencyCode, -request.Amount));
            }
            else
            {
                journalLines.Add(NewJournalLine(tenantId, journal.Id, bankGlAccountId,
                    baseAmount, 0, request.Reference, bankAccount.CurrencyCode, request.Amount));
                if (revenueBase > 0)
                    journalLines.Add(NewJournalLine(tenantId, journal.Id, operationAccountId.Value,
                        0, revenueBase, "Revenue recognized on receipt", invoiceCurrency, -(appliedAmount - taxApplied)));
            }
        }

        if (journalLines.Count < 2)
            return Failure("Settlement did not produce a valid double-entry journal.");
        _db.JournalEntries.Add(journal);
        _db.JournalLines.AddRange(journalLines);

        if (isPayable)
        {
            apInvoice!.Balance = remainingBalance;
            if (invoiceBasis == "Accrual")
                apInvoice.BaseBalance = invoiceBaseBalance!.Value - carryBase;
            apInvoice.Status = remainingBalance == 0 ? "Paid" : "Partial";
            _db.ApPayments.Add(new ApPayment
            {
                Id = receiptId,
                TenantId = tenantId,
                InvoiceId = apInvoice.Id,
                Amount = appliedAmount,
                CurrencyCode = invoiceCurrency,
                PaymentMethod = request.PaymentMethod?.Trim(),
                Reference = request.Reference?.Trim(),
                PaidAt = DateAtUtc(request.TransactionDate),
                BankAccountId = bankAccount.Id,
                SettlementAmount = request.Amount,
                SettlementCurrencyCode = bankAccount.CurrencyCode,
                SettlementFxRate = bankRate.Value,
                InvoiceSettlementFxRate = invoiceSettlementRate.Value,
                BaseAmount = baseAmount,
                CarryingBaseAmount = carryBase,
                JournalEntryId = journal.Id,
                IdempotencyKey = request.IdempotencyKey,
                RequestHash = requestHash
            });
        }
        else
        {
            arInvoice!.Balance = remainingBalance;
            if (invoiceBasis == "Accrual")
                arInvoice.BaseBalance = invoiceBaseBalance!.Value - carryBase;
            arInvoice.Status = remainingBalance == 0 ? "Paid" : "Partial";
            _db.ArReceipts.Add(new ArReceipt
            {
                Id = receiptId,
                TenantId = tenantId,
                InvoiceId = arInvoice.Id,
                Amount = appliedAmount,
                CurrencyCode = invoiceCurrency,
                PaymentMethod = request.PaymentMethod?.Trim(),
                Reference = request.Reference?.Trim(),
                ReceivedAt = DateAtUtc(request.TransactionDate),
                BankAccountId = bankAccount.Id,
                SettlementAmount = request.Amount,
                SettlementCurrencyCode = bankAccount.CurrencyCode,
                SettlementFxRate = bankRate.Value,
                InvoiceSettlementFxRate = invoiceSettlementRate.Value,
                BaseAmount = baseAmount,
                CarryingBaseAmount = carryBase,
                JournalEntryId = journal.Id,
                IdempotencyKey = request.IdempotencyKey,
                RequestHash = requestHash
            });
        }

        try
        {
            await _db.SaveChangesAsync(ct);
            journal.Status = "Posted";
            journal.PostedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(receiptId);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(ct);
            DetachAddedEntries();
            var concurrentHash = isPayable
                ? await _db.ApPayments.AsNoTracking()
                    .Where(item => item.IdempotencyKey == request.IdempotencyKey)
                    .Select(item => item.RequestHash)
                    .FirstOrDefaultAsync(ct)
                : await _db.ArReceipts.AsNoTracking()
                    .Where(item => item.IdempotencyKey == request.IdempotencyKey)
                    .Select(item => item.RequestHash)
                    .FirstOrDefaultAsync(ct);
            return concurrentHash == requestHash
                ? Success(receiptId, alreadyApplied: true)
                : Failure("Settlement conflicts with an existing transaction or invoice number.");
        }
    }

    private async Task<FinanceOperationResult> ResolveInvoiceDuplicateAsync(
        Guid key,
        string hash,
        CancellationToken ct,
        bool isAp = false)
    {
        if (isAp)
        {
            var byKey = await _db.ApInvoices.AsNoTracking()
                .FirstOrDefaultAsync(item => item.IdempotencyKey == key, ct);
            if (byKey is not null)
                return byKey.RequestHash == hash
                    ? Success(byKey.Id, alreadyApplied: true)
                    : Failure("This idempotency key was already used with a different AP invoice.");
            return Failure("An AP invoice with this supplier invoice number already exists.");
        }
        var arByKey = await _db.ArInvoices.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == key, ct);
        return arByKey is not null
            ? arByKey.RequestHash == hash
                ? Success(arByKey.Id, alreadyApplied: true)
                : Failure("This idempotency key was already used with a different AR invoice.")
            : Failure("An AR invoice with this invoice number already exists.");
    }

    private async Task<FinanceInvoiceValidation> ValidateInvoiceRequestAsync(
        Guid idempotencyKey,
        string invoiceNumber,
        string currencyCode,
        DateOnly invoiceDate,
        decimal subtotal,
        decimal tax,
        DateOnly? dueDate,
        string? memo,
        CancellationToken ct)
    {
        if (idempotencyKey == Guid.Empty || string.IsNullOrWhiteSpace(invoiceNumber) ||
            invoiceNumber.Trim().Length > 100 || string.IsNullOrWhiteSpace(currencyCode) ||
            subtotal <= 0 || tax < 0 || subtotal > MaximumJournalLineAmount ||
            tax > MaximumJournalLineAmount || subtotal + tax > MaximumJournalLineAmount ||
            decimal.Round(subtotal, 4) != subtotal || decimal.Round(tax, 4) != tax ||
            memo?.Length > 500)
            return new("Invoice requires an idempotency key, number, positive subtotal, valid tax, and supported field lengths.",
                null, null, 0, 0);
        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return new("Finance settings were not initialized for this tenant.", null, null, 0, 0);
        var code = currencyCode.Trim().ToUpperInvariant();
        var invoiceScale = await GetCurrencyScaleAsync(code, ct);
        var baseScale = await GetCurrencyScaleAsync(settings.BaseCurrencyCode, ct);
        if (invoiceScale is null || baseScale is null)
            return new("Invoice and tenant base currencies must be supported ISO currencies with at most four minor units.",
                null, null, 0, 0);
        if (!HasScale(subtotal, invoiceScale.Value) || !HasScale(tax, invoiceScale.Value))
            return new("Invoice amounts have more precision than the invoice currency supports.",
                null, null, 0, 0);
        if (decimal.Round(subtotal + tax, invoiceScale.Value, MidpointRounding.AwayFromZero) != subtotal + tax)
            return new("Invoice total is not representable in the invoice currency.", null, null, 0, 0);
        return new(null, code, settings, invoiceScale.Value, baseScale.Value);
    }

    private async Task<bool> AccountMatchesAsync(
        Guid accountId,
        string accountType,
        string normalBalance,
        Guid? venueId,
        CancellationToken ct)
    {
        var account = await _db.ChartOfAccounts.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == accountId, ct);
        return account is not null && account.IsActive &&
               account.AccountType == accountType &&
               account.NormalBalance == normalBalance &&
               (account.VenueId is null || account.VenueId == venueId);
    }

    private async Task<bool> ValidateVenueAsync(Guid? venueId, CancellationToken ct) =>
        venueId is null || await _db.Venues.AnyAsync(venue => venue.Id == venueId, ct);

    private async Task<int?> GetCurrencyScaleAsync(string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        var minorUnits = await _db.IsoCurrencies.AsNoTracking()
            .Where(currency => currency.Code == code)
            .Select(currency => currency.MinorUnits)
            .FirstOrDefaultAsync(ct);
        return int.TryParse(minorUnits, NumberStyles.None, CultureInfo.InvariantCulture, out var scale) &&
               scale is >= 0 and <= 4
            ? scale
            : null;
    }

    private async Task<decimal?> GetApprovedRateAsync(
        string sourceCurrency,
        string baseCurrency,
        DateOnly effectiveDate,
        CancellationToken ct)
    {
        if (sourceCurrency == baseCurrency)
            return 1m;
        return await _db.TenantExchangeRates.AsNoTracking()
            .Where(rate => rate.SourceCurrencyCode == sourceCurrency &&
                           rate.TargetCurrencyCode == baseCurrency &&
                           rate.Status == "Approved" &&
                           rate.EffectiveFrom <= effectiveDate)
            .OrderByDescending(rate => rate.EffectiveFrom)
            .Select(rate => (decimal?)rate.Rate)
            .FirstOrDefaultAsync(ct);
    }

    private static decimal ConvertToBase(decimal amount, decimal rate, int baseScale) =>
        decimal.Round(amount * rate, baseScale, MidpointRounding.AwayFromZero);

    private static bool HasScale(decimal amount, int scale) =>
        decimal.Round(amount, scale, MidpointRounding.AwayFromZero) == amount;

    private static DateTimeOffset DateAtUtc(DateOnly date) =>
        new(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    private JournalEntry CreatePostedJournal(
        Guid tenantId,
        Guid? venueId,
        DateOnly date,
        string sourceType,
        Guid sourceId,
        string requestHash,
        Guid sourceIdempotencyKey,
        string baseCurrency,
        string description)
    {
        var journalKey = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{sourceType}:{sourceIdempotencyKey:N}"))[..16]);
        return new JournalEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = venueId,
            JournalDate = date,
            SourceType = sourceType,
            SourceId = sourceId,
            Description = description,
            Status = "Draft",
            CreatedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = journalKey,
            RequestHash = requestHash,
            CurrencyCode = baseCurrency
        };
    }

    private static JournalLine NewJournalLine(
        Guid tenantId,
        Guid journalId,
        Guid accountId,
        decimal debit,
        decimal credit,
        string? memo,
        string currencyCode,
        decimal transactionAmount) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            JournalEntryId = journalId,
            AccountId = accountId,
            Debit = debit,
            Credit = credit,
            Memo = memo,
            TransactionCurrencyCode = currencyCode,
            TransactionAmount = transactionAmount
        };

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private void DetachAddedEntries()
    {
        foreach (var entry in _db.ChangeTracker.Entries().Where(entry => entry.State == EntityState.Added).ToArray())
            entry.State = EntityState.Detached;
    }
}
