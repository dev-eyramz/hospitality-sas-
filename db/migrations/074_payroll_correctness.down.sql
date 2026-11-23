DROP TRIGGER IF EXISTS trg_audit_tenant_payroll_settings ON tenant_payroll_settings;
DROP TRIGGER IF EXISTS trg_audit_payroll_line_items ON payroll_line_items;
DROP FUNCTION IF EXISTS audit_tenant_payroll_settings_change();
ALTER TABLE payroll_runs DROP COLUMN IF EXISTS version;
ALTER TABLE payroll_runs DROP COLUMN IF EXISTS input_snapshot_hash;
ALTER TABLE tenant_payroll_settings DROP COLUMN IF EXISTS week_start_day;
