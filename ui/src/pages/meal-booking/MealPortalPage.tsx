import { showError } from '../../components/shared';
import { useState, useEffect } from 'react';
import { useSearchParams } from 'react-router-dom';
import { UtensilsCrossed, Calendar, CheckCircle, AlertCircle, ShoppingCart } from 'lucide-react';

const API_BASE = '/api/v1';

interface PortalEntity {
  entityId: string;
  entityName: string;
  entityType: string;
  currency: string;
  allowedMealTypes: string;
  members: { id: string; firstName: string; lastName: string; externalId: string | null; hasEmail: boolean; hasPhone: boolean }[];
}

interface Schedule {
  id: string;
  name: string;
  mealType: string;
  menuItems: { menuItemId: string | null; name: string; price: number; description: string | null }[];
}

interface OrderResult {
  id: string;
  memberName: string;
  menuItemName: string;
  mealDate: string;
  status: string;
  totalPrice: number;
}

interface PortalOrderHistoryItem {
  id: string;
  memberName?: string;
  menuItemName: string;
  mealDate: string;
  mealType?: string;
  status: string;
  totalPrice: number;
  quantity?: number;
}

interface MemberPreferences {
  isVegetarian: boolean;
  isVegan: boolean;
  isHalal: boolean;
  saltLevel: string;
  pepperLevel: string;
  noOnions: boolean;
  noGarlic: boolean;
  noDairy: boolean;
  noGluten: boolean;
  noNuts: boolean;
  extraPortion: boolean;
  allergies: string | null;
  notes: string | null;
}

const defaultPreferences: MemberPreferences = {
  isVegetarian: false,
  isVegan: false,
  isHalal: false,
  saltLevel: 'Normal',
  pepperLevel: 'Normal',
  noOnions: false,
  noGarlic: false,
  noDairy: false,
  noGluten: false,
  noNuts: false,
  extraPortion: false,
  allergies: '',
  notes: '',
};

