# Finance Phase 2

Finance Phase 2 adds AR/AP invoice posting and settlement, transaction-level
foreign-currency detail, and bank statement reconciliation.

## AR/AP invoices and settlements

Create invoices and settle them through:

- `POST /api/v1/finance/ar/invoices`
- `POST /api/v1/finance/ar/invoices/{id}/receipts`
- `POST /api/v1/finance/ap/invoices`
- `POST /api/v1/finance/ap/invoices/{id}/payments`

Invoice creation requires an approved exchange rate effective on the invoice
date. Accrual invoices post AR/AP and revenue/expense/tax lines immediately.
Cash-basis invoices recognize revenue/expense and tax proportionally as
settlements are received or paid. Each invoice records its accounting basis so
later settings changes do not change its accounting treatment.

An AP invoice may be linked to one fully received purchase order. The supplier,
venue, base currency, and subtotal must match the order, and the linked invoice
debits the configured inventory asset account. Partial PO receipts are not
supported.

A settlement supplies both the amount applied in invoice currency and the
amount received or paid in bank-account currency. The approved rates for the
transaction date must convert both amounts to the same base-currency amount.
Realized exchange gains or losses are posted against the configured FX
accounts. Fees and discounts are not implicitly included; record them
separately. Invoice and settlement requests require idempotency keys.

## Bank reconciliation

Create a bank account mapped to an active debit-balance asset account, then
create a statement and import its signed transactions:

- `POST /api/v1/finance/bank-accounts`
- `POST /api/v1/finance/bank-reconciliations`
- `POST /api/v1/finance/bank-reconciliations/{id}/transactions`
- `GET /api/v1/finance/bank-transactions/{id}/match-options`
- `POST /api/v1/finance/bank-transactions/{id}/match`
- `POST /api/v1/finance/bank-reconciliations/{id}/complete`

Statements for each bank account must be consecutive and reconciled in
chronological order. The first opening balance must equal the configured bank
account opening balance; later openings must equal the prior completed
statement's closing balance. Completion requires every imported statement
transaction and every posted GL movement for the mapped account during the
statement period to be matched, with opening balance plus net movement equal
to closing balance. Matched transactions and completed reconciliations are
immutable. New settlements, journal postings, and reversals that would change a
bank account's ledger balance inside a completed statement period are rejected.

## Transaction currency and limitations

Posted journal lines retain their base-currency debit/credit amounts and may
also retain a signed transaction-currency amount and currency code. This
preserves the source-currency detail without changing base-currency balancing.

Settlement does not silently convert legacy invoices that lack the new
carrying-value and rate data; those invoices need an explicit migration or
re-entry path. Fees/discounts and automatic bank-feed integrations are outside
this workflow. This phase does not complete the broader PMS or payroll work.
