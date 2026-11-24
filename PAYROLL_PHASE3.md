# Payroll Phase 3

## Current workflow

Payroll runs require an approved, effective-dated jurisdiction and an effective-dated staff tax profile for every included employee. Draft calculations snapshot:

- Gross, basic, and overtime pay.
- Tax jurisdiction and tax-rule JSON.
- Employee tax residency and worker category.
- Jurisdiction-defined standard deductions, assigned employee deductions, and employer contributions.
- Taxable gross, employee tax, deductions, contributions, and net pay.

Each run uses one payroll currency; employees in other currencies are processed in separate runs for the same period. Finalizing a run verifies that its source inputs and approved period-end exchange rate have not changed, rejects open or unapproved time entries, converts the accrual to Finance base currency, posts a balanced journal, and issues immutable stored payslips with downloadable PDFs. Marking a run paid requires a payment date, uses the approved rate effective on that date, clears the accrued base-currency liability, and posts any realized FX difference to the configured gain/loss account. PAYE filing batches are reports built from finalized or paid payslips. They are not submitted to a tax authority; after filing externally, an owner can record the submission reference.

Jurisdiction rules must be reviewed and approved by a tenant owner. Approved tax rules cannot be edited; create a new rules version for changes. Effective-dated profiles and deductions cannot overlap for the same employee/type. The calculation engine supports annualized progressive rates, non-resident rates, casual-worker rates, configured pre-tax deductions, and jurisdiction-defined overtime rates.

Payroll endpoints use tenant job-role authorization: users assigned Payroll/HR can perform payroll workflows, while actions explicitly restricted to owners remain owner-only.

## Ghana 2026 preset

The GRA's [PAYE guidance](https://gra.gov.gh/domestic-tax/tax-types/paye/) lists these 2026 resident annual chargeable-income bands:

| Annual chargeable income band | Rate |
| --- | ---: |
| First GHS 7,056 | 0% |
| Next GHS 960 | 5% |
| Next GHS 1,200 | 10% |
| Next GHS 34,800 | 17.5% |
| Next GHS 192,000 | 25% |
| Next GHS 363,984 | 30% |
| Exceeding GHS 600,000 | 35% |

The preset also models the GRA-published 25% non-resident rate, 5% casual-worker tax, and applicable monthly special overtime rates (resident qualifying junior staff: 5% up to 50% of monthly basic salary and 10% on the excess; non-resident overtime: 20%). Special overtime calculations fail closed unless the run covers a complete calendar month. The 2026 rates took effect on 1 September 2026; the preset does not cover earlier periods.

The preset automatically calculates employee SSNIT at 5.5% of basic salary as a pre-tax deduction for Employee tax profiles, following the GRA PAYE guidance. Casual profiles do not receive this deduction. Owners must still confirm worker eligibility and current SSNIT limits before approving the rules. Employer contribution rates, ceilings, and filing requirements must likewise be verified and configured before use.

## Known scope limits

- The Ghana preset does not model bonus treatment, allowances and benefits in kind, other income, annual PAYE reconciliation, or external filing formats/submission. These amounts must not be omitted from a real statutory calculation.
- Payroll journals require active tenant-wide chart-of-account mappings for wage expense, employer contributions, employee tax, employee deductions, net wages payable, and payment cash/bank. Finalization and payment fail clearly until these mappings and an open accounting period are configured.
- Foreign-currency runs require approved tenant exchange rates effective on the period end and payment date. A non-zero realized FX difference also requires the tenant's realized FX gain/loss account mapping.
- A run cannot mix payroll currencies. Create one run per currency and period; each run snapshots its payroll currency, Finance base currency, and exchange rates so later rate changes cannot rewrite posted amounts.
- Ghana rules before 1 September 2026 and built-in presets for other jurisdictions/years are not supplied. Owners can configure a jurisdiction with `PayrollTaxRules` JSON and a source URL, then approve it; this is configuration support, not a verified country preset. A run without an active approved ruleset covering the full period is rejected.
- The requested rollout after Ghana is Kenya, Nigeria, Togo, Burkina Faso, Cameroon, China, France, England/UK, and the UAE. These jurisdictions are not yet shipped as verified presets. Local/regional rules, nationality/residency distinctions, cumulative tax calculations, and mandatory contribution ceilings need explicit modeling and official-source validation before a preset can be approved.
- Employee deductions and employer contributions can currently be configured and assigned as effective-dated fixed amounts or percentages. Statutory contribution schedules, caps, country eligibility, and cumulative year-to-date limits are not automatically evaluated by the payroll calculator.
- Payroll is not a substitute for jurisdiction-specific professional review. Owner approval records tenant configuration; it is not legal certification.
