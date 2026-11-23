DROP TRIGGER IF EXISTS trg_audit_payroll_account_mappings ON payroll_account_mappings;
DROP TRIGGER IF EXISTS payroll_runs_journal_tenant ON payroll_runs;
DROP TRIGGER IF EXISTS payroll_account_mappings_valid_accounts ON payroll_account_mappings;

DROP FUNCTION IF EXISTS assert_payroll_run_journal_tenant();
DROP FUNCTION IF EXISTS assert_payroll_account_mapping();

DROP TRIGGER IF EXISTS trg_audit_payroll_payslips ON payroll_payslips;
DROP FUNCTION IF EXISTS write_payroll_payslip_audit_log();
CREATE TRIGGER trg_audit_payroll_payslips
    AFTER INSERT OR UPDATE OR DELETE ON payroll_payslips
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();

DROP TABLE IF EXISTS payroll_account_mappings;

ALTER TABLE payroll_payslips
    DROP COLUMN IF EXISTS pdf_sha256,
    DROP COLUMN IF EXISTS pdf_content;

ALTER TABLE payroll_runs
    DROP COLUMN IF EXISTS payment_journal_entry_id,
    DROP COLUMN IF EXISTS journal_entry_id;
