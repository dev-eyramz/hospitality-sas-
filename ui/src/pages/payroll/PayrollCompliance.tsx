import { useEffect, useState } from 'react';
import { financeApi, payrollApi, staffApi } from '../../lib/services';
import { useApi } from '../../hooks/useApi';

const today = new Date().toISOString().slice(0, 10);

export function PayrollCompliance() {
  const { data: jurisdictions, refresh: refreshJurisdictions } = useApi(() => payrollApi.listJurisdictions());
  const { data: profiles, refresh: refreshProfiles } = useApi(() => payrollApi.listStaffProfiles());
  const { data: deductionTypes, refresh: refreshDeductionTypes } = useApi(() => payrollApi.listDeductionTypes());
  const { data: staff } = useApi(() => staffApi.list());
  const { data: filings, refresh: refreshFilings } = useApi(() => payrollApi.listFilingBatches());
  const { data: financeAccounts } = useApi(() => financeApi.accounts());
  const { data: accountMapping, refresh: refreshAccountMapping } = useApi(() => payrollApi.getAccountMapping());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [jurisdictionForm, setJurisdictionForm] = useState({
    countryCode: '', currencyCode: '', taxYear: new Date().getFullYear(),
    regionCode: '', effectiveFrom: today, effectiveTo: '',
    rulesVersion: '', sourceUrl: '', taxRulesJson: '',
  });
  const [profileForm, setProfileForm] = useState({
    staffMemberId: '', payrollJurisdictionId: '', taxResidency: 'Resident' as 'Resident' | 'NonResident',
    taxCategory: 'Employee' as 'Employee' | 'Casual', isJuniorStaff: false, effectiveFrom: today,
  });
  const [profileEndDate, setProfileEndDate] = useState(today);
  const [deductionForm, setDeductionForm] = useState({
    code: '', name: '',
    calculationType: '' as '' | 'Fixed' | 'Percentage',
    calculationBasis: '' as '' | 'BasicPay' | 'GrossPay',
    jurisdictionId: '', isEmployeeDeduction: false, isEmployerContribution: false, isPreTax: false,
  });
  const [assignmentForm, setAssignmentForm] = useState({
    staffMemberId: '', deductionTypeId: '', value: '' as number | '', effectiveFrom: today,
  });
  const [deductionLookupStaffId, setDeductionLookupStaffId] = useState('');
  const [staffDeductions, setStaffDeductions] = useState<Array<{ id: string; deductionTypeId?: string; deductionTypeCode?: string; deductionTypeName?: string; fixedAmount?: number | null; percentage?: number | null; effectiveFrom?: string; effectiveTo?: string | null; isActive?: boolean }>>([]);
  const [loadingStaffDeductions, setLoadingStaffDeductions] = useState(false);
  const [filingForm, setFilingForm] = useState({
    jurisdictionId: '', periodStart: '', periodEnd: '',
  });
  const [submissionReference, setSubmissionReference] = useState('');
  const [filingDetail, setFilingDetail] = useState<any | null>(null);
  const [filingDetailLoading, setFilingDetailLoading] = useState(false);
  const [accountMappingForm, setAccountMappingForm] = useState({
    wageExpenseAccountId: '', employerContributionExpenseAccountId: '',
    employeeTaxPayableAccountId: '', employeeDeductionPayableAccountId: '',
    netPayableAccountId: '', paymentAssetAccountId: '',
  });

  useEffect(() => {
    if (accountMapping) setAccountMappingForm(accountMapping);
  }, [accountMapping]);

  const runAction = async (action: () => Promise<void>, success: string) => {
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      await action();
      setMessage(success);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Payroll configuration update failed');
    } finally {
      setBusy(false);
    }
  };

  const refreshConfiguration = () => {
    refreshJurisdictions();
    refreshProfiles();
    refreshDeductionTypes();
    refreshFilings();
  };

  const createJurisdiction = () => runAction(async () => {
    await payrollApi.createJurisdiction({
      ...jurisdictionForm,
      regionCode: jurisdictionForm.regionCode.trim() || null,
      effectiveTo: jurisdictionForm.effectiveTo || null,
      sourceUrl: jurisdictionForm.sourceUrl.trim() || null,
      taxRulesJson: jurisdictionForm.taxRulesJson.trim() || null,
    });
    refreshJurisdictions();
  }, 'Tax jurisdiction saved as a draft. Review and approve it before payroll runs.');

  const approveJurisdiction = (id: string) => runAction(async () => {
    await payrollApi.approveJurisdiction(id);
    refreshConfiguration();
  }, 'Tax jurisdiction approved.');

  const createProfile = () => runAction(async () => {
    await payrollApi.createStaffProfile(profileForm.staffMemberId, {
      payrollJurisdictionId: profileForm.payrollJurisdictionId,
      taxResidency: profileForm.taxResidency,
      taxCategory: profileForm.taxCategory,
      isJuniorStaff: profileForm.isJuniorStaff,
      effectiveFrom: profileForm.effectiveFrom,
      effectiveTo: null,
    });
    refreshProfiles();
  }, 'Staff tax profile saved.');

  const closeProfile = (id: string) => runAction(async () => {
    await payrollApi.closeStaffProfile(id, profileEndDate);
    refreshProfiles();
  }, 'Staff tax profile end date saved.');

  const createDeductionType = () => runAction(async () => {
    const calculationType = deductionForm.calculationType;
    const calculationBasis = deductionForm.calculationBasis;
    if (!calculationType || !calculationBasis)
      throw new Error('Select a calculation type and basis.');
    if (!deductionForm.isEmployeeDeduction && !deductionForm.isEmployerContribution)
      throw new Error('Choose whether this is an employee deduction or an employer contribution.');
    if (deductionForm.isPreTax && !deductionForm.isEmployeeDeduction)
      throw new Error('Only employee deductions can be pre-tax.');
    await payrollApi.createDeductionType({
      ...deductionForm,
      calculationType,
      calculationBasis,
      jurisdictionId: deductionForm.jurisdictionId || null,
    });
    refreshDeductionTypes();
  }, 'Deduction type saved.');

  const assignDeduction = () => runAction(async () => {
    const type = deductionTypes?.find(item => item.id === assignmentForm.deductionTypeId);
    if (!type) throw new Error('Select a deduction type.');
    if (assignmentForm.value === '') throw new Error('Enter a deduction value.');
    await payrollApi.createStaffDeduction(assignmentForm.staffMemberId, {
      deductionTypeId: type.id,
      fixedAmount: type.calculationType === 'Fixed' ? assignmentForm.value : null,
      percentage: type.calculationType === 'Percentage' ? assignmentForm.value : null,
      effectiveFrom: assignmentForm.effectiveFrom,
      effectiveTo: null,
    });
    if (deductionLookupStaffId === assignmentForm.staffMemberId) void loadStaffDeductions(assignmentForm.staffMemberId);
  }, 'Deduction assigned to staff member.');

  const loadStaffDeductions = async (staffMemberId: string) => {
    if (!staffMemberId) { setStaffDeductions([]); return; }
    setLoadingStaffDeductions(true);
    try {
      const rows = await payrollApi.listStaffDeductions(staffMemberId);
      setStaffDeductions(Array.isArray(rows) ? rows as any[] : []);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Failed to load staff deductions');
      setStaffDeductions([]);
    } finally {
      setLoadingStaffDeductions(false);
    }
  };

  const deactivateStaffDeductionAssignment = (id: string) => runAction(async () => {
    await payrollApi.deactivateStaffDeduction(id);
    if (deductionLookupStaffId) await loadStaffDeductions(deductionLookupStaffId);
  }, 'Deduction assignment deactivated.');

  const createFiling = () => runAction(async () => {
    await payrollApi.createFilingBatch({ ...filingForm, filingType: 'PAYE' });
    refreshFilings();
  }, 'PAYE filing batch prepared. Submit it through the authority portal, then record its reference here.');

  const submitFiling = (id: string) => runAction(async () => {
    if (!submissionReference.trim()) throw new Error('Enter the external submission reference first.');
    await payrollApi.submitFilingBatch(id, submissionReference.trim());
    setSubmissionReference('');
    refreshFilings();
  }, 'External filing reference recorded.');

  const loadFilingDetail = async (id: string) => {
    setFilingDetailLoading(true);
    setError(null);
    try {
      const detail = await payrollApi.getFiling(id);
      setFilingDetail(detail);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Failed to load filing detail');
      setFilingDetail(null);
    } finally {
      setFilingDetailLoading(false);
    }
  };

  const saveAccountMapping = () => runAction(async () => {
    if (Object.values(accountMappingForm).some(id => !id))
      throw new Error('Select all six payroll account mappings.');
    await payrollApi.updateAccountMapping(accountMappingForm);
    refreshAccountMapping();
  }, 'Payroll Finance accounts saved.');

  const activeJurisdictions = (jurisdictions ?? []).filter(item => item.isActive);
  const approvedJurisdictions = activeJurisdictions.filter(item => item.status === 'Approved');
  const tenantAccounts = (financeAccounts ?? []).filter(account => account.isActive && account.venueId == null);
  const expenseAccounts = tenantAccounts.filter(account => account.accountType === 'Expense' && account.normalBalance === 'Debit');
  const liabilityAccounts = tenantAccounts.filter(account => account.accountType === 'Liability' && account.normalBalance === 'Credit');
  const assetAccounts = tenantAccounts.filter(account => account.accountType === 'Asset' && account.normalBalance === 'Debit');

  return (
    <section className="card p-6 space-y-5">
      <div>
        <h3 className="text-lg font-semibold">Payroll tax, deductions &amp; filings</h3>
        <p className="text-sm text-gray-500">
          Configure approved jurisdiction rules and effective-dated staff profiles before calculating net pay.
          Tax presets are not a substitute for checking current local filing requirements.
        </p>
      </div>
      {error && <div role="alert" className="rounded-lg bg-red-50 p-3 text-sm text-red-700">{error}</div>}
      {message && <div role="status" className="rounded-lg bg-green-50 p-3 text-sm text-green-700">{message}</div>}

      <details>
        <summary className="cursor-pointer font-medium">Payroll Finance accounts</summary>
        <p className="mt-2 text-sm text-gray-500">
          Finalizing accrues payroll costs and liabilities. Marking a run paid clears net wages payable
          against the selected asset account. Use active tenant-wide accounts and verify the mappings.
        </p>
        <div className="mt-4 grid gap-3 md:grid-cols-2">
          {([
            ['wageExpenseAccountId', 'Wage expense', expenseAccounts],
            ['employerContributionExpenseAccountId', 'Employer contribution expense', expenseAccounts],
            ['employeeTaxPayableAccountId', 'Employee tax payable', liabilityAccounts],
            ['employeeDeductionPayableAccountId', 'Employee deduction payable', liabilityAccounts],
            ['netPayableAccountId', 'Net wages payable', liabilityAccounts],
            ['paymentAssetAccountId', 'Payment cash/bank asset', assetAccounts],
          ] as const).map(([field, label, accounts]) => (
            <label key={field} className="text-sm">{label}
              <select className="input-field mt-1" required value={accountMappingForm[field]}
                onChange={event => setAccountMappingForm({ ...accountMappingForm, [field]: event.target.value })}>
                <option value="">Select account</option>
                {accounts.map(account => (
                  <option key={account.id} value={account.id}>{account.code} · {account.name}</option>
                ))}
              </select>
            </label>
          ))}
        </div>
        <button disabled={busy || !tenantAccounts.length} onClick={() => void saveAccountMapping()} className="btn-primary mt-3">
          Save payroll account mappings
        </button>
      </details>

      <details>
        <summary className="cursor-pointer font-medium">Tax jurisdictions</summary>
        <div className="mt-4 grid gap-4 lg:grid-cols-2">
          <form className="space-y-3" onSubmit={event => { event.preventDefault(); void createJurisdiction(); }}>
            <p className="text-sm text-gray-600">Create a jurisdiction ruleset from verified local requirements. Every jurisdiction requires its own approved rules JSON and source.</p>
            <div className="grid grid-cols-2 gap-3">
              <label className="text-sm">Country code (ISO alpha-3)
                <input className="input-field mt-1" value={jurisdictionForm.countryCode}
                  onChange={event => setJurisdictionForm({ ...jurisdictionForm, countryCode: event.target.value })} />
              </label>
              <label className="text-sm">Currency
                <input className="input-field mt-1" value={jurisdictionForm.currencyCode}
                  onChange={event => setJurisdictionForm({ ...jurisdictionForm, currencyCode: event.target.value })} />
              </label>
              <label className="text-sm">Tax year
                <input className="input-field mt-1" type="number" value={jurisdictionForm.taxYear}
                  onChange={event => setJurisdictionForm({ ...jurisdictionForm, taxYear: Number(event.target.value) })} />
              </label>
              <label className="text-sm">Effective from
                <input className="input-field mt-1" type="date" value={jurisdictionForm.effectiveFrom}
                  onChange={event => setJurisdictionForm({ ...jurisdictionForm, effectiveFrom: event.target.value })} />
              </label>
              <label className="text-sm">Region code (if applicable)
                <input className="input-field mt-1" value={jurisdictionForm.regionCode}
                  onChange={event => setJurisdictionForm({ ...jurisdictionForm, regionCode: event.target.value })} />
              </label>
              <label className="text-sm">Effective to (optional)
                <input className="input-field mt-1" type="date" value={jurisdictionForm.effectiveTo}
                  onChange={event => setJurisdictionForm({ ...jurisdictionForm, effectiveTo: event.target.value })} />
              </label>
            </div>
            <label className="block text-sm">Rules version
              <input className="input-field mt-1" value={jurisdictionForm.rulesVersion}
                onChange={event => setJurisdictionForm({ ...jurisdictionForm, rulesVersion: event.target.value })} />
            </label>
            <label className="block text-sm">Official rules source URL
              <input className="input-field mt-1" type="url" value={jurisdictionForm.sourceUrl}
                onChange={event => setJurisdictionForm({ ...jurisdictionForm, sourceUrl: event.target.value })} />
            </label>
            <label className="block text-sm">Tax rules JSON
              <textarea className="input-field mt-1 min-h-40 font-mono text-xs" value={jurisdictionForm.taxRulesJson}
                onChange={event => setJurisdictionForm({ ...jurisdictionForm, taxRulesJson: event.target.value })}
                placeholder="Paste verified PayrollTaxRules JSON with effective dates matching this jurisdiction." />
            </label>
            <button disabled={busy} className="btn-primary">{busy ? 'Saving...' : 'Create draft rules'}</button>
          </form>

          <div className="space-y-2">
            {(jurisdictions ?? []).map(item => (
              <div key={item.id} className="flex items-center justify-between rounded-lg border p-3 text-sm">
                <div>
                  <p className="font-medium">{item.countryCode} · {item.taxYear} · {item.currencyCode}</p>
                  <p className="text-gray-500">{item.effectiveFrom} · {item.rulesVersion} · {item.status}</p>
                  {item.sourceUrl && <a className="text-brand-600 underline" href={item.sourceUrl} target="_blank" rel="noreferrer">Source</a>}
                </div>
                {item.status === 'Draft' && (
                  <button disabled={busy} onClick={() => void approveJurisdiction(item.id)} className="btn-secondary text-sm">Approve</button>
                )}
              </div>
            ))}
            {!(jurisdictions ?? []).length && <p className="text-sm text-gray-500">No tax jurisdictions configured.</p>}
          </div>
        </div>
      </details>

      <details>
        <summary className="cursor-pointer font-medium">Staff tax profiles</summary>
        <form className="mt-4 grid gap-3 md:grid-cols-3" onSubmit={event => { event.preventDefault(); void createProfile(); }}>
          <label className="text-sm">Staff member
            <select className="input-field mt-1" required value={profileForm.staffMemberId}
              onChange={event => setProfileForm({ ...profileForm, staffMemberId: event.target.value })}>
              <option value="">Select staff</option>
              {(staff ?? []).map(member => <option key={member.id} value={member.id}>{member.firstName} {member.lastName}</option>)}
            </select>
          </label>
          <label className="text-sm">Tax jurisdiction
            <select className="input-field mt-1" required value={profileForm.payrollJurisdictionId}
              onChange={event => setProfileForm({ ...profileForm, payrollJurisdictionId: event.target.value })}>
              <option value="">Select approved jurisdiction</option>
              {approvedJurisdictions.map(item => <option key={item.id} value={item.id}>{item.countryCode} {item.taxYear}</option>)}
            </select>
          </label>
          <label className="text-sm">Residency
            <select className="input-field mt-1" value={profileForm.taxResidency}
              onChange={event => setProfileForm({ ...profileForm, taxResidency: event.target.value as 'Resident' | 'NonResident' })}>
              <option value="Resident">Resident</option><option value="NonResident">Non-resident</option>
            </select>
          </label>
          <label className="text-sm">Worker category
            <select className="input-field mt-1" value={profileForm.taxCategory}
              onChange={event => setProfileForm({ ...profileForm, taxCategory: event.target.value as 'Employee' | 'Casual' })}>
              <option value="Employee">Employee</option><option value="Casual">Casual worker</option>
            </select>
          </label>
          <label className="text-sm">Effective from
            <input className="input-field mt-1" type="date" required value={profileForm.effectiveFrom}
              onChange={event => setProfileForm({ ...profileForm, effectiveFrom: event.target.value })} />
          </label>
          <label className="flex items-center gap-2 pt-6 text-sm">
            <input type="checkbox" checked={profileForm.isJuniorStaff}
              onChange={event => setProfileForm({ ...profileForm, isJuniorStaff: event.target.checked })} />
            Junior staff (for jurisdiction-specific overtime rules)
          </label>
          <div className="md:col-span-3"><button disabled={busy || !approvedJurisdictions.length} className="btn-primary">Save staff tax profile</button></div>
        </form>
        <ul className="mt-4 divide-y text-sm">
          {(profiles ?? []).map(profile => (
            <li key={profile.id} className="flex items-center justify-between gap-3 py-2">
              <span>{profile.staffName} · {profile.taxResidency} · {profile.taxCategory} · {profile.effectiveFrom} to {profile.effectiveTo ?? 'open'}</span>
              {profile.effectiveTo == null && (
                <button disabled={busy} onClick={() => void closeProfile(profile.id)} className="btn-secondary text-xs">Close on {profileEndDate}</button>
              )}
            </li>
          ))}
        </ul>
        {(profiles ?? []).some(profile => profile.effectiveTo == null) && (
          <label className="mt-3 block max-w-xs text-sm">Profile end date
            <input className="input-field mt-1" type="date" value={profileEndDate}
              onChange={event => setProfileEndDate(event.target.value)} />
          </label>
        )}
      </details>

      <details>
        <summary className="cursor-pointer font-medium">Deductions &amp; contributions</summary>
        <div className="mt-4 grid gap-5 lg:grid-cols-2">
          <form className="space-y-3" onSubmit={event => { event.preventDefault(); void createDeductionType(); }}>
            <h4 className="text-sm font-semibold">Create deduction type</h4>
            <div className="grid grid-cols-2 gap-3">
              <label className="text-sm">Code
                <input className="input-field mt-1" required value={deductionForm.code}
                  onChange={event => setDeductionForm({ ...deductionForm, code: event.target.value })} />
              </label>
              <label className="text-sm">Name
                <input className="input-field mt-1" required value={deductionForm.name}
                  onChange={event => setDeductionForm({ ...deductionForm, name: event.target.value })} />
              </label>
              <label className="text-sm">Calculation
                <select className="input-field mt-1" required value={deductionForm.calculationType}
                  onChange={event => setDeductionForm({ ...deductionForm, calculationType: event.target.value as '' | 'Fixed' | 'Percentage' })}>
                  <option value="">Select calculation</option>
                  <option value="Percentage">Percentage</option><option value="Fixed">Fixed amount</option>
                </select>
              </label>
              <label className="text-sm">Basis
                <select className="input-field mt-1" required value={deductionForm.calculationBasis}
                  onChange={event => setDeductionForm({ ...deductionForm, calculationBasis: event.target.value as '' | 'BasicPay' | 'GrossPay' })}>
                  <option value="">Select basis</option>
                  <option value="BasicPay">Basic pay</option><option value="GrossPay">Gross pay</option>
                </select>
              </label>
              <label className="text-sm col-span-2">Jurisdiction
                <select className="input-field mt-1" value={deductionForm.jurisdictionId}
                  onChange={event => setDeductionForm({ ...deductionForm, jurisdictionId: event.target.value })}>
                  <option value="">All jurisdictions</option>
                  {activeJurisdictions.map(item => <option key={item.id} value={item.id}>{item.countryCode} {item.taxYear}</option>)}
                </select>
              </label>
            </div>
            <div className="flex flex-wrap gap-4 text-sm">
              <label className="flex gap-2"><input type="checkbox" checked={deductionForm.isEmployeeDeduction} onChange={event => setDeductionForm({ ...deductionForm, isEmployeeDeduction: event.target.checked })} />Employee deduction</label>
              <label className="flex gap-2"><input type="checkbox" checked={deductionForm.isEmployerContribution} onChange={event => setDeductionForm({ ...deductionForm, isEmployerContribution: event.target.checked })} />Employer contribution</label>
              <label className="flex gap-2"><input type="checkbox" checked={deductionForm.isPreTax} onChange={event => setDeductionForm({ ...deductionForm, isPreTax: event.target.checked })} />Pre-tax</label>
            </div>
            <button disabled={busy} className="btn-primary">Create deduction type</button>
          </form>

          <form className="space-y-3" onSubmit={event => { event.preventDefault(); void assignDeduction(); }}>
            <h4 className="text-sm font-semibold">Assign to staff</h4>
            <label className="block text-sm">Staff member
              <select className="input-field mt-1" required value={assignmentForm.staffMemberId}
                onChange={event => setAssignmentForm({ ...assignmentForm, staffMemberId: event.target.value })}>
                <option value="">Select staff</option>
                {(staff ?? []).map(member => <option key={member.id} value={member.id}>{member.firstName} {member.lastName}</option>)}
              </select>
            </label>
            <label className="block text-sm">Deduction
              <select className="input-field mt-1" required value={assignmentForm.deductionTypeId}
                onChange={event => setAssignmentForm({ ...assignmentForm, deductionTypeId: event.target.value })}>
                <option value="">Select deduction</option>
                {(deductionTypes ?? []).filter(type => type.isActive).map(type => <option key={type.id} value={type.id}>{type.code} · {type.name}</option>)}
              </select>
            </label>
            <label className="block text-sm">Percentage or amount
              <input className="input-field mt-1" type="number" min="0" step="0.01" required value={assignmentForm.value}
                onChange={event => setAssignmentForm({ ...assignmentForm, value: event.target.value === '' ? '' : Number(event.target.value) })} />
            </label>
            <label className="block text-sm">Effective from
              <input className="input-field mt-1" type="date" required value={assignmentForm.effectiveFrom}
                onChange={event => setAssignmentForm({ ...assignmentForm, effectiveFrom: event.target.value })} />
            </label>
            <button disabled={busy || !(deductionTypes ?? []).length} className="btn-primary">Assign deduction</button>
          </form>
        </div>
        <ul className="mt-4 divide-y text-sm">
          {(deductionTypes ?? []).map(type => (
            <li key={type.id} className="py-2">{type.code} · {type.name} · {type.calculationType} of {type.calculationBasis} {type.isPreTax ? '· pre-tax' : ''}</li>
          ))}
        </ul>
        <div className="mt-5 rounded-lg border border-gray-100 p-3 space-y-3">
          <h4 className="text-sm font-semibold">Staff deduction assignments</h4>
          <p className="text-xs text-gray-500">Load and manage effective-dated deduction/contribution assignments for a staff member.</p>
          <div className="flex flex-wrap gap-2 items-end">
            <label className="text-sm flex-1 min-w-56">Staff member
              <select className="input-field mt-1" value={deductionLookupStaffId}
                onChange={event => { setDeductionLookupStaffId(event.target.value); void loadStaffDeductions(event.target.value); }}>
                <option value="">Select staff</option>
                {(staff ?? []).map(member => <option key={member.id} value={member.id}>{member.firstName} {member.lastName}</option>)}
              </select>
            </label>
            <button type="button" className="btn-secondary" disabled={!deductionLookupStaffId || loadingStaffDeductions}
              onClick={() => void loadStaffDeductions(deductionLookupStaffId)}>
              {loadingStaffDeductions ? 'Loading...' : 'Refresh'}
            </button>
          </div>
          {deductionLookupStaffId && (
            loadingStaffDeductions ? <p className="text-sm text-gray-500">Loading assignments...</p> : (
              <ul className="divide-y text-sm">
                {staffDeductions.length === 0 && <li className="py-2 text-gray-500">No deduction assignments found for this staff member.</li>}
                {staffDeductions.map(item => {
                  const active = item.isActive !== false && (item.effectiveTo == null || item.effectiveTo === '');
                  return (
                    <li key={item.id} className="flex items-center justify-between gap-3 py-2">
                      <span>
                        {(item.deductionTypeCode || item.deductionTypeName || item.deductionTypeId || 'Deduction')}
                        {item.percentage != null ? ` · ${item.percentage}%` : ''}
                        {item.fixedAmount != null ? ` · ${item.fixedAmount}` : ''}
                        {item.effectiveFrom ? ` · from ${item.effectiveFrom}` : ''}
                        {item.effectiveTo ? ` · to ${item.effectiveTo}` : ''}
                        {!active ? ' · inactive' : ''}
                      </span>
                      {active && (
                        <button type="button" className="btn-secondary text-xs" disabled={busy}
                          onClick={() => void deactivateStaffDeductionAssignment(item.id)}>
                          Deactivate
                        </button>
                      )}
                    </li>
                  );
                })}
              </ul>
            )
          )}
        </div>
      </details>

      <details>
        <summary className="cursor-pointer font-medium">PAYE filing batches</summary>
        <p className="mt-2 text-xs text-gray-500">This prepares a report only. Submit through the revenue authority portal, then record its external reference.</p>
        <form className="mt-3 grid gap-3 md:grid-cols-4" onSubmit={event => { event.preventDefault(); void createFiling(); }}>
          <select className="input-field" required value={filingForm.jurisdictionId}
            onChange={event => setFilingForm({ ...filingForm, jurisdictionId: event.target.value })}>
            <option value="">Jurisdiction</option>
            {approvedJurisdictions.map(item => <option key={item.id} value={item.id}>{item.countryCode} {item.taxYear}</option>)}
          </select>
          <input className="input-field" type="date" required value={filingForm.periodStart}
            onChange={event => setFilingForm({ ...filingForm, periodStart: event.target.value })} />
          <input className="input-field" type="date" required value={filingForm.periodEnd}
            onChange={event => setFilingForm({ ...filingForm, periodEnd: event.target.value })} />
          <button disabled={busy} className="btn-primary">Prepare PAYE report</button>
        </form>
        <div className="mt-3 flex gap-2">
          <input className="input-field" placeholder="External submission reference" value={submissionReference}
            onChange={event => setSubmissionReference(event.target.value)} />
        </div>
        <ul className="mt-2 divide-y text-sm">
          {(filings ?? []).map(batch => (
            <li key={batch.id} className="flex items-center justify-between gap-3 py-2">
              <span>{batch.filingType} · {batch.periodStart}–{batch.periodEnd} · {batch.status} {batch.submissionReference && `· ${batch.submissionReference}`}</span>
              <div className="flex items-center gap-2">
                <button type="button" className="btn-secondary text-xs" disabled={filingDetailLoading} onClick={() => void loadFilingDetail(batch.id)}>View</button>
                {batch.status === 'Ready' && <button disabled={busy} onClick={() => void submitFiling(batch.id)} className="btn-secondary text-xs">Record submission</button>}
              </div>
            </li>
          ))}
        </ul>
        {filingDetailLoading && <p className="mt-2 text-sm text-gray-500">Loading filing detail...</p>}
        {filingDetail && !filingDetailLoading && (
          <div className="mt-3 rounded-lg border border-gray-100 p-3 text-sm space-y-2">
            <div className="flex items-center justify-between gap-3">
              <h4 className="font-semibold">Filing detail</h4>
              <button type="button" className="btn-secondary text-xs" onClick={() => setFilingDetail(null)}>Close</button>
            </div>
            <p><span className="text-gray-500">Type:</span> {String(filingDetail.filingType ?? filingDetail.FilingType ?? '')}</p>
            <p><span className="text-gray-500">Period:</span> {String(filingDetail.periodStart ?? filingDetail.PeriodStart ?? '')} – {String(filingDetail.periodEnd ?? filingDetail.PeriodEnd ?? '')}</p>
            <p><span className="text-gray-500">Status:</span> {String(filingDetail.status ?? filingDetail.Status ?? '')}</p>
            {(filingDetail.submissionReference ?? filingDetail.SubmissionReference) && <p><span className="text-gray-500">Reference:</span> {String(filingDetail.submissionReference ?? filingDetail.SubmissionReference)}</p>}
            <pre className="max-h-56 overflow-auto rounded-sm bg-gray-50 p-2 text-xs whitespace-pre-wrap">{JSON.stringify(filingDetail, null, 2)}</pre>
          </div>
        )}
      </details>
    </section>
  );
}
