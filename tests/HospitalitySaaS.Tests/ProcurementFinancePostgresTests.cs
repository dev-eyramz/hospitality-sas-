using EFCore.NamingConventions;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Application.Suppliers;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class FinancePostgresFactAttribute : FactAttribute
{
    public FinancePostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FINANCE_TEST_CONNECTION_STRING")))
            Skip = "Set FINANCE_TEST_CONNECTION_STRING to a disposable PostgreSQL database migrated through 087.";
    }
}

[Collection(PostgresIntegrationCollection.Name)]
public sealed class ProcurementFinancePostgresTests
{
    [FinancePostgresFact]
    public async Task PurchaseOrderReceiptCanBeMatchedToOnePostedApInvoice()
    {
        var connectionString = Environment.GetEnvironmentVariable("FINANCE_TEST_CONNECTION_STRING")!;
        var tenantId = Guid.NewGuid();
        var venueId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var inventoryItemId = Guid.NewGuid();
        var inventoryAccountId = Guid.NewGuid();
        var payableAccountId = Guid.NewGuid();
        var cashAccountId = Guid.NewGuid();
        var receivableAccountId = Guid.NewGuid();
        var revenueAccountId = Guid.NewGuid();
        var arCashAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var subdomain = $"finance-{Guid.NewGuid():N}";
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        try
        {
            await using (var connection = new NpgsqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                var seedSql = """
                    INSERT INTO tenants (id, name, subdomain, country_code, currency_code, timezone)
                    VALUES (@tenantId, 'Procurement finance test', @subdomain, 'USA', 'USD', 'UTC');
                    INSERT INTO venues (id, tenant_id, name, venue_type)
                    VALUES (@venueId, @tenantId, 'Test venue', 'Restaurant');
                    INSERT INTO suppliers (id, tenant_id, name)
                    VALUES (@supplierId, @tenantId, 'Test supplier');
                    INSERT INTO inventory_items
                        (id, tenant_id, venue_id, name, unit, current_quantity, reorder_threshold)
                    VALUES (@itemId, @tenantId, @venueId, 'Test stock', 'Each', 3, 0);
                    INSERT INTO chart_of_accounts
                        (id, tenant_id, code, name, account_type, normal_balance)
                    VALUES
                        (@inventoryAccountId, @tenantId, 'TEST-INVENTORY', 'Inventory asset', 'Asset', 'Debit'),
                        (@payableAccountId, @tenantId, 'TEST-AP', 'Accounts payable', 'Liability', 'Credit'),
                        (@cashAccountId, @tenantId, 'TEST-CASH', 'Operating bank', 'Asset', 'Debit'),
                        (@receivableAccountId, @tenantId, 'TEST-AR', 'Accounts receivable', 'Asset', 'Debit'),
                        (@revenueAccountId, @tenantId, 'TEST-REVENUE', 'Test revenue', 'Revenue', 'Credit'),
                        (@arCashAccountId, @tenantId, 'TEST-AR-CASH', 'Customer receipts bank', 'Asset', 'Debit'),
                        (@expenseAccountId, @tenantId, 'TEST-EXPENSE', 'Test expense', 'Expense', 'Debit');
                    INSERT INTO customers (id, tenant_id, first_name, last_name)
                    VALUES (@customerId, @tenantId, 'Finance', 'Customer');
                    INSERT INTO accounting_periods
                        (tenant_id, venue_id, period_start, period_end, status)
                    VALUES (@tenantId, NULL, '2000-01-01', '2100-12-31', 'Open');
                    """;
                await using var command = new NpgsqlCommand(seedSql, connection, transaction);
                command.Parameters.AddWithValue("tenantId", tenantId);
                command.Parameters.AddWithValue("subdomain", subdomain);
                command.Parameters.AddWithValue("venueId", venueId);
                command.Parameters.AddWithValue("supplierId", supplierId);
                command.Parameters.AddWithValue("itemId", inventoryItemId);
                command.Parameters.AddWithValue("inventoryAccountId", inventoryAccountId);
                command.Parameters.AddWithValue("payableAccountId", payableAccountId);
                command.Parameters.AddWithValue("cashAccountId", cashAccountId);
                command.Parameters.AddWithValue("receivableAccountId", receivableAccountId);
                command.Parameters.AddWithValue("revenueAccountId", revenueAccountId);
                command.Parameters.AddWithValue("arCashAccountId", arCashAccountId);
                command.Parameters.AddWithValue("expenseAccountId", expenseAccountId);
                command.Parameters.AddWithValue("customerId", customerId);
                await command.ExecuteNonQueryAsync();
                await transaction.CommitAsync();
            }

            var tenantContext = new TenantContext();
            tenantContext.Set(tenantId, subdomain);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connectionString)
                .UseSnakeCaseNamingConvention()
                .Options;

            await using (var db = new AppDbContext(options, tenantContext))
            {
                var supplierService = new SupplierService(db, tenantContext);
                var financeService = new FinanceService(db, tenantContext);
                var order = await supplierService.CreatePurchaseOrderAsync(
                    new CreatePurchaseOrderRequest(
                        venueId,
                        supplierId,
                        DateTimeOffset.UtcNow.AddDays(1),
                        "PostgreSQL end-to-end test",
                        [new PurchaseOrderLineRequest(inventoryItemId, 4m, 12.5m)]),
                    CancellationToken.None);
                Assert.True(order.Success, order.Error);

                var submittedRows = await db.PurchaseOrders
                    .Where(item => item.Id == order.Id)
                    .ExecuteUpdateAsync(update => update.SetProperty(
                        item => item.Status,
                        HospitalitySaaS.Domain.Entities.PurchaseOrderStatus.Submitted));
                Assert.Equal(1, submittedRows);
                db.ChangeTracker.Clear();

                var invoiceRequest = new CreateApInvoiceRequest(
                    Guid.NewGuid(),
                    supplierId,
                    venueId,
                    "TEST-INV-001",
                    "USD",
                    today,
                    50m,
                    0m,
                    payableAccountId,
                    inventoryAccountId,
                    null,
                    today.AddDays(30),
                    "Matched purchase order",
                    order.Id);

                var prematureInvoice = await financeService.CreateApInvoiceAsync(
                    invoiceRequest,
                    CancellationToken.None);
                Assert.False(prematureInvoice.Success);
                Assert.Contains("fully received", prematureInvoice.Error);

                var received = await supplierService.ReceivePurchaseOrderAsync(
                    order.Id!.Value,
                    CancellationToken.None);
                Assert.True(received.Success, received.Error);

                var invoice = await financeService.CreateApInvoiceAsync(
                    invoiceRequest,
                    CancellationToken.None);
                Assert.True(invoice.Success, invoice.Error);

                var retry = await financeService.CreateApInvoiceAsync(
                    invoiceRequest,
                    CancellationToken.None);
                Assert.True(retry.Success, retry.Error);
                Assert.True(retry.AlreadyApplied);

                var duplicate = await financeService.CreateApInvoiceAsync(
                    invoiceRequest with
                    {
                        IdempotencyKey = Guid.NewGuid(),
                        InvoiceNumber = "TEST-INV-002"
                    },
                    CancellationToken.None);
                Assert.False(duplicate.Success);
                Assert.Contains("already has a linked AP invoice", duplicate.Error);

                var stock = await db.InventoryItems.AsNoTracking()
                    .SingleAsync(item => item.Id == inventoryItemId);
                Assert.Equal(7m, stock.CurrentQuantity);
                Assert.Equal(12.5m, stock.UnitCost);
                Assert.Equal(1, await db.StockMovements.CountAsync(item =>
                    item.InventoryItemId == inventoryItemId &&
                    item.MovementType == HospitalitySaaS.Domain.Entities.StockMovementType.Received));

                var apInvoice = await db.ApInvoices.AsNoTracking()
                    .SingleAsync(item => item.Id == invoice.Id);
                Assert.Equal(order.Id, apInvoice.PurchaseOrderId);
                Assert.Equal(50m, apInvoice.Subtotal);
                Assert.Equal("Posted", await db.JournalEntries
                    .Where(entry => entry.Id == apInvoice.JournalEntryId)
                    .Select(entry => entry.Status)
                    .SingleAsync());
                Assert.Equal(50m, await db.JournalLines
                    .Where(line => line.JournalEntryId == apInvoice.JournalEntryId && line.AccountId == inventoryAccountId)
                    .SumAsync(line => line.Debit));
                Assert.Equal(50m, await db.JournalLines
                    .Where(line => line.JournalEntryId == apInvoice.JournalEntryId && line.AccountId == payableAccountId)
                    .SumAsync(line => line.Credit));

                var bankAccount = await financeService.CreateBankAccountAsync(
                    new CreateBankAccountRequest(
                        null,
                        cashAccountId,
                        "Test operating bank",
                        null,
                        "USD",
                        100m),
                    CancellationToken.None);
                Assert.True(bankAccount.Success, bankAccount.Error);

                var payment = await financeService.PayApInvoiceAsync(
                    apInvoice.Id,
                    new SettleInvoiceRequest(
                        Guid.NewGuid(),
                        bankAccount.Id!.Value,
                        50m,
                        50m,
                        today,
                        "Bank transfer",
                        "TEST-PAYMENT-001"),
                    CancellationToken.None);
                Assert.True(payment.Success, payment.Error);

                var paymentJournalId = await db.ApPayments.AsNoTracking()
                    .Where(item => item.Id == payment.Id)
                    .Select(item => item.JournalEntryId)
                    .SingleAsync();
                var bankLine = await db.JournalLines.AsNoTracking()
                    .SingleAsync(line => line.JournalEntryId == paymentJournalId &&
                                         line.AccountId == cashAccountId);
                Assert.Equal(0m, bankLine.Debit);
                Assert.Equal(50m, bankLine.Credit);

                var reconciliation = await financeService.CreateBankReconciliationAsync(
                    new CreateBankReconciliationRequest(
                        bankAccount.Id.Value,
                        today,
                        today,
                        100m,
                        50m),
                    CancellationToken.None);
                Assert.True(reconciliation.Success, reconciliation.Error);

                var imported = await financeService.ImportBankTransactionAsync(
                    reconciliation.Id!.Value,
                    new ImportBankTransactionRequest(
                        Guid.NewGuid(),
                        today,
                        "Supplier invoice payment",
                        -50m,
                        "TEST-PAYMENT-001"),
                    CancellationToken.None);
                Assert.True(imported.Success, imported.Error);

                var matched = await financeService.MatchBankTransactionAsync(
                    imported.Id!.Value,
                    bankLine.Id,
                    CancellationToken.None);
                Assert.True(matched.Success, matched.Error);

                var completedReconciliation = await financeService.CompleteBankReconciliationAsync(
                    reconciliation.Id.Value,
                    actorId,
                    CancellationToken.None);
                Assert.True(completedReconciliation.Success, completedReconciliation.Error);
                Assert.True(completedReconciliation.AlreadyApplied is false);
                Assert.NotNull(paymentJournalId);
                var reverseSettledBankMovement = await financeService.ReverseJournalAsync(
                    paymentJournalId.Value,
                    Guid.NewGuid(),
                    today,
                    "Attempt to reverse a reconciled bank movement",
                    CancellationToken.None);
                Assert.False(reverseSettledBankMovement.Success);
                Assert.Contains("completed bank reconciliation", reverseSettledBankMovement.Error);
                Assert.True(await db.ApInvoices.AsNoTracking()
                    .Where(item => item.Id == apInvoice.Id)
                    .Select(item => item.Status == "Paid" && item.Balance == 0)
                    .SingleAsync());

                var postReconciliationInvoice = await financeService.CreateApInvoiceAsync(
                    new CreateApInvoiceRequest(
                        Guid.NewGuid(),
                        supplierId,
                        venueId,
                        "TEST-INV-003",
                        "USD",
                        today,
                        10m,
                        0m,
                        payableAccountId,
                        expenseAccountId,
                        null,
                        today.AddDays(30),
                        "Post-reconciliation payment"),
                    CancellationToken.None);
                Assert.True(postReconciliationInvoice.Success, postReconciliationInvoice.Error);

                var settlementToClosedStatement = await financeService.PayApInvoiceAsync(
                    postReconciliationInvoice.Id!.Value,
                    new SettleInvoiceRequest(
                        Guid.NewGuid(),
                        bankAccount.Id.Value,
                        10m,
                        10m,
                        today,
                        "Bank transfer",
                        "TEST-PAYMENT-002"),
                    CancellationToken.None);
                Assert.False(settlementToClosedStatement.Success);
                Assert.Contains("completed bank reconciliation", settlementToClosedStatement.Error);

                var bankJournalDraft = await financeService.CreateJournalDraftAsync(
                    new CreateJournalDraftRequest(
                        Guid.NewGuid(),
                        today,
                        null,
                        "Attempt to alter reconciled bank balance",
                        [
                            new JournalLineRequest(payableAccountId, 5m, 0m, "Test debit"),
                            new JournalLineRequest(cashAccountId, 0m, 5m, "Test bank credit")
                        ]),
                    CancellationToken.None);
                Assert.True(bankJournalDraft.Success, bankJournalDraft.Error);
                var bankJournalPost = await financeService.PostJournalAsync(
                    bankJournalDraft.Id!.Value,
                    CancellationToken.None);
                Assert.False(bankJournalPost.Success);
                Assert.Contains("completed bank reconciliation", bankJournalPost.Error);
                Assert.Equal("Draft", await db.JournalEntries.AsNoTracking()
                    .Where(entry => entry.Id == bankJournalDraft.Id)
                    .Select(entry => entry.Status)
                    .SingleAsync());

                var arBankAccount = await financeService.CreateBankAccountAsync(
                    new CreateBankAccountRequest(
                        null,
                        arCashAccountId,
                        "Test customer receipts bank",
                        null,
                        "USD",
                        0m),
                    CancellationToken.None);
                Assert.True(arBankAccount.Success, arBankAccount.Error);

                var arInvoice = await financeService.CreateArInvoiceAsync(
                    new CreateArInvoiceRequest(
                        Guid.NewGuid(),
                        customerId,
                        venueId,
                        "TEST-AR-001",
                        "USD",
                        today,
                        40m,
                        0m,
                        receivableAccountId,
                        revenueAccountId,
                        null,
                        today.AddDays(30),
                        "Test customer invoice"),
                    CancellationToken.None);
                Assert.True(arInvoice.Success, arInvoice.Error);

                var receipt = await financeService.ReceiveArPaymentAsync(
                    arInvoice.Id!.Value,
                    new SettleInvoiceRequest(
                        Guid.NewGuid(),
                        arBankAccount.Id!.Value,
                        40m,
                        40m,
                        today,
                        "Bank transfer",
                        "TEST-RECEIPT-001"),
                    CancellationToken.None);
                Assert.True(receipt.Success, receipt.Error);
                Assert.True(await db.ArInvoices.AsNoTracking()
                    .Where(item => item.Id == arInvoice.Id)
                    .Select(item => item.Status == "Paid" && item.Balance == 0)
                    .SingleAsync());

                var draft = await financeService.CreateJournalDraftAsync(
                    new CreateJournalDraftRequest(
                        Guid.NewGuid(),
                        today,
                        venueId,
                        "Test manual journal",
                        [
                            new JournalLineRequest(expenseAccountId, 5m, 0m, "Test debit"),
                            new JournalLineRequest(inventoryAccountId, 0m, 5m, "Test credit")
                        ]),
                    CancellationToken.None);
                Assert.True(draft.Success, draft.Error);
                var postedDraft = await financeService.PostJournalAsync(draft.Id!.Value, CancellationToken.None);
                Assert.True(postedDraft.Success, postedDraft.Error);
                var reversal = await financeService.ReverseJournalAsync(
                    draft.Id.Value,
                    Guid.NewGuid(),
                    today,
                    "Test reversal",
                    CancellationToken.None);
                Assert.True(reversal.Success, reversal.Error);
                var trialBalance = await financeService.GetTrialBalanceAsync(
                    today,
                    today,
                    null,
                    CancellationToken.None);
                Assert.Equal(trialBalance.Sum(line => line.Debit), trialBalance.Sum(line => line.Credit));

                var nextPeriod = await financeService.CreatePeriodAsync(
                    new CreateAccountingPeriodRequest(
                        new DateOnly(2101, 1, 1),
                        new DateOnly(2101, 12, 31),
                        null),
                    CancellationToken.None);
                Assert.True(nextPeriod.Success, nextPeriod.Error);
                Assert.True((await financeService.ClosePeriodAsync(
                    nextPeriod.Id!.Value, actorId, CancellationToken.None)).Success);
                Assert.True((await financeService.LockPeriodAsync(
                    nextPeriod.Id.Value, CancellationToken.None)).Success);
                Assert.True((await financeService.ReopenPeriodAsync(
                    nextPeriod.Id.Value, actorId, "Test period reopen", CancellationToken.None)).Success);
            }
        }
        finally
        {
            await using var cleanupConnection = new NpgsqlConnection(connectionString);
            await cleanupConnection.OpenAsync();
            await using var cleanupTransaction = await cleanupConnection.BeginTransactionAsync();
            var cleanupCommands = new[]
            {
                "LOCK TABLE ar_receipts, ap_payments, bank_transactions, bank_reconciliations, ar_invoices, ap_invoices, journal_entries, journal_lines IN ACCESS EXCLUSIVE MODE",
                "ALTER TABLE ar_receipts DISABLE TRIGGER USER",
                "ALTER TABLE ap_payments DISABLE TRIGGER USER",
                "ALTER TABLE bank_transactions DISABLE TRIGGER USER",
                "ALTER TABLE bank_reconciliations DISABLE TRIGGER USER",
                "ALTER TABLE ar_invoices DISABLE TRIGGER USER",
                "ALTER TABLE ap_invoices DISABLE TRIGGER USER",
                "ALTER TABLE journal_entries DISABLE TRIGGER USER",
                "ALTER TABLE journal_lines DISABLE TRIGGER USER",
                "DELETE FROM ar_receipts WHERE tenant_id = @tenantId",
                "DELETE FROM ap_payments WHERE tenant_id = @tenantId",
                "DELETE FROM bank_transactions WHERE tenant_id = @tenantId",
                "DELETE FROM bank_reconciliations WHERE tenant_id = @tenantId",
                "DELETE FROM ar_invoices WHERE tenant_id = @tenantId",
                "DELETE FROM ap_invoices WHERE tenant_id = @tenantId",
                "DELETE FROM journal_entries WHERE tenant_id = @tenantId",
                "DELETE FROM tenants WHERE id = @tenantId",
                "ALTER TABLE ar_receipts ENABLE TRIGGER USER",
                "ALTER TABLE ap_payments ENABLE TRIGGER USER",
                "ALTER TABLE bank_transactions ENABLE TRIGGER USER",
                "ALTER TABLE bank_reconciliations ENABLE TRIGGER USER",
                "ALTER TABLE ar_invoices ENABLE TRIGGER USER",
                "ALTER TABLE ap_invoices ENABLE TRIGGER USER",
                "ALTER TABLE journal_entries ENABLE TRIGGER USER",
                "ALTER TABLE journal_lines ENABLE TRIGGER USER"
            };
            foreach (var sql in cleanupCommands)
            {
                await using var cleanupCommand = new NpgsqlCommand(sql, cleanupConnection, cleanupTransaction);
                if (sql.StartsWith("DELETE", StringComparison.Ordinal))
                    cleanupCommand.Parameters.AddWithValue("tenantId", tenantId);
                await cleanupCommand.ExecuteNonQueryAsync();
            }
            await cleanupTransaction.CommitAsync();
        }
    }
}
