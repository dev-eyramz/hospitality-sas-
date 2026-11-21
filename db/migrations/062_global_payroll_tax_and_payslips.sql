CREATE TABLE IF NOT EXISTS payroll_jurisdictions (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
  country_code TEXT NOT NULL,
  region_code TEXT,
  currency_code TEXT NOT NULL,
  tax_year INTEGER NOT NULL,
  tax_rules_json JSONB NOT NULL DEFAULT '{}',
  is_active BOOLEAN NOT NULL DEFAULT TRUE,
  UNIQUE (tenant_id, country_code, region_code, tax_year)
);

CREATE TABLE IF NOT EXISTS payroll_deduction_types (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
  code TEXT NOT NULL,
  name TEXT NOT NULL,
  calculation_type TEXT NOT NULL CHECK (calculation_type IN ('Fixed','Percentage')),
  jurisdiction_id UUID REFERENCES payroll_jurisdictions(id),
  is_employee_deduction BOOLEAN NOT NULL DEFAULT TRUE,
  is_employer_contribution BOOLEAN NOT NULL DEFAULT FALSE,
  is_pre_tax BOOLEAN NOT NULL DEFAULT FALSE,
  is_active BOOLEAN NOT NULL DEFAULT TRUE,
  UNIQUE (tenant_id, code)
);

CREATE TABLE IF NOT EXISTS staff_deduction_assignments (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
  staff_member_id UUID NOT NULL REFERENCES staff_members(id) ON DELETE CASCADE,
  deduction_type_id UUID NOT NULL REFERENCES payroll_deduction_types(id),
  fixed_amount NUMERIC(18,4),
  percentage NUMERIC(9,6),
  effective_from DATE NOT NULL,
  effective_to DATE,
  is_active BOOLEAN NOT NULL DEFAULT TRUE
);

ALTER TABLE payroll_line_items
  ADD COLUMN IF NOT EXISTS taxable_gross NUMERIC(18,4),
  ADD COLUMN IF NOT EXISTS employee_taxes NUMERIC(18,4) NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS employee_deductions NUMERIC(18,4) NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS employer_contributions NUMERIC(18,4) NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS net_pay NUMERIC(18,4),
  ADD COLUMN IF NOT EXISTS currency_code TEXT;

CREATE TABLE IF NOT EXISTS payroll_payslips (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
  payroll_run_id UUID NOT NULL REFERENCES payroll_runs(id) ON DELETE CASCADE,
  payroll_line_item_id UUID NOT NULL REFERENCES payroll_line_items(id) ON DELETE CASCADE,
  staff_member_id UUID NOT NULL REFERENCES staff_members(id),
  gross_pay NUMERIC(18,4) NOT NULL,
  employee_taxes NUMERIC(18,4) NOT NULL DEFAULT 0,
  employee_deductions NUMERIC(18,4) NOT NULL DEFAULT 0,
  employer_contributions NUMERIC(18,4) NOT NULL DEFAULT 0,
  net_pay NUMERIC(18,4) NOT NULL,
  currency_code TEXT NOT NULL,
  issued_at TIMESTAMPTZ,
  payee_snapshot_json JSONB,
  UNIQUE (payroll_run_id, staff_member_id)
);

CREATE TABLE IF NOT EXISTS payroll_filing_batches (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
  jurisdiction_id UUID NOT NULL REFERENCES payroll_jurisdictions(id),
  filing_type TEXT NOT NULL,
  period_start DATE NOT NULL,
  period_end DATE NOT NULL,
  status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft','Ready','Submitted','Rejected','Accepted')),
  submission_reference TEXT,
  submitted_at TIMESTAMPTZ,
  payload_json JSONB NOT NULL DEFAULT '{}',
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

DO $$
DECLARE table_name TEXT;
BEGIN
  FOREACH table_name IN ARRAY ARRAY[
    'payroll_jurisdictions','payroll_deduction_types','staff_deduction_assignments',
    'payroll_payslips','payroll_filing_batches'
  ]
  LOOP
    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', table_name);
    EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', table_name);
    EXECUTE format('DROP POLICY IF EXISTS tenant_isolation_select ON %I', table_name);
    EXECUTE format('CREATE POLICY tenant_isolation_select ON %I FOR SELECT USING (tenant_id = current_tenant_id())', table_name);
    EXECUTE format('DROP POLICY IF EXISTS tenant_isolation_insert ON %I', table_name);
    EXECUTE format('CREATE POLICY tenant_isolation_insert ON %I FOR INSERT WITH CHECK (tenant_id = current_tenant_id())', table_name);
    EXECUTE format('DROP POLICY IF EXISTS tenant_isolation_update ON %I', table_name);
    EXECUTE format('CREATE POLICY tenant_isolation_update ON %I FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())', table_name);
    EXECUTE format('DROP POLICY IF EXISTS tenant_isolation_delete ON %I', table_name);
    EXECUTE format('CREATE POLICY tenant_isolation_delete ON %I FOR DELETE USING (tenant_id = current_tenant_id())', table_name);
  END LOOP;
END $$;
