GRANT SELECT, INSERT, UPDATE, DELETE ON
  accounting_periods,
  chart_of_accounts,
  journal_entries,
  journal_lines,
  ar_invoices,
  ar_receipts,
  ap_invoices,
  ap_payments,
  bank_accounts,
  bank_transactions,
  room_types,
  rooms,
  hotel_guests,
  hotel_reservations,
  guest_folios,
  folio_charges,
  housekeeping_tasks,
  night_audits,
  payroll_jurisdictions,
  payroll_deduction_types,
  staff_deduction_assignments,
  payroll_payslips,
  payroll_filing_batches
TO app_user;

GRANT SELECT ON iso_currencies, country_currency_reference TO app_user;