export default function MealPortalPage() {
  const [searchParams] = useSearchParams();
  const token = searchParams.get('token') || '';
  const tenantLookupKey = searchParams.get('tenant') || window.localStorage.getItem('tenant_subdomain');
  const tenantHeaders: Record<string, string> = tenantLookupKey ? { 'X-Tenant-ID': tenantLookupKey } : {};
  const [step, setStep] = useState<'validate' | 'select' | 'verify' | 'confirm' | 'done'>('validate');
  const [entity, setEntity] = useState<PortalEntity | null>(null);
  const [selectedMember, setSelectedMember] = useState('');
  const [otpChannel, setOtpChannel] = useState<'email' | 'sms'>('email');
  const [otpChallengeId, setOtpChallengeId] = useState('');
  const [otpDestination, setOtpDestination] = useState('');
  const [otpCode, setOtpCode] = useState('');
  const [authenticationToken, setAuthenticationToken] = useState('');
  const [codeSent, setCodeSent] = useState(false);
  const [requestingCode, setRequestingCode] = useState(false);
  const [verifyingCode, setVerifyingCode] = useState(false);
  const [date, setDate] = useState(new Date(Date.now() + 86400000).toISOString().split('T')[0]);
  const [schedules, setSchedules] = useState<Schedule[]>([]);
  const [selections, setSelections] = useState<{ scheduleId: string; menuItemName: string; price: number; preferences: Record<string, any> }[]>([]);
  const [myOrders, setMyOrders] = useState<OrderResult[]>([]);
  const [orderHistory, setOrderHistory] = useState<PortalOrderHistoryItem[]>([]);
  const [historyLoading, setHistoryLoading] = useState(false);
  const [historyLoadedFor, setHistoryLoadedFor] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [prefsForm, setPrefsForm] = useState<MemberPreferences>(defaultPreferences);
  const [prefsLoading, setPrefsLoading] = useState(false);
  const [prefsSaving, setPrefsSaving] = useState(false);
  const [prefsMsg, setPrefsMsg] = useState('');

  // Step 1: Validate token
  useEffect(() => {
    if (!token) { setError('No access token provided.'); setLoading(false); return; }
    validateToken();
  }, [token]);

  async function validateToken() {
    try {
      const res = await fetch(`${API_BASE}/meal-portal/validate?token=${encodeURIComponent(token)}`, { headers: tenantHeaders });
      if (!res.ok) { const err = await res.json().catch(() => ({})); throw new Error(err.message || 'Invalid link'); }
      const data = await res.json();
      setEntity(data);
      if (data.members?.length === 1) {
        setSelectedMember(data.members[0].id);
        setOtpChannel(data.members[0].hasEmail ? 'email' : 'sms');
      }
      setStep('select');
    } catch (err: any) { setError(err.message || 'Invalid or expired access link.'); }
    finally { setLoading(false); }
  }

  // Load schedules when date changes
  useEffect(() => {
    if (!token || !date) return;
    loadSchedules();
  }, [date]);

  async function loadSchedules() {
    try {
      const res = await fetch(`${API_BASE}/meal-portal/schedules?token=${encodeURIComponent(token)}&date=${date}`, { headers: tenantHeaders });
      if (!res.ok) throw new Error('Failed to load menus');
      const data = await res.json();
      setSchedules(data);
    } catch (err) { showError(err instanceof Error ? err.message : 'Something went wrong. Please try again.'); }
  }

  function addSelection(scheduleId: string, menuItemName: string, price: number) {
    setSelections(prev => [...prev, { scheduleId, menuItemName, price, preferences: {} }]);
  }

  function removeSelection(index: number) {
    setSelections(prev => prev.filter((_, i) => i !== index));
  }

  function updatePreference(index: number, key: string, value: any) {
    setSelections(prev => prev.map((s, i) => i === index ? { ...s, preferences: { ...s.preferences, [key]: value } } : s));
  }

  async function loadSavedPreferences(memberId = selectedMember) {
    if (!token || !memberId) return;
    setPrefsLoading(true);
    setPrefsMsg('');
    try {
      const res = await fetch(`${API_BASE}/meal-portal/preferences?token=${encodeURIComponent(token)}`, {
        headers: { ...tenantHeaders, 'X-Meal-Portal-Token': authenticationToken },
      });
      if (!res.ok) {
        const err = await res.json().catch(() => ({}));
        throw new Error(err.message || 'Failed to load preferences');
      }
      const body = await res.text();
      const data = body ? JSON.parse(body) : null;
      if (data) {
        setPrefsForm({
          isVegetarian: !!data.isVegetarian,
          isVegan: !!data.isVegan,
          isHalal: !!data.isHalal,
          saltLevel: data.saltLevel || 'Normal',
          pepperLevel: data.pepperLevel || 'Normal',
          noOnions: !!data.noOnions,
          noGarlic: !!data.noGarlic,
          noDairy: !!data.noDairy,
          noGluten: !!data.noGluten,
          noNuts: !!data.noNuts,
          extraPortion: !!data.extraPortion,
          allergies: data.allergies ?? '',
          notes: data.notes ?? '',
        });
      } else {
        setPrefsForm(defaultPreferences);
      }
    } catch (err: any) {
      setPrefsMsg(err.message || 'Could not load saved preferences.');
    } finally {
      setPrefsLoading(false);
    }
  }

  async function saveSavedPreferences() {
    if (!token || !selectedMember) return;
    setPrefsSaving(true);
    setPrefsMsg('');
    try {
      const res = await fetch(`${API_BASE}/meal-portal/preferences`, {
        method: 'PUT',
        headers: { ...tenantHeaders, 'Content-Type': 'application/json' },
        body: JSON.stringify({
          token,
          authenticationToken,
          memberId: selectedMember,
          ...prefsForm,
          allergies: prefsForm.allergies || null,
          notes: prefsForm.notes || null,
        }),
      });
      if (!res.ok) {
        const err = await res.json().catch(() => ({}));
        throw new Error(err.message || 'Failed to save preferences');
      }
      const data = await res.json();
      if (data) {
        setPrefsForm({
          isVegetarian: !!data.isVegetarian,
          isVegan: !!data.isVegan,
          isHalal: !!data.isHalal,
          saltLevel: data.saltLevel || 'Normal',
          pepperLevel: data.pepperLevel || 'Normal',
          noOnions: !!data.noOnions,
          noGarlic: !!data.noGarlic,
          noDairy: !!data.noDairy,
          noGluten: !!data.noGluten,
          noNuts: !!data.noNuts,
          extraPortion: !!data.extraPortion,
          allergies: data.allergies ?? '',
          notes: data.notes ?? '',
        });
      }
      setPrefsMsg('Saved preferences updated.');
    } catch (err: any) {
      setPrefsMsg(err.message || 'Could not save preferences.');
    } finally {
      setPrefsSaving(false);
    }
  }

  useEffect(() => {
    if (token && selectedMember && authenticationToken && step === 'select') {
      void loadSavedPreferences(selectedMember);
    } else if (!selectedMember || !authenticationToken) {
      setPrefsForm(defaultPreferences);
      setPrefsMsg('');
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [token, selectedMember, authenticationToken, step]);

  async function loadMyOrders() {
    if (!token || !selectedMember || !authenticationToken) {
      setError('Verify your identity before viewing order history.');
      return;
    }
    setHistoryLoading(true);
    setError('');
    try {
      const res = await fetch(`${API_BASE}/meal-portal/my-orders?token=${encodeURIComponent(token)}`, {
        headers: { ...tenantHeaders, 'X-Meal-Portal-Token': authenticationToken },
      });
      if (!res.ok) {
        const err = await res.json().catch(() => ({}));
        throw new Error(err.message || 'Failed to load order history');
      }
      const data = await res.json();
      setOrderHistory(Array.isArray(data) ? data : []);
      setHistoryLoadedFor(selectedMember);
    } catch (err: any) {
      setError(err.message || 'Could not load order history.');
    } finally {
      setHistoryLoading(false);
    }
  }

  async function handleSubmitOrders() {
    if (!selectedMember || !authenticationToken || selections.length === 0) return;
    setSubmitting(true);
    setError('');
    try {
      const orderSelections = selections.map(sel => {
        const schedule = schedules.find(item => item.id === sel.scheduleId);
        if (!schedule) throw new Error('A selected meal schedule is no longer available. Refresh the menus and try again.');
        return {
          mealDate: date,
          mealType: schedule.mealType,
          menuItemName: sel.menuItemName,
          menuItemId: schedule.menuItems.find(item => item.name === sel.menuItemName)?.menuItemId ?? null,
          quantity: 1,
          preferences: sel.preferences,
        };
      });
      const res = await fetch(`${API_BASE}/meal-portal/orders`, {
        method: 'POST',
        headers: { ...tenantHeaders, 'Content-Type': 'application/json' },
        body: JSON.stringify({
          token,
          authenticationToken,
          memberId: selectedMember,
          selections: orderSelections,
        }),
      });
      if (!res.ok) {
        const err = await res.json().catch(() => ({}));
        throw new Error(err.message || 'Failed to submit your meal order.');
      }
      const results: OrderResult[] = await res.json();
      setMyOrders(results);
      setStep('done');
    } catch (err: any) { setError(err.message); }
    finally { setSubmitting(false); }
  }

  async function requestOtpCode() {
    if (!selectedMember) return;
    setRequestingCode(true);
    setError('');
    try {
      const response = await fetch(`${API_BASE}/meal-portal/request-code`, {
        method: 'POST',
        headers: { ...tenantHeaders, 'Content-Type': 'application/json' },
        body: JSON.stringify({ token, memberId: selectedMember, channel: otpChannel }),
      });
      const result = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(result.message || 'Could not send verification code.');
      setOtpChallengeId(result.challengeId);
      setOtpDestination(result.destination);
      setCodeSent(true);
    } catch (err: any) { setError(err.message || 'Could not send verification code.'); }
    finally { setRequestingCode(false); }
  }

  async function verifyOtpCode() {
    if (!otpChallengeId || !otpCode) return;
    setVerifyingCode(true);
    setError('');
    try {
      const response = await fetch(`${API_BASE}/meal-portal/verify-code`, {
        method: 'POST',
        headers: { ...tenantHeaders, 'Content-Type': 'application/json' },
        body: JSON.stringify({ challengeId: otpChallengeId, code: otpCode }),
      });
      const result = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(result.message || 'Could not verify the code.');
      setAuthenticationToken(result.authenticationToken);
      setStep('confirm');
    } catch (err: any) { setError(err.message || 'Could not verify the code.'); }
    finally { setVerifyingCode(false); }
  }

  if (loading) return (
    <div className="min-h-screen bg-gray-50 flex items-center justify-center">
      <div className="text-center"><div className="animate-spin w-8 h-8 border-4 border-blue-600 border-t-transparent rounded-full mx-auto mb-4" />Loading...</div>
    </div>
  );

  if (error && step === 'validate') return (
    <div className="min-h-screen bg-gray-50 flex items-center justify-center p-4">
      <div className="bg-white rounded-xl border p-8 max-w-md text-center">
        <AlertCircle className="w-12 h-12 text-red-400 mx-auto mb-4" />
        <h2 className="text-xl font-bold mb-2">Access Link Invalid</h2>
        <p className="text-gray-500">{error}</p>
      </div>
    </div>
  );

  return (
    <div className="min-h-screen bg-gray-50">
      {/* Header */}
      <div className="bg-blue-600 text-white py-6 px-4">
        <div className="max-w-2xl mx-auto">
          <div className="flex items-center gap-3 mb-2">
            <UtensilsCrossed className="w-8 h-8" />
            <h1 className="text-2xl font-bold">Meal Ordering</h1>
          </div>
          {entity && <p className="text-blue-100">{entity.entityName}</p>}
        </div>
      </div>

      <div className="max-w-2xl mx-auto p-4 space-y-6">
        {error && <div role="alert" className="bg-red-50 text-red-700 p-3 rounded-lg text-sm">{error}</div>}

        {/* Step indicator */}
        <div className="flex items-center gap-2 text-sm">
          {['Select', 'Verify', 'Review', 'Done'].map((s, i) => (
            <div key={s} className={`flex items-center gap-1 ${
              (step === 'select' && i === 0) || (step === 'verify' && i === 1)
                || (step === 'confirm' && i === 2) || (step === 'done' && i === 3)
                ? 'text-blue-600 font-semibold' : 'text-gray-400'
            }`}>
              {i > 0 && <span className="mx-1">→</span>}
              <span className={`w-5 h-5 rounded-full flex items-center justify-center text-xs ${
                (step === 'select' && i === 0) || (step === 'verify' && i === 1)
                  || (step === 'confirm' && i === 2) || (step === 'done' && i === 3)
                  ? 'bg-blue-600 text-white' : 'bg-gray-200 text-gray-500'
              }`}>{i + 1}</span>
              {s}
            </div>
          ))}
        </div>

        {/* Step 1: Select member, date, and meals */}
        {step === 'select' && entity && (
          <div className="space-y-4">
            {/* Member Selection */}
            {entity.members.length > 1 && (
              <div className="bg-white rounded-lg border p-4">
                <label className="block text-sm font-medium mb-2">Select your profile</label>
                <select value={selectedMember} onChange={e => {
                  const memberId = e.target.value;
                  setSelectedMember(memberId);
                  setAuthenticationToken('');
                  setOtpChallengeId('');
                  setCodeSent(false);
                  setOtpCode('');
                  const selected = entity.members.find(member => member.id === memberId);
                  setOtpChannel(selected?.hasEmail ? 'email' : 'sms');
                  setOrderHistory([]);
                  setHistoryLoadedFor('');
                }}
                  className="w-full border rounded-lg px-3 py-2 text-sm">
                  <option value="">-- Choose --</option>
                  {entity.members.map(m => (
                    <option key={m.id} value={m.id}>{m.firstName} {m.lastName}{m.externalId ? ` (${m.externalId})` : ''}</option>
                  ))}
                </select>
              </div>
            )}

            {selectedMember && authenticationToken && (
              <div className="bg-white rounded-lg border p-4">
                <div className="flex items-center justify-between gap-3 mb-3">
                  <div>
                    <h3 className="font-semibold">Saved Dietary Preferences</h3>
                    <p className="text-xs text-gray-500">Manage preferences saved to your profile for future orders.</p>
                  </div>
                  <button type="button" onClick={() => void loadSavedPreferences(selectedMember)} disabled={prefsLoading} className="px-3 py-2 border rounded-lg text-sm hover:bg-gray-50 disabled:opacity-50">
                    {prefsLoading ? 'Loading...' : 'Refresh'}
                  </button>
                </div>
                {prefsMsg && <p className={`text-xs mb-3 ${prefsMsg.includes('Could not') || prefsMsg.includes('Failed') ? 'text-red-600' : 'text-green-700'}`}>{prefsMsg}</p>}
                <div className="grid grid-cols-2 sm:grid-cols-3 gap-2 text-sm">
                  {([
                    ['isVegetarian', 'Vegetarian'],
                    ['isVegan', 'Vegan'],
                    ['isHalal', 'Halal'],
                    ['noOnions', 'No onions'],
                    ['noGarlic', 'No garlic'],
                    ['noDairy', 'No dairy'],
                    ['noGluten', 'No gluten'],
                    ['noNuts', 'No nuts'],
                    ['extraPortion', 'Extra portion'],
                  ] as [keyof MemberPreferences, string][]).map(([key, label]) => (
                    <label key={key} className="flex items-center gap-2">
                      <input type="checkbox" checked={!!prefsForm[key]} onChange={e => setPrefsForm(f => ({ ...f, [key]: e.target.checked }))} className="rounded-sm" />
                      {label}
                    </label>
                  ))}
                </div>
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 mt-3">
                  <div>
                    <label className="block text-xs text-gray-500 mb-1">Salt level</label>
                    <select value={prefsForm.saltLevel} onChange={e => setPrefsForm(f => ({ ...f, saltLevel: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm">
                      <option value="None">None</option><option value="Low">Low</option><option value="Normal">Normal</option><option value="High">High</option>
                    </select>
                  </div>
                  <div>
                    <label className="block text-xs text-gray-500 mb-1">Pepper level</label>
                    <select value={prefsForm.pepperLevel} onChange={e => setPrefsForm(f => ({ ...f, pepperLevel: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm">
                      <option value="None">None</option><option value="Low">Low</option><option value="Normal">Normal</option><option value="High">High</option>
                    </select>
                  </div>
                </div>
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 mt-3">
                  <div>
                    <label className="block text-xs text-gray-500 mb-1">Allergies</label>
                    <input value={prefsForm.allergies || ''} onChange={e => setPrefsForm(f => ({ ...f, allergies: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="e.g. peanuts, shellfish" />
                  </div>
                  <div>
                    <label className="block text-xs text-gray-500 mb-1">Notes</label>
                    <input value={prefsForm.notes || ''} onChange={e => setPrefsForm(f => ({ ...f, notes: e.target.value }))} className="w-full border rounded-lg px-3 py-2 text-sm" placeholder="Additional notes" />
                  </div>
                </div>
                <div className="mt-3 flex justify-end">
                  <button type="button" onClick={() => void saveSavedPreferences()} disabled={prefsSaving || prefsLoading} className="bg-blue-600 text-white px-4 py-2 rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
                    {prefsSaving ? 'Saving...' : 'Save Preferences'}
                  </button>
                </div>
              </div>
            )}

            {selectedMember && authenticationToken && (
              <div className="bg-white rounded-lg border p-4">
                <div className="flex items-center justify-between gap-3">
                  <div>
                    <h3 className="font-semibold">My Orders</h3>
                    <p className="text-xs text-gray-500">View previous meal orders for the selected member.</p>
                  </div>
                  <button type="button" onClick={loadMyOrders} disabled={historyLoading} className="px-3 py-2 border rounded-lg text-sm hover:bg-gray-50 disabled:opacity-50">
                    {historyLoading ? 'Loading...' : historyLoadedFor === selectedMember ? 'Refresh Orders' : 'View Orders'}
                  </button>
                </div>
                {historyLoadedFor === selectedMember && (
                  <div className="mt-3 space-y-2">
                    {orderHistory.length === 0 ? (
                      <p className="text-sm text-gray-500">No previous orders found.</p>
                    ) : (
                      orderHistory.slice(0, 20).map(order => (
                        <div key={order.id} className="flex items-center justify-between p-2 bg-gray-50 rounded-sm text-sm">
                          <div>
                            <div className="font-medium">{order.menuItemName}{order.quantity && order.quantity > 1 ? ` x${order.quantity}` : ''}</div>
                            <div className="text-xs text-gray-500">{order.mealDate}{order.mealType ? ` · ${order.mealType}` : ''}</div>
                          </div>
                          <div className="text-right">
                            <div className="font-medium">{entity?.currency} {Number(order.totalPrice || 0).toFixed(2)}</div>
                            <div className="text-xs text-gray-500">{order.status}</div>
                          </div>
                        </div>
                      ))
                    )}
                  </div>
                )}
              </div>
            )}

            {/* Date Selection */}
            <div className="bg-white rounded-lg border p-4">
              <label className="block text-sm font-medium mb-2 flex items-center gap-2">
                <Calendar className="w-4 h-4" /> Select meal date
              </label>
              <input type="date" value={date} onChange={e => setDate(e.target.value)} min={new Date().toISOString().split('T')[0]}
                className="w-full border rounded-lg px-3 py-2 text-sm" />
            </div>

            {/* Available Menus */}
            <div className="space-y-3">
              <h3 className="font-semibold flex items-center gap-2"><UtensilsCrossed className="w-4 h-4" /> Available Menus for {date}</h3>
              {schedules.length === 0 && (
                <div className="bg-white rounded-lg border p-6 text-center text-gray-500">
                  No menus available for this date. Try another date.
                </div>
              )}
              {schedules.map(schedule => (
                <div key={schedule.id} className="bg-white rounded-lg border p-4">
                  <div className="flex items-center justify-between mb-3">
                    <div>
                      <h4 className="font-semibold">{schedule.name}</h4>
                      <span className="text-xs text-gray-500">{schedule.mealType}</span>
                    </div>
                  </div>
                  <div className="space-y-2">
                    {schedule.menuItems.map((item, i) => (
                      <div key={i} className="flex items-center justify-between p-2 bg-gray-50 rounded-lg">
                        <div>
                          <div className="font-medium text-sm">{item.name}</div>
                          {item.description && <div className="text-xs text-gray-500">{item.description}</div>}
                        </div>
                        <div className="flex items-center gap-3">
                          <span className="text-sm font-semibold">{entity.currency} {item.price.toFixed(2)}</span>
                          <button onClick={() => addSelection(schedule.id, item.name, item.price)}
                            className="bg-blue-600 text-white px-3 py-1 rounded-lg text-xs hover:bg-blue-700">
                            Add
                          </button>
                        </div>
                      </div>
                    ))}
                  </div>
                </div>
              ))}
            </div>

            {/* Selected Items */}
            {selections.length > 0 && (
              <div className="bg-white rounded-lg border p-4">
                <h3 className="font-semibold flex items-center gap-2 mb-3"><ShoppingCart className="w-4 h-4" /> Your Selections ({selections.length})</h3>
                <div className="space-y-2">
                  {selections.map((sel, i) => (
                    <div key={i} className="bg-gray-50 rounded-lg p-3">
                      <div className="flex items-center justify-between mb-2">
                        <span className="font-medium text-sm">{sel.menuItemName}</span>
                        <div className="flex items-center gap-2">
                          <span className="text-sm">{entity.currency} {sel.price.toFixed(2)}</span>
                          <button onClick={() => removeSelection(i)} className="text-red-500 text-xs hover:underline">Remove</button>
                        </div>
                      </div>
                      {/* Quick Preferences */}
                      <div className="flex flex-wrap gap-2">
                        {['Vegetarian', 'No Onions', 'No Salt', 'Extra Portion'].map(pref => (
                          <label key={pref} className="flex items-center gap-1 text-xs cursor-pointer">
                            <input type="checkbox" checked={sel.preferences[pref] || false}
                              onChange={e => updatePreference(i, pref, e.target.checked)} className="rounded-sm w-3 h-3" />
                            {pref}
                          </label>
                        ))}
                      </div>
                    </div>
                  ))}
                </div>
                <div className="mt-3 pt-3 border-t flex items-center justify-between">
                  <span className="text-sm text-gray-500">Total: <strong>{entity.currency} {selections.reduce((s, x) => s + x.price, 0).toFixed(2)}</strong></span>
                  <button onClick={() => {
                    setError('');
                    setOtpChallengeId('');
                    setOtpCode('');
                    setCodeSent(false);
                    setStep('verify');
                  }} disabled={!selectedMember}
                    className="bg-blue-600 text-white px-6 py-2 rounded-lg text-sm hover:bg-blue-700 disabled:opacity-50">
                    Review Order
                  </button>
                </div>
              </div>
            )}
          </div>
        )}

        {step === 'verify' && (
          <div className="bg-white rounded-lg border p-6 space-y-4">
            <h2 className="text-lg font-bold">Verify your identity</h2>
            <p className="text-sm text-gray-600">
              Choose a registered contact for {entity?.members.find(member => member.id === selectedMember)?.firstName}
              {' '}{entity?.members.find(member => member.id === selectedMember)?.lastName}. The code can be used once.
            </p>
            <div className="space-y-3">
              <label className="block text-sm font-medium">
                Send code by
                <select value={otpChannel} onChange={event => {
                  setOtpChannel(event.target.value as 'email' | 'sms');
                  setCodeSent(false);
                  setOtpChallengeId('');
                  setOtpCode('');
                }} className="mt-1 block w-full rounded-lg border px-3 py-2">
                  <option value="email" disabled={!entity?.members.find(member => member.id === selectedMember)?.hasEmail}>Email</option>
                  <option value="sms" disabled={!entity?.members.find(member => member.id === selectedMember)?.hasPhone}>SMS</option>
                </select>
              </label>
              {codeSent ? (
                <>
                  <p className="text-sm text-gray-600">A code was sent to {otpDestination}.</p>
                  <label className="block text-sm font-medium">
                    Six-digit code
                    <input value={otpCode} onChange={event => setOtpCode(event.target.value.replace(/\D/g, '').slice(0, 6))}
                      inputMode="numeric" autoComplete="one-time-code" maxLength={6}
                      className="mt-1 block w-full rounded-lg border px-3 py-2 tracking-[0.3em]" />
                  </label>
                </>
              ) : (
                <button onClick={requestOtpCode} disabled={requestingCode || (otpChannel === 'email'
                  ? !entity?.members.find(member => member.id === selectedMember)?.hasEmail
                  : !entity?.members.find(member => member.id === selectedMember)?.hasPhone)}
                  className="rounded-lg bg-blue-600 px-4 py-2 text-sm text-white hover:bg-blue-700 disabled:opacity-50">
                  {requestingCode ? 'Sending code...' : 'Send verification code'}
                </button>
              )}
            </div>
            <div className="flex justify-between gap-3 pt-2">
              <button onClick={() => setStep('select')} className="rounded-lg border px-4 py-2 text-sm hover:bg-gray-50">Back to selections</button>
              {codeSent && <button onClick={verifyOtpCode} disabled={verifyingCode || otpCode.length !== 6}
                className="rounded-lg bg-green-600 px-4 py-2 text-sm text-white hover:bg-green-700 disabled:opacity-50">
                {verifyingCode ? 'Verifying...' : 'Verify and review order'}
              </button>}
            </div>
          </div>
        )}

        {/* Step 3: Confirm */}
        {step === 'confirm' && (
          <div className="bg-white rounded-lg border p-6 space-y-4">
            <h2 className="text-lg font-bold">Review Your Order</h2>
            <div className="text-sm text-gray-500">
              <div>Date: <strong>{date}</strong></div>
              <div>Member: <strong>{entity?.members.find(m => m.id === selectedMember)?.firstName} {entity?.members.find(m => m.id === selectedMember)?.lastName}</strong></div>
            </div>
            <div className="space-y-2">
              {selections.map((sel, i) => (
                <div key={i} className="flex items-center justify-between p-2 bg-gray-50 rounded-sm">
                  <div>
                    <span className="font-medium text-sm">{sel.menuItemName}</span>
                    {Object.keys(sel.preferences).length > 0 && (
                      <div className="flex gap-1 mt-1">
                        {Object.entries(sel.preferences).filter(([, v]) => v).map(([k]) => (
                          <span key={k} className="px-1.5 py-0.5 bg-blue-50 text-blue-700 rounded-sm text-xs">{k}</span>
                        ))}
                      </div>
                    )}
                  </div>
                  <span className="text-sm font-semibold">{entity?.currency} {sel.price.toFixed(2)}</span>
                </div>
              ))}
            </div>
            <div className="pt-3 border-t flex items-center justify-between">
              <span className="font-semibold">Total: {entity?.currency} {selections.reduce((s, x) => s + x.price, 0).toFixed(2)}</span>
              <div className="flex gap-2">
                <button onClick={() => setStep('select')} className="px-4 py-2 border rounded-lg text-sm hover:bg-gray-50">Back</button>
                <button onClick={handleSubmitOrders} disabled={submitting}
                  className="bg-green-600 text-white px-6 py-2 rounded-lg text-sm hover:bg-green-700 disabled:opacity-50">
                  {submitting ? 'Placing...' : 'Place Order'}
                </button>
              </div>
            </div>
          </div>
        )}

        {/* Step 3: Done */}
        {step === 'done' && (
          <div className="bg-white rounded-lg border p-8 text-center space-y-4">
            <CheckCircle className="w-16 h-16 text-green-500 mx-auto" />
            <h2 className="text-xl font-bold">Order Placed Successfully!</h2>
            <p className="text-gray-500">Your meal orders have been submitted. They will be prepared for {date}.</p>
            {myOrders.length > 0 && (
              <div className="text-left space-y-2 mt-4">
                <h3 className="font-semibold text-sm">Orders placed:</h3>
                {myOrders.map(o => (
                  <div key={o.id} className="flex items-center justify-between p-2 bg-green-50 rounded-sm text-sm">
                    <span>{o.menuItemName}</span>
                    <span className="font-medium">{entity?.currency} {o.totalPrice.toFixed(2)}</span>
                  </div>
                ))}
              </div>
            )}
            <p className="pt-4 text-sm text-gray-600">This ordering link accepts one submission for this member. Contact your administrator if you need to change it.</p>
          </div>
        )}
      </div>
    </div>
  );
}
